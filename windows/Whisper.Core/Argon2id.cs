using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Whisper.Core;

/// <summary>
/// Portable zero-dependency RFC 9106 Argon2id (0x13) + RFC 7693 BLAKE2b implementation,
/// matching <c>macos/Sources/CArgon2/argon2id.c</c> bit-for-bit.
/// </summary>
public static class Argon2id
{
    private const int BlockSizeBytes = 1024;
    private const int QwordsInBlock = 128;
    private const uint SyncPoints = 4;
    private const uint Argon2Version = 0x13;
    private const uint Argon2TypeId = 2;

    private static readonly ulong[] Blake2bIV =
    {
        0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL,
        0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
        0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL,
        0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL
    };

    private static readonly byte[,] Blake2bSigma =
    {
        {  0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15 },
        { 14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3 },
        { 11,  8, 12,  0,  5,  2, 15, 13, 10, 14,  3,  6,  7,  1,  9,  4 },
        {  7,  9,  3,  1, 13, 12, 11, 14,  2,  6,  5, 10,  4,  0, 15,  8 },
        {  9,  0,  5,  7,  2,  4, 10, 15, 14,  1, 11, 12,  6,  8,  3, 13 },
        {  2, 12,  6, 10,  0, 11,  8,  3,  4, 13,  7,  5, 15, 14,  1,  9 },
        { 12,  5,  1, 15, 14, 13,  4, 10,  0,  7,  6,  3,  9,  2,  8, 11 },
        { 13, 11,  7, 14, 12,  1,  3,  9,  5,  0, 15,  4,  8,  6,  2, 10 },
        {  6, 15, 14,  9, 11,  3,  0,  8, 12,  2, 13,  7,  1,  4, 10,  5 },
        { 10,  2,  8,  4,  7,  6,  1,  5, 15, 11,  9, 14,  3, 12, 13,  0 },
        {  0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15 },
        { 14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3 }
    };

    private struct Blake2bState
    {
        public ulong H0, H1, H2, H3, H4, H5, H6, H7;
        public ulong T0, T1;
        public ulong F0;
        public byte[] Buf;
        public int BufLen;
        public int OutLen;
    }

