using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Whisper.Core;

/// <summary>
/// Pure-managed RFC 8439 ChaCha20-Poly1305 AEAD implementation.
/// Required so Windows 10 builds prior to CNG ChaCha20 support run identically to Windows 11 &amp; macOS.
/// </summary>
public static class ChaCha20Poly1305Engine
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;

    private static readonly BigInteger PolyPrime = (BigInteger.One << 130) - 5;
    private static readonly BigInteger Mask128 = (BigInteger.One << 128) - 1;

    public static (byte[] Ciphertext, byte[] Tag) Seal(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> associatedData)
    {
        ValidateKeyAndNonce(key, nonce);

        byte[] ciphertext = new byte[plaintext.Length];
        ChaCha20Xor(key, 1, nonce, plaintext, ciphertext);

        Span<byte> otk = stackalloc byte[64];
        try
        {
            ChaCha20Block(key, 0, nonce, otk);
            byte[] tag = new byte[TagSize];
            ComputePoly1305Tag(otk[..32], associatedData, ciphertext, tag);
            return (ciphertext, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(otk);
        }
    }

    public static byte[] Open(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> tag,
        ReadOnlySpan<byte> associatedData)
    {
        ValidateKeyAndNonce(key, nonce);
        if (tag.Length != TagSize)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.AuthenticationFailed);

        Span<byte> otk = stackalloc byte[64];
        Span<byte> expectedTag = stackalloc byte[TagSize];
        try
        {
            ChaCha20Block(key, 0, nonce, otk);
            ComputePoly1305Tag(otk[..32], associatedData, ciphertext, expectedTag);
            if (!CryptographicOperations.FixedTimeEquals(expectedTag, tag))
            {
                throw new WhisperCryptoException(WhisperCryptoErrorCode.AuthenticationFailed);
            }

            byte[] plaintext = new byte[ciphertext.Length];
            ChaCha20Xor(key, 1, nonce, ciphertext, plaintext);
            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(otk);
            CryptographicOperations.ZeroMemory(expectedTag);
        }
    }

    public static void ChaCha20Block(
        ReadOnlySpan<byte> key,
        uint counter,
        ReadOnlySpan<byte> nonce,
        Span<byte> output64)
    {
        Span<uint> state = stackalloc uint[16];
        Span<uint> working = stackalloc uint[16];

        state[0] = 0x61707865;
        state[1] = 0x3320646e;
        state[2] = 0x79622d32;
        state[3] = 0x6b206574;

        for (int i = 0; i < 8; i++)
        {
            state[4 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));
        }

        state[12] = counter;
        state[13] = BinaryPrimitives.ReadUInt32LittleEndian(nonce.Slice(0, 4));
        state[14] = BinaryPrimitives.ReadUInt32LittleEndian(nonce.Slice(4, 4));
        state[15] = BinaryPrimitives.ReadUInt32LittleEndian(nonce.Slice(8, 4));

        state.CopyTo(working);
        for (int i = 0; i < 10; i++)
        {
            QuarterRound(working, 0, 4, 8, 12);
            QuarterRound(working, 1, 5, 9, 13);
            QuarterRound(working, 2, 6, 10, 14);
            QuarterRound(working, 3, 7, 11, 15);
            QuarterRound(working, 0, 5, 10, 15);
            QuarterRound(working, 1, 6, 11, 12);
            QuarterRound(working, 2, 7, 8, 13);
            QuarterRound(working, 3, 4, 9, 14);
        }

        for (int i = 0; i < 16; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output64.Slice(i * 4, 4), working[i] + state[i]);
        }

        CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(state));
        CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(working));
    }

    private static void QuarterRound(Span<uint> x, int a, int b, int c, int d)
    {
        x[a] += x[b]; x[d] = BitOperations.RotateLeft(x[d] ^ x[a], 16);
        x[c] += x[d]; x[b] = BitOperations.RotateLeft(x[b] ^ x[c], 12);
        x[a] += x[b]; x[d] = BitOperations.RotateLeft(x[d] ^ x[a], 8);
        x[c] += x[d]; x[b] = BitOperations.RotateLeft(x[b] ^ x[c], 7);
    }

    private static void ChaCha20Xor(
        ReadOnlySpan<byte> key,
        uint initialCounter,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> input,
        Span<byte> output)
    {
        Span<byte> keyStream = stackalloc byte[64];
        try
        {
            uint counter = initialCounter;
            int offset = 0;
            while (offset < input.Length)
            {
                ChaCha20Block(key, counter, nonce, keyStream);
                int blockLen = Math.Min(64, input.Length - offset);
                for (int i = 0; i < blockLen; i++)
                {
                    output[offset + i] = (byte)(input[offset + i] ^ keyStream[i]);
                }
                offset += blockLen;
                counter++;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyStream);
        }
    }

    private static void ComputePoly1305Tag(
        ReadOnlySpan<byte> oneTimeKey32,
        ReadOnlySpan<byte> aad,
        ReadOnlySpan<byte> ciphertext,
        Span<byte> tagOut16)
    {
        Span<byte> rBytes = stackalloc byte[16];
        oneTimeKey32[..16].CopyTo(rBytes);
        rBytes[3] &= 15;
        rBytes[7] &= 15;
        rBytes[11] &= 15;
        rBytes[15] &= 15;
        rBytes[4] &= 252;
        rBytes[8] &= 252;
        rBytes[12] &= 252;

        BigInteger r = new BigInteger(rBytes, isUnsigned: true, isBigEndian: false);
        BigInteger s = new BigInteger(oneTimeKey32.Slice(16, 16), isUnsigned: true, isBigEndian: false);
        BigInteger acc = BigInteger.Zero;

        AccumulatePoly1305Blocks(aad, r, ref acc);
        AccumulatePoly1305Blocks(ciphertext, r, ref acc);

        Span<byte> lengths = stackalloc byte[17];
        BinaryPrimitives.WriteUInt64LittleEndian(lengths[..8], (ulong)aad.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(lengths.Slice(8, 8), (ulong)ciphertext.Length);
        lengths[16] = 1;
        BigInteger lenBlock = new BigInteger(lengths, isUnsigned: true, isBigEndian: false);
        acc = ((acc + lenBlock) * r) % PolyPrime;

        BigInteger finalTag = (acc + s) & Mask128;
        tagOut16.Clear();
        finalTag.TryWriteBytes(tagOut16, out _, isUnsigned: true, isBigEndian: false);
        CryptographicOperations.ZeroMemory(rBytes);
    }

    private static void AccumulatePoly1305Blocks(ReadOnlySpan<byte> data, BigInteger r, ref BigInteger acc)
    {
        Span<byte> paddedBlock = stackalloc byte[17];
        int off = 0;
        while (off < data.Length)
        {
            int chunk = Math.Min(16, data.Length - off);
            paddedBlock.Clear();
            data.Slice(off, chunk).CopyTo(paddedBlock);
            // Padded with zero to 16-byte multiple per RFC 8439 §2.8, then 0x01 terminator byte
            paddedBlock[16] = 1;
            BigInteger n = new BigInteger(paddedBlock, isUnsigned: true, isBigEndian: false);
            acc = ((acc + n) * r) % PolyPrime;
            off += chunk;
        }
    }

    private static void ValidateKeyAndNonce(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce)
    {
        if (key.Length != KeySize || nonce.Length != NonceSize)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
    }
}
