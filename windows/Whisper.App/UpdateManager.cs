using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace Whisper.App;

public sealed record ReleaseInfo(
    string Version,
    string TagName,
    string HtmlUrl,
    string DownloadUrl,
    string? Sha256Url,
    string AssetName,
    string Notes);

public enum UpdateStateKind
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Installing,
    Error
}

public sealed record UpdateState(
    UpdateStateKind Kind,
    ReleaseInfo? Release = null,
    double Progress = 0,
    string? Message = null);

/// <summary>
/// Lightweight GitHub Releases version checker, SHA-256 verifier, and self-updater for Windows.
/// </summary>
public sealed class UpdateManager
{
    public static UpdateManager Shared { get; } = new();

    private const string RepoOwner = "luffytofo";
    private const string RepoName = "Whisper";
    private const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private readonly HttpClient _http;
    private readonly object _lock = new();
    private UpdateState _state = new(UpdateStateKind.Idle);

    public event Action<UpdateState>? StateChanged;

    public UpdateState State
    {
        get { lock (_lock) return _state; }
    }

    public string CurrentVersion
    {
        get
        {
            Version? v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? "2.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    private UpdateManager()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Whisper/{CurrentVersion} (Windows)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    private void SetState(UpdateState next)
    {
        lock (_lock) { _state = next; }
        StateChanged?.Invoke(next);
    }

    public static bool IsNewerVersion(string remote, string local)
    {
        int[] r = ParseVersion(remote);
        int[] l = ParseVersion(local);
        int len = Math.Max(r.Length, l.Length);
        for (int i = 0; i < len; i++)
        {
            int rv = i < r.Length ? r[i] : 0;
            int lv = i < l.Length ? l[i] : 0;
            if (rv != lv) return rv > lv;
        }
        return false;
    }

    private static int[] ParseVersion(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        return s.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray();
    }

    public async Task CheckForUpdatesAsync(bool silent = false)
    {
        UpdateStateKind cur = State.Kind;
        if (cur is UpdateStateKind.Checking or UpdateStateKind.Downloading or UpdateStateKind.Installing)
            return;

        if (!silent)
            SetState(new UpdateState(UpdateStateKind.Checking));

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using HttpResponseMessage resp = await _http.GetAsync(LatestReleaseApiUrl, cts.Token);
            if ((int)resp.StatusCode == 404)
            {
                FinishUpToDate(silent);
                return;
            }
            if (!resp.IsSuccessStatusCode)
            {
                HandleFailure(silent, $"检查失败 (HTTP {(int)resp.StatusCode})");
                return;
            }

            string json = await resp.Content.ReadAsStringAsync(cts.Token);
            var dto = JsonSerializer.Deserialize<GitHubReleaseDto>(json);
            if (dto is null || string.IsNullOrWhiteSpace(dto.TagName))
            {
                HandleFailure(silent, "解析版本信息失败");
                return;
            }

            string remoteVer = dto.TagName.Trim().TrimStart('v', 'V');
            if (!IsNewerVersion(remoteVer, CurrentVersion))
            {
                FinishUpToDate(silent);
                return;
            }

            // Prefer Inno Setup installer (.exe), fall back to portable .zip
            GitHubAssetDto? asset = dto.Assets?.FirstOrDefault(a =>
                    a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ?? dto.Assets?.FirstOrDefault(a =>
                    a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

            if (asset is null || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl))
            {
                HandleFailure(silent, "新版本尚未上传 Windows 安装包");
                return;
            }

            string? shaUrl = dto.Assets?
                .FirstOrDefault(a => string.Equals(a.Name, $"{asset.Name}.sha256", StringComparison.OrdinalIgnoreCase))
                ?.BrowserDownloadUrl;

            var info = new ReleaseInfo(
                Version: remoteVer,
                TagName: dto.TagName,
                HtmlUrl: dto.HtmlUrl ?? $"https://github.com/{RepoOwner}/{RepoName}/releases",
                DownloadUrl: asset.BrowserDownloadUrl,
                Sha256Url: shaUrl,
                AssetName: asset.Name,
                Notes: dto.Body ?? string.Empty);

            SetState(new UpdateState(UpdateStateKind.Available, info));
        }
        catch (Exception ex)
        {
            HandleFailure(silent, $"网络异常：{ex.Message}");
        }
    }

    public async Task DownloadAndInstallAsync(ReleaseInfo release)
    {
        UpdateStateKind cur = State.Kind;
        if (cur is UpdateStateKind.Downloading or UpdateStateKind.Installing)
            return;

        SetState(new UpdateState(UpdateStateKind.Downloading, release, Progress: 0));
        string workDir = Path.Combine(Path.GetTempPath(), $"Whisper-Update-{release.Version}-{Guid.NewGuid():N}"[..36]);
        Directory.CreateDirectory(workDir);
        string destPath = Path.Combine(workDir, release.AssetName);

        try
        {
            using (HttpResponseMessage resp = await _http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? -1L;
                await using Stream src = await resp.Content.ReadAsStreamAsync();
                await using FileStream dst = new(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                byte[] buf = new byte[65536];
                long downloaded = 0;
                int read;
                while ((read = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read));
                    downloaded += read;
                    if (total > 0)
                    {
                        double pct = Math.Clamp((double)downloaded / total, 0.0, 1.0);
                        SetState(new UpdateState(UpdateStateKind.Downloading, release, Progress: pct));
                    }
                }
            }

            SetState(new UpdateState(UpdateStateKind.Installing, release, Progress: 1.0));

            // Optional SHA-256 verification
            if (!string.IsNullOrWhiteSpace(release.Sha256Url))
            {
                string? expected = await FetchExpectedSha256Async(release.Sha256Url);
                if (expected is not null)
                {
                    string actual = await ComputeFileSha256Async(destPath);
                    if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    {
                        SetState(new UpdateState(UpdateStateKind.Error, release, Message: "安装包 SHA-256 校验失败，已中止更新"));
                        return;
                    }
                }
            }

            if (destPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                // Run Inno Setup silently with auto-close & auto-relaunch
                Process.Start(new ProcessStartInfo
                {
                    FileName = destPath,
                    Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                    UseShellExecute = true
                });
                Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown(0));
            }
            else
            {
                Process.Start(new ProcessStartInfo { FileName = destPath, UseShellExecute = true });
                SetState(new UpdateState(UpdateStateKind.Idle));
            }
        }
        catch (Exception ex)
        {
            SetState(new UpdateState(UpdateStateKind.Error, release, Message: $"更新失败：{ex.Message}"));
        }
    }

    private async Task<string?> FetchExpectedSha256Async(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string txt = await _http.GetStringAsync(url, cts.Token);
            string? token = txt.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return token is { Length: 64 } ? token.ToLowerInvariant() : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> ComputeFileSha256Async(string path)
    {
        await using FileStream fs = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void HandleFailure(bool silent, string message)
    {
        if (silent)
        {
            if (State.Kind == UpdateStateKind.Checking)
                SetState(new UpdateState(UpdateStateKind.Idle));
        }
        else
        {
            SetState(new UpdateState(UpdateStateKind.Error, Message: message));
        }
    }

    private void FinishUpToDate(bool silent)
    {
        if (silent)
        {
            if (State.Kind == UpdateStateKind.Checking)
                SetState(new UpdateState(UpdateStateKind.Idle));
            return;
        }

        SetState(new UpdateState(UpdateStateKind.UpToDate));
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            if (State.Kind == UpdateStateKind.UpToDate)
                SetState(new UpdateState(UpdateStateKind.Idle));
        });
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; set; }
        [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = "";
    }
}
