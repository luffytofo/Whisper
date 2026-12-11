using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Whisper.Core;

/// <summary>
/// Whisper v2 Symmetric Neural Compression + Misuse-Resistant <c>ChaCha20-SIV</c> + Multi-Core Parallel Spoken Steganography.
/// Bit-for-bit compatible with macOS <c>SpokenStegoCodec.swift</c>.
/// </summary>
public static class SpokenStegoCodec
{
    public const int SivTagLength = 6;
    public const int MinHeaderLength = 3;

    public const int SingleChunkMaxUtf8Bytes = 84;
    public const int TargetChunkUtf8Bytes = 66;
    public const int MinTailUtf8Bytes = 21;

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

    // -------------------------------------------------------------------------
    // Deterministic Cross-Platform UTF-8 Chunker & Per-Chunk Seed Derivation
    // -------------------------------------------------------------------------

    public static List<byte[]> SplitPlaintextUtf8Chunks(byte[] utf8)
    {
        int n = utf8.Length;
        var chunks = new List<byte[]>();
        if (n <= SingleChunkMaxUtf8Bytes)
        {
            chunks.Add(utf8);
            return chunks;
        }

        int offset = 0;
        while (n - offset > SingleChunkMaxUtf8Bytes)
        {
            int cut = offset + TargetChunkUtf8Bytes;
            while (cut > offset && (utf8[cut] & 0xC0) == 0x80)
            {
                cut--;
            }

            int minScan = offset + 42;
            int bestCut = -1;
            int p = cut;
            while (p >= minScan)
            {
                byte b1 = utf8[p - 1];
                if (b1 is 0x20 or 0x0A or 0x2C or 0x2E or 0x3B)
                {
                    bestCut = p;
                    break;
                }
                if (p - 3 >= offset)
                {
                    byte c0 = utf8[p - 3];
                    byte c1 = utf8[p - 2];
                    byte c2 = utf8[p - 1];
                    bool isCjkBreak =
                        (c0 == 0xEF && c1 == 0xBC && (c2 == 0x8C || c2 == 0x81 || c2 == 0x9F || c2 == 0x9B)) ||
                        (c0 == 0xE3 && c1 == 0x80 && (c2 == 0x82 || c2 == 0x81));
                    if (isCjkBreak)
                    {
                        bestCut = p;
                        break;
                    }
                }
                p--;
                while (p > minScan && (utf8[p] & 0xC0) == 0x80)
                {
                    p--;
                }
            }

            if (bestCut > offset)
            {
                cut = bestCut;
            }

            if (n - cut < MinTailUtf8Bytes)
            {
                chunks.Add(utf8.AsSpan(offset, n - offset).ToArray());
                offset = n;
                break;
            }
            chunks.Add(utf8.AsSpan(offset, cut - offset).ToArray());
            offset = cut;
        }

        if (offset < n)
        {
            chunks.Add(utf8.AsSpan(offset, n - offset).ToArray());
        }
        return chunks;
    }

    private static (ushort Salt16, byte[] TailSeed16) DeriveChunkSaltAndSeed(
        ushort baseSalt16,
        byte[] baseTailSeed16,
        int chunkIndex)
    {
        if (chunkIndex == 0)
        {
            return (baseSalt16, baseTailSeed16);
        }

        Span<byte> buf = stackalloc byte[22];
        buf[0] = (byte)((baseSalt16 >> 8) & 0xFF);
        buf[1] = (byte)(baseSalt16 & 0xFF);
        baseTailSeed16.AsSpan(0, 16).CopyTo(buf.Slice(2, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(18, 4), (uint)chunkIndex);

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(buf, digest);
        ushort derivedSalt = (ushort)((digest[0] << 8) | digest[1]);
        byte[] derivedSeed = digest.Slice(2, 16).ToArray();
        return (derivedSalt, derivedSeed);
    }

    // -------------------------------------------------------------------------
    // Encrypt (Multi-Core Parallel + Live Ordered Streaming)
    // -------------------------------------------------------------------------

    public static string EncryptSpoken(
        string plaintext,
        string passphrase,
        EncodingStyle style,
        SaltedCrypto crypto,
        Action<string>? onDelta = null)
    {
        Span<byte> saltBytes = stackalloc byte[2];
        RandomNumberGenerator.Fill(saltBytes);
        ushort salt16 = (ushort)((saltBytes[0] << 8) | saltBytes[1]);
        byte[] tailSeed16 = SaltedCrypto.RandomBytes(16);
        return EncryptSpokenDeterministic(plaintext, passphrase, style, salt16, tailSeed16, crypto, onDelta);
    }

    public static string EncryptSpokenDeterministic(
        string plaintext,
        string passphrase,
        EncodingStyle style,
        ushort salt16,
        ReadOnlySpan<byte> tailSeed16,
        SaltedCrypto crypto,
        Action<string>? onDelta = null)
    {
        if (string.IsNullOrEmpty(plaintext))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);
        if (tailSeed16.Length != 16)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);