    public static byte[] Hash(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> secret,
        ReadOnlySpan<byte> associatedData,
        uint iterations,
        uint memoryKiB,
        uint parallelism,
        int outputLength)
    {
        if (outputLength < 4)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.KeyDerivationFailed);
        if (parallelism < 1 || parallelism > 0xFFFFFF || iterations < 1 || memoryKiB < 8 * parallelism)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.KeyDerivationFailed);

        uint segmentLength = memoryKiB / (parallelism * SyncPoints);
        uint laneLength = segmentLength * SyncPoints;
        uint memoryBlocks = laneLength * parallelism;

        ulong[] memory = new ulong[(long)memoryBlocks * QwordsInBlock];
        Span<ulong> blockR = stackalloc ulong[QwordsInBlock];
        Span<ulong> blockTmp = stackalloc ulong[QwordsInBlock];
        Span<ulong> zeroBlock = stackalloc ulong[QwordsInBlock];
        Span<ulong> addressBlock = stackalloc ulong[QwordsInBlock];
        Span<ulong> inputBlock = stackalloc ulong[QwordsInBlock];
        Span<ulong> finalBlock = stackalloc ulong[QwordsInBlock];

        byte[] blockHash = new byte[72];
        byte[] blockBytes = new byte[BlockSizeBytes];
        byte[] finalBytes = new byte[BlockSizeBytes];

        try
        {
            // 1. Compute initial 64-byte H_0
            var h0State = Blake2bInit(64);
            Blake2bUpdateU32(ref h0State, parallelism);
            Blake2bUpdateU32(ref h0State, (uint)outputLength);
            Blake2bUpdateU32(ref h0State, memoryKiB);
            Blake2bUpdateU32(ref h0State, iterations);
            Blake2bUpdateU32(ref h0State, Argon2Version);
            Blake2bUpdateU32(ref h0State, Argon2TypeId);
            Blake2bUpdateU32(ref h0State, (uint)password.Length);
            if (!password.IsEmpty) Blake2bUpdate(ref h0State, password);
            Blake2bUpdateU32(ref h0State, (uint)salt.Length);
            if (!salt.IsEmpty) Blake2bUpdate(ref h0State, salt);
            Blake2bUpdateU32(ref h0State, (uint)secret.Length);
            if (!secret.IsEmpty) Blake2bUpdate(ref h0State, secret);
            Blake2bUpdateU32(ref h0State, (uint)associatedData.Length);
            if (!associatedData.IsEmpty) Blake2bUpdate(ref h0State, associatedData);
            Blake2bFinal(ref h0State, blockHash);

            // 2. Fill first two blocks of each lane
            for (uint l = 0; l < parallelism; l++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(blockHash.AsSpan(68, 4), l);

                BinaryPrimitives.WriteUInt32LittleEndian(blockHash.AsSpan(64, 4), 0);
                Blake2bLong(blockBytes, BlockSizeBytes, blockHash);
                int dst0 = (int)(l * laneLength) * QwordsInBlock;
                for (int i = 0; i < QwordsInBlock; i++)
                {
                    memory[dst0 + i] = BinaryPrimitives.ReadUInt64LittleEndian(blockBytes.AsSpan(i * 8, 8));
                }

                BinaryPrimitives.WriteUInt32LittleEndian(blockHash.AsSpan(64, 4), 1);
                Blake2bLong(blockBytes, BlockSizeBytes, blockHash);
                int dst1 = (int)(l * laneLength + 1) * QwordsInBlock;
                for (int i = 0; i < QwordsInBlock; i++)
                {
                    memory[dst1 + i] = BinaryPrimitives.ReadUInt64LittleEndian(blockBytes.AsSpan(i * 8, 8));
                }
            }

            // 3. Iterate passes, slices, and lanes
            zeroBlock.Clear();
            for (uint pass = 0; pass < iterations; pass++)
            {
                for (uint slice = 0; slice < SyncPoints; slice++)
                {
                    for (uint lane = 0; lane < parallelism; lane++)
                    {
                        bool dataIndependent = pass == 0 && slice < SyncPoints / 2;
                        uint startingIndex = (pass == 0 && slice == 0) ? 2u : 0u;

                        if (dataIndependent)
                        {
                            inputBlock.Clear();
                            inputBlock[0] = pass;
                            inputBlock[1] = lane;
                            inputBlock[2] = slice;
                            inputBlock[3] = memoryBlocks;
                            inputBlock[4] = iterations;
                            inputBlock[5] = Argon2TypeId;
                            NextAddresses(addressBlock, inputBlock, zeroBlock, blockR, blockTmp);
                        }

                        uint currOffset = lane * laneLength + slice * segmentLength + startingIndex;
                        uint prevOffset = (currOffset % laneLength == 0)
                            ? (currOffset + laneLength - 1)
                            : (currOffset - 1);

                        for (uint index = startingIndex; index < segmentLength; index++, currOffset++, prevOffset++)
                        {
                            if (currOffset % laneLength == 1)
                            {
                                prevOffset = currOffset - 1;
                            }

                            ulong pseudoRand;
                            if (dataIndependent)
                            {
                                int addrIdx = (int)(index % QwordsInBlock);
                                if (addrIdx == 0 && index > 0)
                                {
                                    NextAddresses(addressBlock, inputBlock, zeroBlock, blockR, blockTmp);
                                }
                                pseudoRand = addressBlock[addrIdx];
                            }
                            else
                            {
                                pseudoRand = memory[(int)prevOffset * QwordsInBlock];
                            }

                            uint refLane = (uint)((pseudoRand >> 32) % parallelism);
                            if (pass == 0 && slice == 0)
                            {
                                refLane = lane;
                            }

                            uint refIndex = IndexAlpha(
                                pass, slice, lane, index,
                                segmentLength, laneLength,
                                (uint)(pseudoRand & 0xFFFFFFFFUL),
                                refLane);

                            ReadOnlySpan<ulong> prevSpan = memory.AsSpan((int)prevOffset * QwordsInBlock, QwordsInBlock);
                            ReadOnlySpan<ulong> refSpan = memory.AsSpan((int)(refLane * laneLength + refIndex) * QwordsInBlock, QwordsInBlock);
                            Span<ulong> currSpan = memory.AsSpan((int)currOffset * QwordsInBlock, QwordsInBlock);

                            FillBlock(prevSpan, refSpan, currSpan, pass > 0, blockR, blockTmp);
                        }
                    }
                }
            }

            // 4. Finalize: XOR last column of all lanes and apply H'
            memory.AsSpan((int)(laneLength - 1) * QwordsInBlock, QwordsInBlock).CopyTo(finalBlock);
            for (uint l = 1; l < parallelism; l++)
            {
                int lastIdx = (int)(l * laneLength + (laneLength - 1)) * QwordsInBlock;
                for (int i = 0; i < QwordsInBlock; i++)
                {
                    finalBlock[i] ^= memory[lastIdx + i];
                }
            }

            for (int i = 0; i < QwordsInBlock; i++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(finalBytes.AsSpan(i * 8, 8), finalBlock[i]);
            }

            byte[] output = new byte[outputLength];
            Blake2bLong(output, outputLength, finalBytes);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(memory.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(blockR));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(blockTmp));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(addressBlock));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(inputBlock));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(finalBlock));
            CryptographicOperations.ZeroMemory(blockHash);
            CryptographicOperations.ZeroMemory(blockBytes);
            CryptographicOperations.ZeroMemory(finalBytes);
        }
    }

    private static ulong FBlaMka(ulong x, ulong y)
    {
        const ulong mask32 = 0xFFFFFFFFUL;
        ulong xy = (x & mask32) * (y & mask32);
        return x + y + 2UL * xy;
    }

    private static void GArgon(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
    {
        a = FBlaMka(a, b);
        d = BitOperations.RotateRight(d ^ a, 32);
        c = FBlaMka(c, d);
        b = BitOperations.RotateRight(b ^ c, 24);
        a = FBlaMka(a, b);
        d = BitOperations.RotateRight(d ^ a, 16);
        c = FBlaMka(c, d);
        b = BitOperations.RotateRight(b ^ c, 63);
    }

    private static void Blake2RoundNoMsg(
        Span<ulong> v,
        int i0, int i1, int i2, int i3,
        int i4, int i5, int i6, int i7,
        int i8, int i9, int i10, int i11,
        int i12, int i13, int i14, int i15)
    {
        GArgon(ref v[i0], ref v[i4], ref v[i8], ref v[i12]);
        GArgon(ref v[i1], ref v[i5], ref v[i9], ref v[i13]);
        GArgon(ref v[i2], ref v[i6], ref v[i10], ref v[i14]);
        GArgon(ref v[i3], ref v[i7], ref v[i11], ref v[i15]);
        GArgon(ref v[i0], ref v[i5], ref v[i10], ref v[i15]);
        GArgon(ref v[i1], ref v[i6], ref v[i11], ref v[i12]);
        GArgon(ref v[i2], ref v[i7], ref v[i8], ref v[i13]);
        GArgon(ref v[i3], ref v[i4], ref v[i9], ref v[i14]);
    }

    private static void FillBlock(
        ReadOnlySpan<ulong> prevBlock,
        ReadOnlySpan<ulong> refBlock,
        Span<ulong> nextBlock,
        bool withXor,
        Span<ulong> blockR,
        Span<ulong> blockTmp)
    {
        for (int i = 0; i < QwordsInBlock; i++)
        {
            blockR[i] = refBlock[i] ^ prevBlock[i];
        }
        blockR.CopyTo(blockTmp);

        if (withXor)
        {
            for (int i = 0; i < QwordsInBlock; i++)
            {
                blockTmp[i] ^= nextBlock[i];
            }
        }

        for (int i = 0; i < 8; i++)
        {
            int b = 16 * i;
            Blake2RoundNoMsg(
                blockR,
                b + 0, b + 1, b + 2, b + 3,
                b + 4, b + 5, b + 6, b + 7,
                b + 8, b + 9, b + 10, b + 11,
                b + 12, b + 13, b + 14, b + 15);
        }

        for (int i = 0; i < 8; i++)
        {
            int b = 2 * i;
            Blake2RoundNoMsg(
                blockR,
                b + 0, b + 1, b + 16, b + 17,
                b + 32, b + 33, b + 48, b + 49,
                b + 64, b + 65, b + 80, b + 81,
                b + 96, b + 97, b + 112, b + 113);
        }

        for (int i = 0; i < QwordsInBlock; i++)
        {
            nextBlock[i] = blockTmp[i] ^ blockR[i];
        }
    }

    private static void NextAddresses(
        Span<ulong> addressBlock,
        Span<ulong> inputBlock,
        ReadOnlySpan<ulong> zeroBlock,
        Span<ulong> blockR,
        Span<ulong> blockTmp)
    {
        inputBlock[6] += 1;
        FillBlock(zeroBlock, inputBlock, addressBlock, false, blockR, blockTmp);
        FillBlock(zeroBlock, addressBlock, addressBlock, false, blockR, blockTmp);
    }

    private static uint IndexAlpha(
        uint pass,
        uint slice,
        uint lane,
        uint index,
        uint segmentLength,
        uint laneLength,
        uint pseudoRand,
        uint refLane)
    {
        bool sameLane = refLane == lane;
        uint referenceAreaSize;
        if (pass == 0)
        {
            if (slice == 0)
            {
                referenceAreaSize = index - 1;
            }
            else
            {
                referenceAreaSize = sameLane
                    ? (slice * segmentLength + index - 1)
                    : (slice * segmentLength + (index == 0 ? unchecked((uint)-1) : 0));
            }
        }
        else
        {
            referenceAreaSize = sameLane
                ? (laneLength - segmentLength + index - 1)
                : (laneLength - segmentLength + (index == 0 ? unchecked((uint)-1) : 0));
        }

        ulong relativePosition = pseudoRand;
        relativePosition = (relativePosition * relativePosition) >> 32;
        relativePosition = referenceAreaSize - 1 - (((ulong)referenceAreaSize * relativePosition) >> 32);

        uint startPosition = 0;
        if (pass != 0)
        {
            startPosition = (slice == SyncPoints - 1) ? 0 : (slice + 1) * segmentLength;
        }

        ulong absolutePosition = (startPosition + relativePosition) % laneLength;
        return (uint)absolutePosition;
    }

    // MARK: - RFC 7693 BLAKE2b

    private static Blake2bState Blake2bInit(int outLen)
    {
        var state = new Blake2bState
        {
            H0 = Blake2bIV[0] ^ (0x01010000UL ^ (ulong)outLen),
            H1 = Blake2bIV[1],
            H2 = Blake2bIV[2],
            H3 = Blake2bIV[3],
            H4 = Blake2bIV[4],
            H5 = Blake2bIV[5],
            H6 = Blake2bIV[6],
            H7 = Blake2bIV[7],
            Buf = new byte[128],
            OutLen = outLen
        };
        return state;
    }

    private static void Blake2bIncrementCounter(ref Blake2bState state, ulong inc)
    {
        state.T0 += inc;
        if (state.T0 < inc)
        {
            state.T1 += 1;
        }
    }

    private static void Blake2bCompress(ref Blake2bState state, ReadOnlySpan<byte> block)
    {
        Span<ulong> m = stackalloc ulong[16];
        Span<ulong> v = stackalloc ulong[16];

        for (int i = 0; i < 16; i++)
        {
            m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(i * 8, 8));
        }

        v[0] = state.H0;
        v[1] = state.H1;
        v[2] = state.H2;
        v[3] = state.H3;
        v[4] = state.H4;
        v[5] = state.H5;
        v[6] = state.H6;
        v[7] = state.H7;
        for (int i = 0; i < 8; i++)
        {
            v[i + 8] = Blake2bIV[i];
        }

        v[12] ^= state.T0;
        v[13] ^= state.T1;
        v[14] ^= state.F0;
        v[15] ^= 0;

        for (int r = 0; r < 12; r++)
        {
            B2G(r, 0, ref v[0], ref v[4], ref v[8], ref v[12], m);
            B2G(r, 1, ref v[1], ref v[5], ref v[9], ref v[13], m);
            B2G(r, 2, ref v[2], ref v[6], ref v[10], ref v[14], m);
            B2G(r, 3, ref v[3], ref v[7], ref v[11], ref v[15], m);
            B2G(r, 4, ref v[0], ref v[5], ref v[10], ref v[15], m);
            B2G(r, 5, ref v[1], ref v[6], ref v[11], ref v[12], m);
            B2G(r, 6, ref v[2], ref v[7], ref v[8], ref v[13], m);
            B2G(r, 7, ref v[3], ref v[4], ref v[9], ref v[14], m);
        }

        state.H0 ^= v[0] ^ v[8];
        state.H1 ^= v[1] ^ v[9];
        state.H2 ^= v[2] ^ v[10];
        state.H3 ^= v[3] ^ v[11];
        state.H4 ^= v[4] ^ v[12];
        state.H5 ^= v[5] ^ v[13];
        state.H6 ^= v[6] ^ v[14];
        state.H7 ^= v[7] ^ v[15];
    }

    private static void B2G(int r, int idx, ref ulong a, ref ulong b, ref ulong c, ref ulong d, ReadOnlySpan<ulong> m)
    {
        a = a + b + m[Blake2bSigma[r, 2 * idx + 0]];
        d = BitOperations.RotateRight(d ^ a, 32);
        c = c + d;
        b = BitOperations.RotateRight(b ^ c, 24);
        a = a + b + m[Blake2bSigma[r, 2 * idx + 1]];
        d = BitOperations.RotateRight(d ^ a, 16);
        c = c + d;
        b = BitOperations.RotateRight(b ^ c, 63);
    }

    private static void Blake2bUpdate(ref Blake2bState state, ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty) return;

        int left = state.BufLen;
        int fill = 128 - left;
        if (input.Length > fill)
        {
            state.BufLen = 0;
            input[..fill].CopyTo(state.Buf.AsSpan(left, fill));
            Blake2bIncrementCounter(ref state, 128);
            Blake2bCompress(ref state, state.Buf);
            input = input[fill..];

            while (input.Length > 128)
            {
                Blake2bIncrementCounter(ref state, 128);
                Blake2bCompress(ref state, input[..128]);
                input = input[128..];
            }
        }

        input.CopyTo(state.Buf.AsSpan(state.BufLen));
        state.BufLen += input.Length;
    }

    private static void Blake2bUpdateU32(ref Blake2bState state, uint v)
    {
        Span<byte> le = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(le, v);
        Blake2bUpdate(ref state, le);
    }

    private static void Blake2bFinal(ref Blake2bState state, Span<byte> output)
    {
        Span<byte> buffer = stackalloc byte[64];
        Blake2bIncrementCounter(ref state, (ulong)state.BufLen);
        state.F0 = ulong.MaxValue;
        if (state.BufLen < 128)
        {
            state.Buf.AsSpan(state.BufLen, 128 - state.BufLen).Clear();
        }
        Blake2bCompress(ref state, state.Buf);

        BinaryPrimitives.WriteUInt64LittleEndian(buffer[..8], state.H0);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(8, 8), state.H1);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(16, 8), state.H2);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(24, 8), state.H3);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(32, 8), state.H4);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(40, 8), state.H5);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(48, 8), state.H6);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(56, 8), state.H7);

        buffer[..state.OutLen].CopyTo(output);
        CryptographicOperations.ZeroMemory(buffer);
        CryptographicOperations.ZeroMemory(state.Buf);
    }

    private static void Blake2bLong(Span<byte> output, int outLen, ReadOnlySpan<byte> input)
    {
        Span<byte> outLenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(outLenBytes, (uint)outLen);

        if (outLen <= 64)
        {
            var s = Blake2bInit(outLen);
            Blake2bUpdate(ref s, outLenBytes);
            Blake2bUpdate(ref s, input);
            Blake2bFinal(ref s, output);
            return;
        }

        Span<byte> outBuf = stackalloc byte[64];
        Span<byte> inBuf = stackalloc byte[64];

        var state = Blake2bInit(64);
        Blake2bUpdate(ref state, outLenBytes);
        Blake2bUpdate(ref state, input);
        Blake2bFinal(ref state, outBuf);

        outBuf[..32].CopyTo(output);
        int written = 32;
        int toProduce = outLen - 32;

        while (toProduce > 64)
        {
            outBuf.CopyTo(inBuf);
            state = Blake2bInit(64);
            Blake2bUpdate(ref state, inBuf);
            Blake2bFinal(ref state, outBuf);
            outBuf[..32].CopyTo(output[written..]);
            written += 32;
            toProduce -= 32;
        }

        outBuf.CopyTo(inBuf);
        state = Blake2bInit(toProduce);
        Blake2bUpdate(ref state, inBuf);
        Blake2bFinal(ref state, outBuf);
        outBuf[..toProduce].CopyTo(output[written..]);

        CryptographicOperations.ZeroMemory(outBuf);
        CryptographicOperations.ZeroMemory(inBuf);
    }
}
