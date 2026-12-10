using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Win32;
using Whisper.Core;

namespace Whisper.App;

internal sealed class AppPreferencesDto
{
    [JsonPropertyName("selectedProfileId")]
    public Guid SelectedProfileId { get; set; }

    [JsonPropertyName("hotKeyModifiers")]
    public uint HotKeyModifiers { get; set; } = Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT;

    [JsonPropertyName("hotKeyVk")]
    public uint HotKeyVk { get; set; } = 0x45; // 'E'
}

public sealed class AppSettings
{
    public static AppSettings Shared { get; } = new();

    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Whisper";

    private readonly string _settingsPath;
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly DispatcherTimer _prewarmDebounceTimer;

    public List<PassphraseProfile> Profiles { get; private set; }
    public Guid SelectedProfileId { get; private set; }
    public uint HotKeyModifiers { get; private set; }
    public uint HotKeyVk { get; private set; }
    public int ActiveSettingsTab { get; set; }
    public bool IsRecordingShortcut { get; set; }

    public event Action? SettingsChanged;
    public event Action? HotKeyChanged;
    public event Action? ProfilesChanged;

    private AppSettings()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _settingsPath = Path.Combine(localAppData, "Whisper", "settings.json");

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            SaveVaultNow();
        };

        _prewarmDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _prewarmDebounceTimer.Tick += (_, _) =>
        {
            _prewarmDebounceTimer.Stop();
            ProfilesChanged?.Invoke();
        };

        List<PassphraseProfile>? loadedProfiles = null;
        try
        {
            loadedProfiles = DeviceVaultStore.LoadProfiles();
        }
        catch
        {
            loadedProfiles = null;
        }

        Profiles = (loadedProfiles is { Count: > 0 })
            ? loadedProfiles
            : new List<PassphraseProfile> { PassphraseProfile.MakeDefault() };

        AppPreferencesDto prefs = LoadPreferences();
        SelectedProfileId = Profiles.Any(p => p.Id == prefs.SelectedProfileId)
            ? prefs.SelectedProfileId
            : Profiles[0].Id;

        HotKeyModifiers = prefs.HotKeyModifiers == 0
            ? (Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT)
            : prefs.HotKeyModifiers;
        HotKeyVk = prefs.HotKeyVk == 0 ? 0x45u : prefs.HotKeyVk;

        if (loadedProfiles is null || loadedProfiles.Count == 0)
        {
            SaveVaultNow();
        }
    }

    public PassphraseProfile SelectedProfile =>
        Profiles.FirstOrDefault(p => p.Id == SelectedProfileId) ?? Profiles[0];

    public string HotKeyDisplayString => GlobalHotKeyManager.FormatHotKey(HotKeyModifiers, HotKeyVk);

    public bool LaunchAtStartup
    {
        get
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
                return key?.GetValue(RunValueName) is string val && !string.IsNullOrWhiteSpace(val);
            }
            catch
            {
                return false;
            }
        }
        set
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
                if (key is null) return;
                if (value)
                {
                    string? exe = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exe))
                    {
                        key.SetValue(RunValueName, $"\"{exe}\" --minimized");
                    }
                }
                else
                {
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
            }
            catch
            {
                // Ignore registry restrictions
            }
            SettingsChanged?.Invoke();
        }
    }

    public void SelectProfile(Guid id)
    {
        if (!Profiles.Any(p => p.Id == id) || SelectedProfileId == id) return;
        SelectedProfileId = id;
        SavePreferences();
        SettingsChanged?.Invoke();
    }

    public PassphraseProfile AddProfile(string name, string passphrase, EncodingStyle encodingStyle = EncodingStyle.HanziDot)
    {
        string cleanName = string.IsNullOrWhiteSpace(name) ? $"口令组 {Profiles.Count + 1}" : name.Trim();
        var profile = new PassphraseProfile(Guid.NewGuid(), cleanName, passphrase, encodingStyle);
        Profiles.Add(profile);
        SelectedProfileId = profile.Id;
        SaveVaultNow();
        SavePreferences();
        SchedulePrewarm();
        SettingsChanged?.Invoke();
        return profile;
    }

    public void UpdateProfile(Guid id, string? name = null, string? passphrase = null, bool? hideDotPrefix = null, EncodingStyle? encodingStyle = null)
    {
        int idx = Profiles.FindIndex(p => p.Id == id);
        if (idx < 0) return;
        PassphraseProfile p = Profiles[idx];
        bool changed = false;
        bool secretChanged = false;

        if (name is not null && p.Name != name)
        {
            p.Name = name;
            changed = true;
        }
        if (passphrase is not null && p.Passphrase != passphrase)
        {
            p.Passphrase = passphrase;
            changed = true;
            secretChanged = true;
        }
        if (encodingStyle.HasValue && p.EncodingStyle != encodingStyle.Value)
        {
            p.EncodingStyle = encodingStyle.Value;
            changed = true;
        }
        else if (hideDotPrefix.HasValue && p.HideDotPrefix != hideDotPrefix.Value)
        {
            p.HideDotPrefix = hideDotPrefix.Value;
            changed = true;
        }

        if (!changed) return;

        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
        if (secretChanged)
        {
            SchedulePrewarm();
        }
        SettingsChanged?.Invoke();
    }

    public void DeleteProfile(Guid id)
    {
        if (Profiles.Count <= 1) return;
        int idx = Profiles.FindIndex(p => p.Id == id);
        if (idx < 0) return;
        Profiles.RemoveAt(idx);
        if (SelectedProfileId == id)
        {
            SelectedProfileId = Profiles[0].Id;
            SavePreferences();
        }
        SaveVaultNow();
        SchedulePrewarm();
        SettingsChanged?.Invoke();
    }

    public void SetHotKey(uint modifiers, uint vk)
    {
        HotKeyModifiers = modifiers;
        HotKeyVk = vk;
        SavePreferences();
        HotKeyChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void ResetHotKeyToDefault()
    {
        SetHotKey(Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT, 0x45);
    }

    public void FlushPendingSaves()
    {
        if (_saveDebounceTimer.IsEnabled)
        {
            _saveDebounceTimer.Stop();
            SaveVaultNow();
        }
    }

    private void SchedulePrewarm()
    {
        _prewarmDebounceTimer.Stop();
        _prewarmDebounceTimer.Start();
    }

    private void SaveVaultNow()
    {
        try
        {
            DeviceVaultStore.SaveProfiles(Profiles);
        }
        catch
        {
            // Keep running if disk write temporarily fails
        }
    }

    private AppPreferencesDto LoadPreferences()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<AppPreferencesDto>(json) ?? new AppPreferencesDto();
            }
        }
        catch
        {
            // Ignore malformed settings file
        }
        return new AppPreferencesDto();
    }

    private void SavePreferences()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var dto = new AppPreferencesDto
            {
                SelectedProfileId = SelectedProfileId,
                HotKeyModifiers = HotKeyModifiers,
                HotKeyVk = HotKeyVk
            };
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(dto));
        }
        catch
        {
            // Ignore IO errors
        }
    }
}
