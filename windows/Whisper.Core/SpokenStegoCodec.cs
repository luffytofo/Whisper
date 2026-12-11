using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Whisper.Core;

/// <summary>
/// Whisper v2 Symmetric Neural Compression + Misuse-Resistant <c>ChaCha20-SIV</c> + Zero-KL Range Steganography.
/// Bit-for-bit compatible with macOS <c>SpokenStegoCodec.swift</c>.
/// </summary>
public static class SpokenStegoCodec
{
    public const int SivTagLength = 6;
    public const int MinHeaderLength = 3;

    private static readonly byte[] SivMacSalt = Encoding.UTF8.GetBytes("Whisper.v2.SpokenSIV.Salt");
    private static readonly byte[] SivMacInfo = Encoding.UTF8.GetBytes("Whisper.v2.SpokenSIV.MacKey");
    private static readonly byte[] SivEncInfo = Encoding.UTF8.GetBytes("Whisper.v2.SpokenSIV.EncKeyNonce");

    private static readonly int[] AllPersonas =
    {
        TinyChatLm.TokPLife,
        TinyChatLm.TokPTech,
        TinyChatLm.TokPBro
    };

    private static readonly object ModelLock = new();
    private static TinyChatLm? _cachedModel;
    private static bool _loadAttempted;

    public readonly record struct CandidatePacket(int PersonaToken, byte[] Packet);

    public static void Prewarm() => _ = GetModel();

    public static bool IsModelAvailable => GetModel() is not null;

    private static TinyChatLm? GetModel()
    {
        lock (ModelLock)
        {
            if (_loadAttempted) return _cachedModel;
            _loadAttempted = true;

            string? envPath = Environment.GetEnvironmentVariable("WHISPER_TALK_MODEL_PATH");
            if (!string.IsNullOrEmpty(envPath) && File.Exists(envPath))
            {
                _cachedModel = TinyChatLm.LoadFromBytes(File.ReadAllBytes(envPath));
                if (_cachedModel is not null) return _cachedModel;
            }

            Assembly asm = typeof(SpokenStegoCodec).Assembly;
            using Stream? resStream = asm.GetManifestResourceStream("Whisper.Core.whisper_talk_v1.bin");
            if (resStream is not null)
            {
                using var ms = new MemoryStream();
                resStream.CopyTo(ms);
                _cachedModel = TinyChatLm.LoadFromBytes(ms.ToArray());
                if (_cachedModel is not null) return _cachedModel;
            }

            string[] fallbacks =
            {
                Path.Combine(AppContext.BaseDirectory, "whisper_talk_v1.bin"),
                Path.Combine(Directory.GetCurrentDirectory(), "spec", "whisper_talk_v1.bin"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "spec", "whisper_talk_v1.bin"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "spec", "whisper_talk_v1.bin")
            };
            foreach (string p in fallbacks)
            {
                if (File.Exists(p))
                {
                    _cachedModel = TinyChatLm.LoadFromBytes(File.ReadAllBytes(p));
                    if (_cachedModel is not null) return _cachedModel;
                }
            }

            return null;
        }
    }

    public static string EncryptSpoken(
        string plaintext,
        string passphrase,
        EncodingStyle style,
        SaltedCrypto crypto)
    {
        Span<byte> saltBytes = stackalloc byte[2];
        RandomNumberGenerator.Fill(saltBytes);
        ushort salt16 = (ushort)((saltBytes[0] << 8) | saltBytes[1]);
        byte[] tailSeed16 = SaltedCrypto.RandomBytes(16);
        return EncryptSpokenDeterministic(plaintext, passphrase, style, salt16, tailSeed16, crypto);
    }

