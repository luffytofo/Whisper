using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Whisper.Core;

public sealed record SaltedBitStream(byte[] Nonce, byte[] CiphertextAndTag);

public sealed class SaltedCrypto
{
    public const string DefaultPassphrase = "whisper-public-default-v1";

    public const int NonceLength = 12;
    public const int TagLength = 16;
    public const int BlockAlignment = 8;
    public const int MinimumCiphertextLength = BlockAlignment;

    public static readonly byte[] Argon2Salt = Encoding.UTF8.GetBytes("Whisper.Protocol.v1.Argon2id.Salt");
    public const uint Argon2Iterations = 3;
    public const uint Argon2MemoryKiB = 65_536;
    public const uint Argon2Parallelism = 1;

    public static readonly byte[] HkdfInfo = Encoding.UTF8.GetBytes("Whisper.v1.ChaCha20Poly1305.Key");
    public static readonly byte[] AeadAad = Encoding.UTF8.GetBytes("Whisper.v1");
    public static readonly byte[] MaskDomain = Encoding.UTF8.GetBytes("Whisper.v1.BitMask");

    private readonly object _cacheLock = new();
    private readonly Dictionary<string, byte[]> _masterKeyCache = new();

    public SaltedBitStream EncryptToBitStream(string plaintext, string passphrase)
    {
        byte[] nonce = RandomBytes(NonceLength);
        byte[] paddedPayload = BuildPaddedPayload(plaintext, randomPaddingSource: null);
        return SealPaddedPayload(paddedPayload, nonce, passphrase);
    }

    public SaltedBitStream EncryptToBitStreamDeterministic(
        string plaintext,
        string passphrase,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> paddingBytes)
    {
        if (nonce.Length != NonceLength)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
        byte[] paddedPayload = BuildPaddedPayload(plaintext, paddingBytes);
        return SealPaddedPayload(paddedPayload, nonce, passphrase);
    }

    private SaltedBitStream SealPaddedPayload(ReadOnlySpan<byte> paddedPayload, ReadOnlySpan<byte> nonce, string passphrase)
    {
        byte[] masterKey = DerivedMasterKey(passphrase);
        byte[] messageKey = DeriveMessageKey(masterKey, nonce);
        try
        {
            var (ciphertext, tag) = ChaCha20Poly1305Engine.Seal(messageKey, nonce, paddedPayload, AeadAad);
            byte[] combined = new byte[ciphertext.Length + tag.Length];
            Buffer.BlockCopy(ciphertext, 0, combined, 0, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, combined, ciphertext.Length, tag.Length);
            return new SaltedBitStream(nonce.ToArray(), combined);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(messageKey);
        }
    }

    public string DecryptFromBitStream(SaltedBitStream stream, string passphrase)
    {
        if (stream.Nonce.Length != NonceLength)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);
        if (stream.CiphertextAndTag.Length < MinimumCiphertextLength + TagLength)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        int ctLen = stream.CiphertextAndTag.Length - TagLength;
        if (ctLen % BlockAlignment != 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        ReadOnlySpan<byte> ciphertext = stream.CiphertextAndTag.AsSpan(0, ctLen);
        ReadOnlySpan<byte> tag = stream.CiphertextAndTag.AsSpan(ctLen, TagLength);

        byte[] masterKey = DerivedMasterKey(passphrase);
        byte[] messageKey = DeriveMessageKey(masterKey, stream.Nonce);
        byte[] opened;
        try
        {
            opened = ChaCha20Poly1305Engine.Open(messageKey, stream.Nonce, ciphertext, tag, AeadAad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(messageKey);
        }

        if (opened.Length == 0 || (opened[0] & 0x80) != 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);

        bool isCompressed = (opened[0] & 0x40) != 0;
        int padLen = opened[0] & 0x3F;
        if (padLen >= BlockAlignment || 1 + padLen >= opened.Length)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);

        int bodyLen = opened.Length - 1 - padLen;
        return CompactTextCodec.Decode(opened.AsSpan(1, bodyLen), isCompressed);
    }

