using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Whisper.Core;

/// <summary>
/// Encrypts passphrase profiles at rest using Windows User DPAPI (<c>CryptProtectData</c> with
/// <c>CRYPTPROTECT_UI_FORBIDDEN</c>) wrapping a random 32-byte key + inner ChaCha20-Poly1305 AEAD envelope.
/// Stored at <c>%LOCALAPPDATA%\Whisper\vault.v1.bin</c> (overridable via <c>WHISPER_VAULT_PATH</c>):
/// zero password popups across app upgrades and unreadable on other Windows machines or user accounts.
/// </summary>
public static class DeviceVaultStore
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WSPW");
    private const byte EnvelopeVersion = 1;
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("Whisper.Windows.DeviceVault.v1");
    private static readonly byte[] VaultAad = Encoding.UTF8.GetBytes("Whisper.Windows.Vault.v1");

    public static string GetVaultPath()
    {
        string? envOverride = Environment.GetEnvironmentVariable("WHISPER_VAULT_PATH");
        if (!string.IsNullOrWhiteSpace(envOverride))
            return envOverride;

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Whisper", "vault.v1.bin");
    }

    public static List<PassphraseProfile>? LoadProfiles()
    {
        string path = GetVaultPath();
        if (!File.Exists(path)) return null;

        byte[] data = File.ReadAllBytes(path);
        // Minimum: 4B magic + 1B version + 2B keyLen + 1B min key + 12B nonce + 16B tag
        if (data.Length < 4 + 1 + 2 + 1 + ChaCha20Poly1305Engine.NonceSize + ChaCha20Poly1305Engine.TagSize)
            return null;

        if (!data.AsSpan(0, 4).SequenceEqual(Magic) || data[4] != EnvelopeVersion)
            return null;

        ushort sealedKeyLen = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(5, 2));
        int offset = 7;
        if (sealedKeyLen == 0 ||
            data.Length < offset + sealedKeyLen + ChaCha20Poly1305Engine.NonceSize + ChaCha20Poly1305Engine.TagSize)
        {
            return null;
        }

        byte[] sealedKey = data.AsSpan(offset, sealedKeyLen).ToArray();
        offset += sealedKeyLen;
        ReadOnlySpan<byte> nonce = data.AsSpan(offset, ChaCha20Poly1305Engine.NonceSize);
        offset += ChaCha20Poly1305Engine.NonceSize;

        int payloadLen = data.Length - offset;
        int ctLen = payloadLen - ChaCha20Poly1305Engine.TagSize;
        if (ctLen <= 0) return null;

        ReadOnlySpan<byte> ciphertext = data.AsSpan(offset, ctLen);
        ReadOnlySpan<byte> tag = data.AsSpan(offset + ctLen, ChaCha20Poly1305Engine.TagSize);

        byte[]? dataKey = null;
        byte[]? plaintext = null;
        try
        {
            dataKey = UnprotectDpapi(sealedKey, DpapiEntropy);
            if (dataKey.Length != ChaCha20Poly1305Engine.KeySize)
                return null;

            plaintext = ChaCha20Poly1305Engine.Open(dataKey, nonce, ciphertext, tag, VaultAad);
            return JsonSerializer.Deserialize<List<PassphraseProfile>>(plaintext);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dataKey is not null) CryptographicOperations.ZeroMemory(dataKey);
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static void SaveProfiles(IReadOnlyList<PassphraseProfile> profiles)
    {
        string path = GetVaultPath();
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(profiles);
        byte[] dataKey = new byte[ChaCha20Poly1305Engine.KeySize];
        byte[] nonce = new byte[ChaCha20Poly1305Engine.NonceSize];
        RandomNumberGenerator.Fill(dataKey);
        RandomNumberGenerator.Fill(nonce);

        try
        {
            byte[] sealedKey = ProtectDpapi(dataKey, DpapiEntropy);
            if (sealedKey.Length > ushort.MaxValue)
                throw new InvalidOperationException("DPAPI key exceeds envelope limit.");

            var (ciphertext, tag) = ChaCha20Poly1305Engine.Seal(dataKey, nonce, jsonBytes, VaultAad);

            byte[] envelope = new byte[4 + 1 + 2 + sealedKey.Length + nonce.Length + ciphertext.Length + tag.Length];
            int offset = 0;
            Magic.CopyTo(envelope.AsSpan(offset, 4));
            offset += 4;
            envelope[offset++] = EnvelopeVersion;
            BinaryPrimitives.WriteUInt16LittleEndian(envelope.AsSpan(offset, 2), (ushort)sealedKey.Length);
            offset += 2;
            Buffer.BlockCopy(sealedKey, 0, envelope, offset, sealedKey.Length);
            offset += sealedKey.Length;
            Buffer.BlockCopy(nonce, 0, envelope, offset, nonce.Length);
            offset += nonce.Length;
            Buffer.BlockCopy(ciphertext, 0, envelope, offset, ciphertext.Length);
            offset += ciphertext.Length;
            Buffer.BlockCopy(tag, 0, envelope, offset, tag.Length);

            string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmpPath, envelope);
            File.Move(tmpPath, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(jsonBytes);
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    // MARK: - Win32 DPAPI P/Invoke (crypt32.dll + kernel32.dll)

    private const uint CryptProtectUiForbidden = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] ProtectDpapi(byte[] plaintext, byte[] entropy)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DeviceVaultStore requires Windows DPAPI.");

        var inBlob = AllocBlob(plaintext);
        var entBlob = AllocBlob(entropy);
        DataBlob outBlob = default;
        try
        {
            if (!CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                throw new InvalidOperationException($"CryptProtectData failed with Win32 error {Marshal.GetLastWin32Error()}");
            }
            byte[] result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            FreeBlob(ref inBlob);
            FreeBlob(ref entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static byte[] UnprotectDpapi(byte[] ciphertext, byte[] entropy)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DeviceVaultStore requires Windows DPAPI.");

        var inBlob = AllocBlob(ciphertext);
        var entBlob = AllocBlob(entropy);
        DataBlob outBlob = default;
        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                throw new InvalidOperationException($"CryptUnprotectData failed with Win32 error {Marshal.GetLastWin32Error()}");
            }
            byte[] result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            FreeBlob(ref inBlob);
            FreeBlob(ref entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        if (bytes.Length == 0) return new DataBlob { cbData = 0, pbData = IntPtr.Zero };
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = (uint)bytes.Length, pbData = ptr };
    }

    private static void FreeBlob(ref DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }
}