    public static string EncryptSpokenDeterministic(
        string plaintext,
        string passphrase,
        EncodingStyle style,
        ushort salt16,
        ReadOnlySpan<byte> tailSeed16,
        SaltedCrypto crypto)
    {
        if (string.IsNullOrEmpty(plaintext))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);
        if (tailSeed16.Length != 16)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);

        TinyChatLm model = GetModel()
            ?? throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);

        int persona = style.PersonaTokenId() > 0 ? style.PersonaTokenId() : TinyChatLm.TokPLife;

        byte[] plainUtf8 = Encoding.UTF8.GetBytes(plaintext);
        byte[]? compressed = model.Compress(plainUtf8);
        if (compressed is null || compressed.Length == 0 || compressed.Length > 4090)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);

        byte[] masterKey = crypto.DerivedMasterKey(passphrase);
        byte[] saltData = { (byte)((salt16 >> 8) & 0xFF), (byte)(salt16 & 0xFF) };
        byte[] sivTag = ComputeSivTag48(masterKey, persona, saltData, compressed);
        byte[] ciphertext = ChaCha20Xor(masterKey, saltData, sivTag, compressed);

        ushort rawPayloadLen = (ushort)(SivTagLength + ciphertext.Length);
        ushort mask16 = TinyChatLm.LengthMask16(salt16);
        byte maskHi = (byte)((mask16 >> 8) & 0xFF);
        byte maskLo = (byte)(mask16 & 0xFF);

        int hdrLen = rawPayloadLen <= 127 ? 3 : 4;
        byte[] packet = new byte[hdrLen + rawPayloadLen];
        packet[0] = saltData[0];
        packet[1] = saltData[1];
        if (rawPayloadLen <= 127)
        {
            packet[2] = (byte)((rawPayloadLen & 0x7F) ^ maskHi);
        }
        else
        {
            byte hi = (byte)(0x80 | ((rawPayloadLen >> 8) & 0x7F));
            byte lo = (byte)(rawPayloadLen & 0xFF);
            packet[2] = (byte)(hi ^ maskHi);
            packet[3] = (byte)(lo ^ maskLo);
        }
        Buffer.BlockCopy(sivTag, 0, packet, hdrLen, SivTagLength);
        Buffer.BlockCopy(ciphertext, 0, packet, hdrLen + SivTagLength, ciphertext.Length);

        string? spoken = model.EncodeSpoken(persona, packet, rawPayloadLen, tailSeed16);
        if (string.IsNullOrEmpty(spoken))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);

        return spoken;
    }

    public static List<CandidatePacket> ExtractCandidatePackets(string spokenText, int preferredPersona = 0)
    {
        var results = new List<CandidatePacket>(3);
        TinyChatLm? model = GetModel();
        if (model is null || string.IsNullOrEmpty(spokenText)) return results;

        byte[] utf8 = Encoding.UTF8.GetBytes(spokenText);
        if (utf8.Length < 12 || !model.IsPlausibleSpoken(utf8)) return results;

        var ordered = new List<int>(3);
        if (preferredPersona >= TinyChatLm.TokPLife && preferredPersona <= TinyChatLm.TokPBro)
        {
            ordered.Add(preferredPersona);
        }
        foreach (int p in AllPersonas)
        {
            if (!ordered.Contains(p)) ordered.Add(p);
        }

        foreach (int persona in ordered)
        {
            byte[]? pkt = model.DecodeSpoken(persona, utf8);
            if (pkt is not null && pkt.Length >= MinHeaderLength + SivTagLength + 1)
            {
                results.Add(new CandidatePacket(persona, pkt));
            }
        }
        return results;
    }

    public static string DecryptPacket(
        CandidatePacket candidate,
        string passphrase,
        SaltedCrypto crypto)
    {
        byte[] pkt = candidate.Packet;
        if (pkt.Length < MinHeaderLength + SivTagLength + 1)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        TinyChatLm model = GetModel()
            ?? throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);

        ushort salt16 = (ushort)((pkt[0] << 8) | pkt[1]);
        ushort mask16 = TinyChatLm.LengthMask16(salt16);
        byte b2 = (byte)(pkt[2] ^ (byte)((mask16 >> 8) & 0xFF));
        int hdrLen = (b2 & 0x80) == 0 ? 3 : 4;
        if (pkt.Length < hdrLen + SivTagLength + 1)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        ReadOnlySpan<byte> saltData = pkt.AsSpan(0, 2);
        ReadOnlySpan<byte> sivTag = pkt.AsSpan(hdrLen, SivTagLength);
        ReadOnlySpan<byte> ciphertext = pkt.AsSpan(hdrLen + SivTagLength);

        byte[] masterKey = crypto.DerivedMasterKey(passphrase);
        byte[] candidateCompressed = ChaCha20Xor(masterKey, saltData, sivTag, ciphertext);
        byte[] expectedTag = ComputeSivTag48(masterKey, candidate.PersonaToken, saltData, candidateCompressed);

        if (!CryptographicOperations.FixedTimeEquals(expectedTag, sivTag))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.AuthenticationFailed);

        int maxOut = Math.Max(candidateCompressed.Length * 12 + 256, 4096);
        byte[]? plainUtf8 = model.Decompress(candidateCompressed, maxOut);
        if (plainUtf8 is null || plainUtf8.Length == 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.DecompressionFailed);

        return Encoding.UTF8.GetString(plainUtf8);
    }

    private static byte[] ComputeSivTag48(
        byte[] masterKey,
        int personaToken,
        ReadOnlySpan<byte> saltData,
        ReadOnlySpan<byte> compressedPlaintext)
    {
        byte[] macKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: masterKey,
            outputLength: 32,
            salt: SivMacSalt,
            info: SivMacInfo);

        try
        {
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
            Span<byte> pByte = stackalloc byte[1] { (byte)(personaToken & 0xFF) };
            hmac.AppendData(pByte);
            hmac.AppendData(saltData);
            hmac.AppendData(compressedPlaintext);
            byte[] full = hmac.GetHashAndReset();
            return full.AsSpan(0, SivTagLength).ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    private static byte[] ChaCha20Xor(
        byte[] masterKey,
        ReadOnlySpan<byte> saltData,
        ReadOnlySpan<byte> sivTag48,
        ReadOnlySpan<byte> input)
    {
        byte[] hkdfSalt = new byte[8];
        saltData.CopyTo(hkdfSalt.AsSpan(0, 2));
        sivTag48.CopyTo(hkdfSalt.AsSpan(2, 6));

        byte[] derived = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: masterKey,
            outputLength: 44,
            salt: hkdfSalt,
            info: SivEncInfo);

        try
        {
            ReadOnlySpan<byte> encKey = derived.AsSpan(0, 32);
            ReadOnlySpan<byte> nonce = derived.AsSpan(32, 12);
            var (ct, _) = ChaCha20Poly1305Engine.Seal(encKey, nonce, input, ReadOnlySpan<byte>.Empty);
            return ct;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
        }
    }
}