    private static byte[] BuildPaddedPayload(string plaintext, ReadOnlySpan<byte> randomPaddingSource)
    {
        if (string.IsNullOrEmpty(plaintext))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);

        var (rawBody, isCompressed) = CompactTextCodec.EncodeOptimal(plaintext);
        if (rawBody.Length == 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);
        if (rawBody.Length > 65_535)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.PayloadTooLarge);

        int unpaddedLen = 1 + rawBody.Length;
        int padLen = (BlockAlignment - (unpaddedLen % BlockAlignment)) % BlockAlignment;
        byte header = (byte)((isCompressed ? 0x40 : 0x00) | padLen);

        byte[] padded = new byte[unpaddedLen + padLen];
        padded[0] = header;
        Buffer.BlockCopy(rawBody, 0, padded, 1, rawBody.Length);
        if (padLen > 0)
        {
            if (!randomPaddingSource.IsEmpty)
            {
                if (randomPaddingSource.Length < padLen)
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
                randomPaddingSource[..padLen].CopyTo(padded.AsSpan(unpaddedLen, padLen));
            }
            else
            {
                RandomNumberGenerator.Fill(padded.AsSpan(unpaddedLen, padLen));
            }
        }
        return padded;
    }

    public static List<ulong> PackToSymbols(SaltedBitStream stream, int bitsPerSymbol)
    {
        const int nonceBits = NonceLength * 8;
        int unpaddedAfterNonceBits = stream.CiphertextAndTag.Length * 8 + 1;
        int totalRawBits = nonceBits + unpaddedAfterNonceBits;
        int remainder = totalRawBits % bitsPerSymbol;
        int padZeros = (remainder == 0) ? 0 : (bitsPerSymbol - remainder);
        int afterNonceBits = unpaddedAfterNonceBits + padZeros;

        byte[] bits = new byte[nonceBits + afterNonceBits];
        int bitPos = 0;

        foreach (byte b in stream.Nonce)
        {
            for (int shift = 7; shift >= 0; shift--)
            {
                bits[bitPos++] = (byte)((b >> shift) & 1);
            }
        }

        byte[] postBits = new byte[afterNonceBits];
        int pIdx = 0;
        foreach (byte b in stream.CiphertextAndTag)
        {
            for (int shift = 7; shift >= 0; shift--)
            {
                postBits[pIdx++] = (byte)((b >> shift) & 1);
            }
        }
        postBits[pIdx] = 1; // Trailing stop bit; remainder are zeros

        byte[] maskBytes = PublicMaskStream(stream.Nonce, (afterNonceBits + 7) / 8);
        for (int idx = 0; idx < afterNonceBits; idx++)
        {
            byte maskBit = (byte)((maskBytes[idx / 8] >> (7 - (idx % 8))) & 1);
            bits[bitPos++] = (byte)(postBits[idx] ^ maskBit);
        }

        var symbols = new List<ulong>(bits.Length / bitsPerSymbol);
        for (int i = 0; i < bits.Length; i += bitsPerSymbol)
        {
            ulong val = 0;
            for (int j = 0; j < bitsPerSymbol; j++)
            {
                val = (val << 1) | bits[i + j];
            }
            symbols.Add(val);
        }
        return symbols;
    }

    public static SaltedBitStream UnpackFromSymbols(IReadOnlyList<ulong> symbols, int bitsPerSymbol)
    {
        const int nonceBits = NonceLength * 8;
        int totalBits = symbols.Count * bitsPerSymbol;
        int minRequiredBits = nonceBits + (MinimumCiphertextLength + TagLength) * 8 + 1;
        if (totalBits < minRequiredBits)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        byte[] bits = new byte[totalBits];
        int pos = 0;
        foreach (ulong sym in symbols)
        {
            for (int shift = bitsPerSymbol - 1; shift >= 0; shift--)
            {
                bits[pos++] = (byte)((sym >> shift) & 1);
            }
        }

        byte[] nonce = new byte[NonceLength];
        for (int bIdx = 0; bIdx < NonceLength; bIdx++)
        {
            byte b = 0;
            for (int j = 0; j < 8; j++)
            {
                b = (byte)((b << 1) | bits[bIdx * 8 + j]);
            }
            nonce[bIdx] = b;
        }

        int afterNonceBits = totalBits - nonceBits;
        byte[] maskBytes = PublicMaskStream(nonce, (afterNonceBits + 7) / 8);
        byte[] postBits = new byte[afterNonceBits];
        for (int idx = 0; idx < afterNonceBits; idx++)
        {
            byte maskBit = (byte)((maskBytes[idx / 8] >> (7 - (idx % 8))) & 1);
            postBits[idx] = (byte)(bits[nonceBits + idx] ^ maskBit);
        }

        int? markerIndex = null;
        int minSearchIdx = Math.Max(0, postBits.Length - bitsPerSymbol);
        for (int idx = postBits.Length - 1; idx >= minSearchIdx; idx--)
        {
            if (postBits[idx] == 1)
            {
                markerIndex = idx;
                break;
            }
        }

        if (!markerIndex.HasValue || markerIndex.Value < (MinimumCiphertextLength + TagLength) * 8 || markerIndex.Value % 8 != 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        int byteCount = markerIndex.Value / 8;
        byte[] ciphertextAndTag = new byte[byteCount];
        for (int bIdx = 0; bIdx < byteCount; bIdx++)
        {
            byte b = 0;
            int start = bIdx * 8;
            for (int j = 0; j < 8; j++)
            {
                b = (byte)((b << 1) | postBits[start + j]);
            }
            ciphertextAndTag[bIdx] = b;
        }

        return new SaltedBitStream(nonce, ciphertextAndTag);
    }

    public void PrewarmPassphrases(IEnumerable<string> passphrases)
    {
        foreach (string pass in passphrases)
        {
            _ = DerivedMasterKey(pass);
        }
    }

    public byte[] DerivedMasterKey(string passphrase)
    {
        string effectivePass = string.IsNullOrEmpty(passphrase) ? DefaultPassphrase : passphrase;

        lock (_cacheLock)
        {
            if (_masterKeyCache.TryGetValue(effectivePass, out byte[]? cached))
            {
                return cached;
            }
        }

        byte[] derived = Argon2id.Hash(
            Encoding.UTF8.GetBytes(effectivePass),
            Argon2Salt,
            ReadOnlySpan<byte>.Empty,
            ReadOnlySpan<byte>.Empty,
            Argon2Iterations,
            Argon2MemoryKiB,
            Argon2Parallelism,
            32);

        lock (_cacheLock)
        {
            if (_masterKeyCache.Count >= 64)
            {
                _masterKeyCache.Clear();
            }
            _masterKeyCache[effectivePass] = derived;
        }

        return derived;
    }

    public static byte[] DeriveMessageKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> nonce) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey.ToArray(), 32, nonce.ToArray(), HkdfInfo);

    public static byte[] PublicMaskStream(ReadOnlySpan<byte> nonce, int byteCount)
    {
        byte[] outBytes = new byte[((byteCount + 31) / 32) * 32];
        byte[] blockInput = new byte[nonce.Length + MaskDomain.Length + 4];
        nonce.CopyTo(blockInput);
        MaskDomain.CopyTo(blockInput.AsSpan(nonce.Length));

        uint counter = 0;
        int written = 0;
        Span<byte> digest = stackalloc byte[32];
        while (written < byteCount)
        {
            BinaryPrimitives.WriteUInt32BigEndian(blockInput.AsSpan(nonce.Length + MaskDomain.Length, 4), counter);
            SHA256.HashData(blockInput, digest);
            digest.CopyTo(outBytes.AsSpan(written, 32));
            written += 32;
            counter++;
        }
        return outBytes;
    }

    public static byte[] RandomBytes(int count)
    {
        byte[] bytes = new byte[count];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }
}