        TinyChatLm model = GetModel()
            ?? throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);

        int persona = style.PersonaTokenId() > 0 ? style.PersonaTokenId() : TinyChatLm.TokPLife;
        byte[] masterKey = crypto.DerivedMasterKey(passphrase);
        byte[] macKey = DeriveSivMacKey(masterKey);
        try
        {
            byte[] baseSeedArr = tailSeed16.ToArray();
            byte[] plainUtf8 = Encoding.UTF8.GetBytes(plaintext);
            List<byte[]> chunks = SplitPlaintextUtf8Chunks(plainUtf8);

            if (chunks.Count == 1)
            {
                return EncodeSingleChunk(model, chunks[0], persona, masterKey, macKey, salt16, baseSeedArr, onDelta);
            }

            int count = chunks.Count;
            object stateLock = new();
            string?[] results = new string?[count];
            Exception? firstError = null;
            bool chunk0StreamFinished = onDelta is null;
            int nextToEmit = 1;

            Parallel.For(0, count, idx =>
            {
                lock (stateLock)
                {
                    if (firstError is not null) return;
                }

                var (cSalt, cSeed) = DeriveChunkSaltAndSeed(salt16, baseSeedArr, idx);
                try
                {
                    Action<string>? chunkStreamCb = (idx == 0 && onDelta is not null)
                        ? delta =>
                        {
                            lock (stateLock)
                            {
                                if (firstError is null) onDelta(delta);
                            }
                        }
                        : null;

                    string spokenChunk = EncodeSingleChunk(
                        model, chunks[idx], persona, masterKey, macKey, cSalt, cSeed, chunkStreamCb);

                    lock (stateLock)
                    {
                        results[idx] = spokenChunk;
                        if (idx == 0)
                        {
                            chunk0StreamFinished = true;
                        }
                        if (onDelta is not null && chunk0StreamFinished && firstError is null)
                        {
                            while (nextToEmit < count && results[nextToEmit] is { } readyStr)
                            {
                                onDelta("。" + readyStr);
                                nextToEmit++;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (stateLock)
                    {
                        firstError ??= ex;
                    }
                }
            });

            if (firstError is WhisperCryptoException wce) throw wce;
            if (firstError is not null) throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);

            var unwrapped = new string[count];
            for (int i = 0; i < count; i++)
            {
                if (string.IsNullOrEmpty(results[i]))
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);
                unwrapped[i] = results[i]!;
            }
            return string.Join("。", unwrapped);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    private static string EncodeSingleChunk(
        TinyChatLm model,
        byte[] chunkUtf8,
        int persona,
        byte[] masterKey,
        byte[] macKey,
        ushort salt16,
        byte[] tailSeed16,
        Action<string>? onDelta)
    {
        byte[]? compressed = model.Compress(chunkUtf8);
        if (compressed is null || compressed.Length == 0 || compressed.Length > 4090)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);

        byte[] saltData = { (byte)((salt16 >> 8) & 0xFF), (byte)(salt16 & 0xFF) };
        byte[] sivTag = ComputeSivTag48(macKey, persona, saltData, compressed);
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

        string? spoken = model.EncodeSpoken(persona, packet, rawPayloadLen, tailSeed16, onDelta);
        if (string.IsNullOrEmpty(spoken))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);

        return spoken;
    }

    // -------------------------------------------------------------------------
    // Single-Persona Early-Stop & Multi-Core Parallel Decryption
    // -------------------------------------------------------------------------

    public static (string Plaintext, PassphraseProfile Profile)? TryDecryptSpokenMultiCore(
        string spokenText,
        IReadOnlyList<PassphraseProfile> orderedProfiles,
        SaltedCrypto crypto,
        Action<string, PassphraseProfile>? onDelta = null)
    {
        TinyChatLm? model = GetModel();
        if (model is null || string.IsNullOrEmpty(spokenText) || orderedProfiles.Count == 0)
            return null;

        string[] rawParts = spokenText.Split('。');
        if (rawParts.Length == 0) return null;

        var partsUtf8 = new byte[rawParts.Length][];
        for (int i = 0; i < rawParts.Length; i++)
        {
            if (rawParts[i].Length == 0) return null;
            byte[] d = Encoding.UTF8.GetBytes(rawParts[i]);
            if (d.Length < 12 || !model.IsPlausibleSpoken(d)) return null;
            partsUtf8[i] = d;
        }

        var preparedKeys = new List<(PassphraseProfile Profile, byte[] MasterKey, byte[] MacKey)>(orderedProfiles.Count);
        try
        {
            foreach (PassphraseProfile p in orderedProfiles)
            {
                try
                {
                    byte[] mk = crypto.DerivedMasterKey(p.Passphrase);
                    preparedKeys.Add((p, mk, DeriveSivMacKey(mk)));
                }
                catch
                {
                    // Skip invalid key entry
                }
            }
            if (preparedKeys.Count == 0) return null;

            int prefPersona = orderedProfiles[0].EncodingStyle.PersonaTokenId();
            var orderedPersonas = new List<int>(3);
            if (prefPersona >= TinyChatLm.TokPLife && prefPersona <= TinyChatLm.TokPBro)
            {
                orderedPersonas.Add(prefPersona);
            }
            foreach (int p in AllPersonas)
            {
                if (!orderedPersonas.Contains(p)) orderedPersonas.Add(p);
            }

            int lockedPersona = 0;
            PassphraseProfile? lockedProfile = null;
            byte[]? lockedMasterKey = null;
            byte[]? lockedMacKey = null;
            byte[]? comp0Data = null;

            foreach (int persona in orderedPersonas)
            {
                byte[]? pkt0 = model.DecodeSpoken(persona, partsUtf8[0]);
                if (pkt0 is null || pkt0.Length < MinHeaderLength + SivTagLength + 1)
                    continue;

                foreach (var entry in preparedKeys)
                {
                    byte[]? verifiedComp = VerifySivAndOpenCompressed(pkt0, persona, entry.MasterKey, entry.MacKey);
                    if (verifiedComp is not null)
                    {
                        lockedPersona = persona;
                        lockedProfile = entry.Profile;
                        lockedMasterKey = entry.MasterKey;
                        lockedMacKey = entry.MacKey;
                        comp0Data = verifiedComp;
                        break;
                    }
                }
                if (lockedProfile is not null) break;
            }

            if (lockedProfile is null || lockedMasterKey is null || lockedMacKey is null || comp0Data is null)
                return null;

            PassphraseProfile matchedProfile = lockedProfile;
            byte[] firstCompressed = comp0Data;

            if (partsUtf8.Length == 1)
            {
                int maxOut = Math.Max(firstCompressed.Length * 12 + 256, 4096);
                Action<string>? cb0 = onDelta is not null ? delta => onDelta(delta, matchedProfile) : null;
                byte[]? plain0Bytes = model.Decompress(firstCompressed, maxOut, cb0);
                if (plain0Bytes is null || plain0Bytes.Length == 0) return null;
                return (Encoding.UTF8.GetString(plain0Bytes), matchedProfile);
            }

            int count = partsUtf8.Length;
            object stateLock = new();
            string?[] plainChunks = new string?[count];
            bool failed = false;
            bool chunk0Done = onDelta is null;
            int nextToEmit = 1;

            byte[] mkCopy = lockedMasterKey;
            byte[] macCopy = lockedMacKey;
            int personaCopy = lockedPersona;

            Parallel.For(0, count, idx =>
            {
                lock (stateLock)
                {
                    if (failed) return;
                }

                if (idx == 0)
                {
                    int maxOut0 = Math.Max(firstCompressed.Length * 12 + 256, 4096);
                    Action<string>? cb0 = onDelta is not null
                        ? delta =>
                        {
                            lock (stateLock)
                            {
                                if (!failed) onDelta(delta, matchedProfile);
                            }
                        }
                        : null;

                    byte[]? p0Bytes = model.Decompress(firstCompressed, maxOut0, cb0);
                    if (p0Bytes is null || p0Bytes.Length == 0)
                    {
                        lock (stateLock) { failed = true; }
                        return;
                    }
                    string p0 = Encoding.UTF8.GetString(p0Bytes);
                    lock (stateLock)
                    {
                        plainChunks[0] = p0;
                        chunk0Done = true;
                        if (onDelta is not null && !failed)
                        {
                            while (nextToEmit < count && plainChunks[nextToEmit] is { } ready)
                            {
                                onDelta(ready, matchedProfile);
                                nextToEmit++;
                            }
                        }
                    }
                    return;
                }

                byte[]? pkt = model.DecodeSpoken(personaCopy, partsUtf8[idx]);
                if (pkt is null || pkt.Length < MinHeaderLength + SivTagLength + 1)
                {
                    lock (stateLock) { failed = true; }
                    return;
                }

                byte[]? compSlice = VerifySivAndOpenCompressed(pkt, personaCopy, mkCopy, macCopy);
                if (compSlice is null)
                {
                    lock (stateLock) { failed = true; }
                    return;
                }

                int maxOut = Math.Max(compSlice.Length * 12 + 256, 4096);
                byte[]? plainBytes = model.Decompress(compSlice, maxOut, null);
                if (plainBytes is null || plainBytes.Length == 0)
                {
                    lock (stateLock) { failed = true; }
                    return;
                }
                string plainSlice = Encoding.UTF8.GetString(plainBytes);

                lock (stateLock)
                {
                    plainChunks[idx] = plainSlice;
                    if (onDelta is not null && chunk0Done && !failed)
                    {
                        while (nextToEmit < count && plainChunks[nextToEmit] is { } ready)
                        {
                            onDelta(ready, matchedProfile);
                            nextToEmit++;
                        }
                    }
                }
            });

            if (failed) return null;

            var sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (plainChunks[i] is null) return null;
                sb.Append(plainChunks[i]);
            }
            return (sb.ToString(), matchedProfile);
        }
        finally
        {
            foreach (var entry in preparedKeys)
            {
                CryptographicOperations.ZeroMemory(entry.MacKey);
            }
        }
    }

    public static List<CandidatePacket> ExtractCandidatePackets(string spokenText, int preferredPersona = 0)
    {
        var results = new List<CandidatePacket>(3);
        TinyChatLm? model = GetModel();
        if (model is null || string.IsNullOrEmpty(spokenText)) return results;

        string firstPart = spokenText.Split('。')[0];
        byte[] utf8 = Encoding.UTF8.GetBytes(firstPart);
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
        TinyChatLm model = GetModel()
            ?? throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);

        byte[] masterKey = crypto.DerivedMasterKey(passphrase);
        byte[] macKey = DeriveSivMacKey(masterKey);
        try
        {
            byte[]? comp = VerifySivAndOpenCompressed(candidate.Packet, candidate.PersonaToken, masterKey, macKey);
            if (comp is null)
                throw new WhisperCryptoException(WhisperCryptoErrorCode.AuthenticationFailed);

            int maxOut = Math.Max(comp.Length * 12 + 256, 4096);
            byte[]? plainUtf8 = model.Decompress(comp, maxOut, null);
            if (plainUtf8 is null || plainUtf8.Length == 0)
                throw new WhisperCryptoException(WhisperCryptoErrorCode.DecompressionFailed);

            return Encoding.UTF8.GetString(plainUtf8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    private static byte[]? VerifySivAndOpenCompressed(
        byte[] pkt,
        int personaToken,
        byte[] masterKey,
        byte[] macKey)
    {
        if (pkt.Length < MinHeaderLength + SivTagLength + 1) return null;

        ushort salt16 = (ushort)((pkt[0] << 8) | pkt[1]);
        ushort mask16 = TinyChatLm.LengthMask16(salt16);
        byte b2 = (byte)(pkt[2] ^ (byte)((mask16 >> 8) & 0xFF));
        int hdrLen = (b2 & 0x80) == 0 ? 3 : 4;
        if (pkt.Length < hdrLen + SivTagLength + 1) return null;

        ReadOnlySpan<byte> saltData = pkt.AsSpan(0, 2);
        ReadOnlySpan<byte> sivTag = pkt.AsSpan(hdrLen, SivTagLength);
        ReadOnlySpan<byte> ciphertext = pkt.AsSpan(hdrLen + SivTagLength);

        byte[] candidateCompressed = ChaCha20Xor(masterKey, saltData, sivTag, ciphertext);
        byte[] expectedTag = ComputeSivTag48(macKey, personaToken, saltData, candidateCompressed);

        return CryptographicOperations.FixedTimeEquals(expectedTag, sivTag) ? candidateCompressed : null;
    }

    private static byte[] DeriveSivMacKey(byte[] masterKey) =>
        HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: masterKey,
            outputLength: 32,
            salt: SivMacSalt,
            info: SivMacInfo);

    private static byte[] ComputeSivTag48(
        byte[] macKey,
        int personaToken,
        ReadOnlySpan<byte> saltData,
        ReadOnlySpan<byte> compressedPlaintext)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
        Span<byte> pByte = stackalloc byte[1] { (byte)(personaToken & 0xFF) };
        hmac.AppendData(pByte);
        hmac.AppendData(saltData);
        hmac.AppendData(compressedPlaintext);
        byte[] full = hmac.GetHashAndReset();
        return full.AsSpan(0, SivTagLength).ToArray();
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
