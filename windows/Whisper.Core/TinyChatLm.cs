using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace Whisper.Core;

/// <summary>
/// Pure-integer fixed-point WTLM v1 Transformer + 48-bit Witten-Neal-Cleary
/// forward neural compressor and settled-bit zero-distortion range steganography engine.
/// Zero floating-point operations anywhere in this file — bit-for-bit identical to C99 <c>whisper_tinylm.c</c>.
/// </summary>
public sealed class TinyChatLm
{
    public const int TokPad = 0;
    public const int TokBos = 1;
    public const int TokEos = 2;
    public const int TokCompress = 3;
    public const int TokPLife = 4;
    public const int TokPTech = 5;
    public const int TokPBro = 6;
    public const int TokPBiz = 7;
    public const int ByteOffset = 8;
    public const int DirectStart = 264;

    private const uint WtlmVersion = 1u;
    private const int MaxVocab = 4096;
    private const int MaxDModel = 256;
    private const int MaxHeads = 4;
    private const int ExpectedHeadDim = 64;
    private const int MaxLayers = 8;
    private const int MaxDff = 768;
    private const int MaxSeq = 1024;

    private const int SiluHalf = 8192;
    private const int SiluLen = 16385;
    private const int ExpMaxDelta = 4096;
    private const int ExpLen = 4097;
    private const int HashSize = 8192;

    private const ulong WncTopMask = 0xFFFFFFFFFFFFUL;
    private const ulong WncHalf = 1UL << 47;
    private const ulong WncQuarter = 1UL << 46;
    private const ulong WncThreeQuarter = 3UL << 46;

    private const int CompTotalBits = 20;
    private const uint CompTotalFreq = 1u << CompTotalBits;

    private const int StegoTotalBits = 16;
    private const uint StegoTotalFreq = 1u << StegoTotalBits;
    private const int StegoMaxKeep = 96;

    private const byte TfValid = 0x01;
    private const byte TfSepPunct = 0x02;
    private const byte TfCjk = 0x04;
    private const byte TfPeriod = 0x08;

    private sealed class LayerWeights
    {
        public required short[] RmsAttW;
        public required short[] RmsFfnW;
        public required sbyte[] Wq;
        public required int[] WqScale;
        public required sbyte[] Wk;
        public required int[] WkScale;
        public required sbyte[] Wv;
        public required int[] WvScale;
        public required sbyte[] Wo;
        public required int[] WoScale;
        public required sbyte[] WGate;
        public required int[] WGateScale;
        public required sbyte[] WUp;
        public required int[] WUpScale;
        public required sbyte[] WDown;
        public required int[] WDownScale;
    }

    private readonly int _vocabSize;
    private readonly int _dModel;
    private readonly int _nHeads;
    private readonly int _headDim;
    private readonly int _nLayers;
    private readonly int _dFf;
    private readonly int _maxSeqLen;
    private readonly int _directCharStart;
    private readonly int _spaceTokenId;

    private readonly uint[] _tokenScalars = new uint[MaxVocab];
    private readonly byte[] _tokFlags = new byte[MaxVocab];
    private readonly uint[] _hashKeys = new uint[HashSize];
    private readonly ushort[] _hashVals = new ushort[HashSize];

    private readonly short[] _ropeCosQ14;
    private readonly short[] _ropeSinQ14;
    private readonly short[] _siluLutQ7;
    private readonly ushort[] _expLutQ15;

    private readonly sbyte[] _tokEmbW;
    private readonly int[] _tokEmbScale;
    private readonly short[] _finalRmsW;
    private readonly LayerWeights[] _layers;

    private sealed class InferenceContext
    {
        public int Pos;
        public bool InUse;
        public readonly int KvCapElems;
        public readonly short[] KCache;
        public readonly short[] VCache;
        public readonly short[] X = new short[MaxDModel];
        public readonly short[] Xb = new short[MaxDModel];
        public readonly short[] Q = new short[MaxDModel];
        public readonly short[] K = new short[MaxDModel];
        public readonly short[] V = new short[MaxDModel];
        public readonly short[] AttOut = new short[MaxDModel];
        public readonly short[] Gate = new short[MaxDff];
        public readonly short[] Up = new short[MaxDff];
        public readonly int[] Scores = new int[MaxSeq];
        public readonly uint[] Weights = new uint[MaxSeq];
        public readonly int[] Logits = new int[MaxVocab];
        public readonly uint[] CompCdf = new uint[MaxVocab + 1];
        public readonly ushort[] KeptToks = new ushort[StegoMaxKeep];
        public readonly uint[] StegoCdf = new uint[StegoMaxKeep + 1];
        public readonly ushort[] History = new ushort[4096];

        public InferenceContext(int nLayers, int maxSeq, int dModel)
        {
            KvCapElems = nLayers * maxSeq * dModel;
            KCache = new short[KvCapElems];
            VCache = new short[KvCapElems];
        }
    }

    [ThreadStatic]
    private static InferenceContext? t_tlsCtx;

    private InferenceContext AcquireContext()
    {
        int needed = _nLayers * _maxSeqLen * _dModel;
        InferenceContext? tls = t_tlsCtx;
        if (tls is null || tls.KvCapElems < needed)
        {
            tls = new InferenceContext(_nLayers, _maxSeqLen, _dModel);
            t_tlsCtx = tls;
        }
        if (!tls.InUse)
        {
            tls.InUse = true;
            tls.Pos = 0;
            return tls;
        }
        var temp = new InferenceContext(_nLayers, _maxSeqLen, _dModel) { InUse = true, Pos = 0 };
        return temp;
    }

    private static void ReleaseContext(InferenceContext ctx)
    {
        if (ReferenceEquals(ctx, t_tlsCtx))
        {
            ctx.InUse = false;
        }
    }

    private TinyChatLm(
        int vocabSize, int dModel, int nHeads, int nLayers, int dFf, int maxSeqLen,
        int directStart, int spaceTokenId,
        uint[] scalars,
        short[] ropeCos, short[] ropeSin, short[] siluLut, ushort[] expLut,
        sbyte[] tokEmbW, int[] tokEmbScale, short[] finalRmsW,
        LayerWeights[] layers)
    {
        _vocabSize = vocabSize;
        _dModel = dModel;
        _nHeads = nHeads;
        _headDim = dModel / nHeads;
        _nLayers = nLayers;
        _dFf = dFf;
        _maxSeqLen = maxSeqLen;
        _directCharStart = directStart;
        _spaceTokenId = spaceTokenId;

        Array.Copy(scalars, _tokenScalars, vocabSize);
        for (int i = 0; i < vocabSize; i++)
        {
            uint sc = scalars[i];
            byte fl = 0;
            if (sc != 0)
            {
                fl |= TfValid;
                if (IsLeadingOrAfterSpacePunct(sc)) fl |= TfSepPunct;
                if (sc >= 0x4E00u) fl |= TfCjk;
                if (sc == 0x3002u) fl |= TfPeriod;
                if (i >= directStart)
                {
                    HashInsert(sc, (ushort)i);
                }
            }
            _tokFlags[i] = fl;
        }

        _ropeCosQ14 = ropeCos;
        _ropeSinQ14 = ropeSin;
        _siluLutQ7 = siluLut;
        _expLutQ15 = expLut;
        _tokEmbW = tokEmbW;
        _tokEmbScale = tokEmbScale;
        _finalRmsW = finalRmsW;
        _layers = layers;
    }

    public static TinyChatLm? LoadFromBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length < 64) return null;
        if (data[0] != (byte)'W' || data[1] != (byte)'T' || data[2] != (byte)'L' || data[3] != (byte)'M')
            return null;

        uint ver = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        int V = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));
        int D = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4));
        int H = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));
        int L = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4));
        int FF = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24, 4));
        int S = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28, 4));
        int dstart = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(32, 4));
        int spId = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(36, 4));

        if (ver != WtlmVersion) return null;
        if (V <= 0 || V > MaxVocab) return null;
        if (D <= 0 || D > MaxDModel || H <= 0 || H > MaxHeads || (D % H) != 0 || (D / H) != ExpectedHeadDim) return null;
        if (L <= 0 || L > MaxLayers || FF <= 0 || FF > MaxDff || S < 64 || S > MaxSeq) return null;
        if (dstart != DirectStart || dstart >= V) return null;

        int halfHd = (D / H) / 2;
        int siluBytes = (SiluLen * 2 + 3) & ~3;
        int expBytes = (ExpLen * 2 + 3) & ~3;

        long expected = 64L
            + V * 4L
            + (long)S * halfHd * 2L
            + (long)S * halfHd * 2L
            + siluBytes
            + expBytes
            + (long)V * D
            + V * 4L
            + D * 2L;

        long perLayer = D * 4L
            + 4L * ((long)D * D + D * 4L)
            + 2L * ((long)FF * D + FF * 4L)
            + ((long)D * FF + D * 4L);

        expected += L * perLayer;
        if (data.Length < expected) return null;

        int offset = 64;

        static short[] ReadI16(ReadOnlySpan<byte> src, ref int off, int count, int totalByteAdvance)
        {
            short[] arr = new short[count];
            for (int i = 0; i < count; i++)
                arr[i] = BinaryPrimitives.ReadInt16LittleEndian(src.Slice(off + i * 2, 2));
            off += totalByteAdvance;
            return arr;
        }

        static ushort[] ReadU16(ReadOnlySpan<byte> src, ref int off, int count, int totalByteAdvance)
        {
            ushort[] arr = new ushort[count];
            for (int i = 0; i < count; i++)
                arr[i] = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(off + i * 2, 2));
            off += totalByteAdvance;
            return arr;
        }

        static int[] ReadI32(ReadOnlySpan<byte> src, ref int off, int count)
        {
            int[] arr = new int[count];
            for (int i = 0; i < count; i++)
                arr[i] = BinaryPrimitives.ReadInt32LittleEndian(src.Slice(off + i * 4, 4));
            off += count * 4;
            return arr;
        }

        static sbyte[] ReadI8(ReadOnlySpan<byte> src, ref int off, int count)
        {
            sbyte[] arr = new sbyte[count];
            ReadOnlySpan<byte> slice = src.Slice(off, count);
            for (int i = 0; i < count; i++)
                arr[i] = unchecked((sbyte)slice[i]);
            off += count;
            return arr;
        }

        uint[] scalars = new uint[V];
        for (int i = 0; i < V; i++)
            scalars[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + i * 4, 4));
        offset += V * 4;

        short[] ropeCos = ReadI16(data, ref offset, S * halfHd, S * halfHd * 2);
        short[] ropeSin = ReadI16(data, ref offset, S * halfHd, S * halfHd * 2);
        short[] siluLut = ReadI16(data, ref offset, SiluLen, siluBytes);
        ushort[] expLut = ReadU16(data, ref offset, ExpLen, expBytes);

        sbyte[] tokEmbW = ReadI8(data, ref offset, V * D);
        int[] tokEmbScale = ReadI32(data, ref offset, V);
        short[] finalRmsW = ReadI16(data, ref offset, D, D * 2);

        var layers = new LayerWeights[L];
        for (int l = 0; l < L; l++)
        {
            short[] rmsAtt = ReadI16(data, ref offset, D, D * 2);
            short[] rmsFfn = ReadI16(data, ref offset, D, D * 2);
            sbyte[] wq = ReadI8(data, ref offset, D * D);
            int[] wqS = ReadI32(data, ref offset, D);
            sbyte[] wk = ReadI8(data, ref offset, D * D);
            int[] wkS = ReadI32(data, ref offset, D);
            sbyte[] wv = ReadI8(data, ref offset, D * D);
            int[] wvS = ReadI32(data, ref offset, D);
            sbyte[] wo = ReadI8(data, ref offset, D * D);
            int[] woS = ReadI32(data, ref offset, D);
            sbyte[] wGate = ReadI8(data, ref offset, FF * D);
            int[] wGateS = ReadI32(data, ref offset, FF);
            sbyte[] wUp = ReadI8(data, ref offset, FF * D);
            int[] wUpS = ReadI32(data, ref offset, FF);
            sbyte[] wDown = ReadI8(data, ref offset, D * FF);
            int[] wDownS = ReadI32(data, ref offset, D);

            layers[l] = new LayerWeights
            {
                RmsAttW = rmsAtt,
                RmsFfnW = rmsFfn,
                Wq = wq, WqScale = wqS,
                Wk = wk, WkScale = wkS,
                Wv = wv, WvScale = wvS,
                Wo = wo, WoScale = woS,
                WGate = wGate, WGateScale = wGateS,
                WUp = wUp, WUpScale = wUpS,
                WDown = wDown, WDownScale = wDownS
            };
        }

        return new TinyChatLm(
            V, D, H, L, FF, S, dstart, spId,
            scalars, ropeCos, ropeSin, siluLut, expLut,
            tokEmbW, tokEmbScale, finalRmsW, layers);
    }

    public static ushort LengthMask16(ushort salt16)
    {
        unchecked
        {
            ulong z = ((ulong)salt16 ^ 0x57544C4D53495631UL) + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z = z ^ (z >> 31);
            return (ushort)(z & 0xFFFFu);
        }
    }

    private static short ClampI16(int v, int lo, int hi) =>
        (short)(v < lo ? lo : (v > hi ? hi : v));

    private static int ClampI32(int v, int lo, int hi) =>
        v < lo ? lo : (v > hi ? hi : v);

    private static ulong Isqrt64(ulong n)
    {
        if (n == 0) return 0;
        ulong res = 0;
        ulong bit = 1UL << 62;
        while (bit > n) bit >>= 2;
        while (bit != 0)
        {
            if (n >= res + bit)
            {
                n -= res + bit;
                res = (res >> 1) + bit;
            }
            else
            {
                res >>= 1;
            }
            bit >>= 2;
        }
        return res;
    }

    private struct TailPrng
    {
        private ulong _s0;
        private ulong _s1;
        private ulong _curWord;
        private int _bitsLeft;

        private static ulong SplitMix64Step(ref ulong state)
        {
            unchecked
            {
                ulong z = (state += 0x9E3779B97F4A7C15UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public void Init(ReadOnlySpan<byte> seed16, ushort salt16)
        {
            unchecked
            {
                ulong a = 0, b = 0;
                if (seed16.Length >= 16)
                {
                    for (int i = 0; i < 8; i++) a = (a << 8) | seed16[i];
                    for (int i = 8; i < 16; i++) b = (b << 8) | seed16[i];
                }
                else
                {
                    a = (ulong)salt16 * 0x517CC1B727220A95UL;
                    b = ~a;
                }
                _s0 = a ^ ((ulong)salt16 << 32) ^ 0x5768697370657232UL;
                _s1 = b ^ 0x446973636F705631UL;
                _ = SplitMix64Step(ref _s0);
                _curWord = 0;
                _bitsLeft = 0;
            }
        }

        public byte NextBit()
        {
            unchecked
            {
                if (_bitsLeft <= 0)
                {
                    _curWord = SplitMix64Step(ref _s0) ^ SplitMix64Step(ref _s1);
                    _bitsLeft = 64;
                }
                _bitsLeft--;
                return (byte)((_curWord >> _bitsLeft) & 1UL);
            }
        }
    }

    private void HashInsert(uint scalar, ushort tok)
    {
        if (scalar == 0) return;
        uint slot = unchecked(scalar * 2654435761u) & (HashSize - 1u);
        for (uint probe = 0; probe < HashSize; probe++)
        {
            uint idx = (slot + probe) & (HashSize - 1u);
            if (_hashKeys[idx] == 0 || _hashKeys[idx] == scalar)
            {
                _hashKeys[idx] = scalar;
                _hashVals[idx] = tok;
                return;
            }
        }
    }

    private int HashLookup(uint scalar)
    {
        if (scalar == 0) return -1;
        uint slot = unchecked(scalar * 2654435761u) & (HashSize - 1u);
        for (uint probe = 0; probe < HashSize; probe++)
        {
            uint idx = (slot + probe) & (HashSize - 1u);
            uint k = _hashKeys[idx];
            if (k == 0) return -1;
            if (k == scalar) return _hashVals[idx];
        }
        return -1;
    }

    private static int Utf8DecodeOne(ReadOnlySpan<byte> s, out uint scalar)
    {
        scalar = 0;
        if (s.IsEmpty) return 0;
        byte b0 = s[0];
        if (b0 < 0x80)
        {
            scalar = b0;
            return 1;
        }
        if ((b0 & 0xE0) == 0xC0)
        {
            if (s.Length < 2) return -1;
            byte b1 = s[1];
            if ((b1 & 0xC0) != 0x80) return -1;
            uint u = ((uint)(b0 & 0x1F) << 6) | (uint)(b1 & 0x3F);
            if (u < 0x80) return -1;
            scalar = u;
            return 2;
        }
        if ((b0 & 0xF0) == 0xE0)
        {
            if (s.Length < 3) return -1;
            byte b1 = s[1], b2 = s[2];
            if ((b1 & 0xC0) != 0x80 || (b2 & 0xC0) != 0x80) return -1;
            uint u = ((uint)(b0 & 0x0F) << 12) | ((uint)(b1 & 0x3F) << 6) | (uint)(b2 & 0x3F);
            if (u < 0x800 || (u >= 0xD800 && u <= 0xDFFF)) return -1;
            scalar = u;
            return 3;
        }
        if ((b0 & 0xF8) == 0xF0)
        {
            if (s.Length < 4) return -1;
            byte b1 = s[1], b2 = s[2], b3 = s[3];
            if ((b1 & 0xC0) != 0x80 || (b2 & 0xC0) != 0x80 || (b3 & 0xC0) != 0x80) return -1;
            uint u = ((uint)(b0 & 0x07) << 18) | ((uint)(b1 & 0x3F) << 12) | ((uint)(b2 & 0x3F) << 6) | (uint)(b3 & 0x3F);
            if (u < 0x10000 || u > 0x10FFFF) return -1;
            scalar = u;
            return 4;
        }
        return -1;
    }

    private static int Utf8EncodeOne(uint u, Span<byte> dst)
    {
        if (u < 0x80)
        {
            if (dst.Length < 1) return -1;
            dst[0] = (byte)u;
            return 1;
        }
        if (u < 0x800)
        {
            if (dst.Length < 2) return -1;
            dst[0] = (byte)(0xC0 | (u >> 6));
            dst[1] = (byte)(0x80 | (u & 0x3F));
            return 2;
        }
        if (u < 0x10000)
        {
            if (dst.Length < 3) return -1;
            dst[0] = (byte)(0xE0 | (u >> 12));
            dst[1] = (byte)(0x80 | ((u >> 6) & 0x3F));
            dst[2] = (byte)(0x80 | (u & 0x3F));
            return 3;
        }
        if (u <= 0x10FFFF)
        {
            if (dst.Length < 4) return -1;
            dst[0] = (byte)(0xF0 | (u >> 18));
            dst[1] = (byte)(0x80 | ((u >> 12) & 0x3F));
            dst[2] = (byte)(0x80 | ((u >> 6) & 0x3F));
            dst[3] = (byte)(0x80 | (u & 0x3F));
            return 4;
        }
        return -1;
    }

    private static bool IsLeadingOrAfterSpacePunct(uint u) =>
        u is 0x0020u or 0x002Cu or 0x002Eu or 0x0021u or 0x003Fu or 0x003Bu or 0x003Au
          or 0xFF0Cu or 0x3002u or 0xFF01u or 0xFF1Fu or 0x3001u or 0xFF1Bu or 0xFF1Au;

    private static void RmsNormQ7(short[] dst, short[] x, short[] gammaQ7, int dim)
    {
        ulong sumSq = 0;
        for (int i = 0; i < dim; i++)
        {
            long v = x[i];
            sumSq += (ulong)(v * v);
        }
        ulong meanSq = (sumSq / (ulong)dim) + 1UL;
        ulong rmsQ14 = Isqrt64(meanSq << 14);
        if (rmsQ14 == 0) rmsQ14 = 1;

        for (int i = 0; i < dim; i++)
        {
            long num = ((long)x[i]) << 14;
            long normedQ7 = num / (long)rmsQ14;
            long scaled = (normedQ7 * gammaQ7[i]) >> 7;
            dst[i] = ClampI16((int)scaled, -8192, 8192);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DotSbyteShort(sbyte[] w, int rowBase, short[] xQ7, int len)
    {
        int i = 0;
        int acc = 0;
        ref sbyte wRowRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(w), rowBase);
        ref short xRef = ref MemoryMarshal.GetArrayDataReference(xQ7);

        if (Avx2.IsSupported)
        {
            if (len >= 32)
            {
                Vector256<int> acc0 = Vector256<int>.Zero;
                Vector256<int> acc1 = Vector256<int>.Zero;
                for (; i <= len - 32; i += 32)
                {
                    Vector128<sbyte> w8a = Vector128.LoadUnsafe(ref wRowRef, (nuint)i);
                    Vector256<short> w16a = Avx2.ConvertToVector256Int16(w8a);
                    Vector256<short> x16a = Vector256.LoadUnsafe(ref xRef, (nuint)i);
                    acc0 = Avx2.Add(acc0, Avx2.MultiplyAddAdjacent(w16a, x16a));

                    Vector128<sbyte> w8b = Vector128.LoadUnsafe(ref wRowRef, (nuint)(i + 16));
                    Vector256<short> w16b = Avx2.ConvertToVector256Int16(w8b);
                    Vector256<short> x16b = Vector256.LoadUnsafe(ref xRef, (nuint)(i + 16));
                    acc1 = Avx2.Add(acc1, Avx2.MultiplyAddAdjacent(w16b, x16b));
                }
                acc = Vector256.Sum(Avx2.Add(acc0, acc1));
            }
            if (i <= len - 16)
            {
                Vector128<sbyte> w8 = Vector128.LoadUnsafe(ref wRowRef, (nuint)i);
                Vector256<short> w16 = Avx2.ConvertToVector256Int16(w8);
                Vector256<short> x16 = Vector256.LoadUnsafe(ref xRef, (nuint)i);
                acc += Vector256.Sum(Avx2.MultiplyAddAdjacent(w16, x16));
                i += 16;
            }
        }
        else if (Vector128.IsHardwareAccelerated && len >= 16)
        {
            Vector128<int> vAcc = Vector128<int>.Zero;
            for (; i <= len - 16; i += 16)
            {
                Vector128<sbyte> w8 = Vector128.LoadUnsafe(ref wRowRef, (nuint)i);
                (Vector128<short> wLo, Vector128<short> wHi) = Vector128.Widen(w8);
                Vector128<short> xLo = Vector128.LoadUnsafe(ref xRef, (nuint)i);
                Vector128<short> xHi = Vector128.LoadUnsafe(ref xRef, (nuint)(i + 8));

                (Vector128<int> wLo0, Vector128<int> wLo1) = Vector128.Widen(wLo);
                (Vector128<int> xLo0, Vector128<int> xLo1) = Vector128.Widen(xLo);
                vAcc += wLo0 * xLo0 + wLo1 * xLo1;

                (Vector128<int> wHi0, Vector128<int> wHi1) = Vector128.Widen(wHi);
                (Vector128<int> xHi0, Vector128<int> xHi1) = Vector128.Widen(xHi);
                vAcc += wHi0 * xHi0 + wHi1 * xHi1;
            }
            acc += Vector128.Sum(vAcc);
        }

        for (; i < len; i++)
        {
            acc += Unsafe.Add(ref wRowRef, i) * Unsafe.Add(ref xRef, i);
        }
        return acc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Dot4RowsSbyteShortAvx2(
        sbyte[] w, int row0Base, int inDim, short[] xQ7,
        out int s0, out int s1, out int s2, out int s3)
    {
        ref sbyte wBase = ref MemoryMarshal.GetArrayDataReference(w);
        ref sbyte r0 = ref Unsafe.Add(ref wBase, row0Base);
        ref sbyte r1 = ref Unsafe.Add(ref wBase, row0Base + inDim);
        ref sbyte r2 = ref Unsafe.Add(ref wBase, row0Base + inDim * 2);
        ref sbyte r3 = ref Unsafe.Add(ref wBase, row0Base + inDim * 3);
        ref short xRef = ref MemoryMarshal.GetArrayDataReference(xQ7);

        Vector256<int> a0 = Vector256<int>.Zero;
        Vector256<int> a1 = Vector256<int>.Zero;
        Vector256<int> a2 = Vector256<int>.Zero;
        Vector256<int> a3 = Vector256<int>.Zero;

        int i = 0;
        for (; i <= inDim - 16; i += 16)
        {
            Vector256<short> x16 = Vector256.LoadUnsafe(ref xRef, (nuint)i);
            Vector256<short> w0 = Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref r0, (nuint)i));
            Vector256<short> w1 = Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref r1, (nuint)i));
            Vector256<short> w2 = Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref r2, (nuint)i));
            Vector256<short> w3 = Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref r3, (nuint)i));

            a0 = Avx2.Add(a0, Avx2.MultiplyAddAdjacent(w0, x16));
            a1 = Avx2.Add(a1, Avx2.MultiplyAddAdjacent(w1, x16));
            a2 = Avx2.Add(a2, Avx2.MultiplyAddAdjacent(w2, x16));
            a3 = Avx2.Add(a3, Avx2.MultiplyAddAdjacent(w3, x16));
        }

        s0 = Vector256.Sum(a0);
        s1 = Vector256.Sum(a1);
        s2 = Vector256.Sum(a2);
        s3 = Vector256.Sum(a3);

        for (; i < inDim; i++)
        {
            int xv = Unsafe.Add(ref xRef, i);
            s0 += Unsafe.Add(ref r0, i) * xv;
            s1 += Unsafe.Add(ref r1, i) * xv;
            s2 += Unsafe.Add(ref r2, i) * xv;
            s3 += Unsafe.Add(ref r3, i) * xv;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Dot64ShortShort(short[] q, int qOff, short[] k, int kOff)
    {
        if (Avx2.IsSupported)
        {
            ref short qRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(q), qOff);
            ref short kRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(k), kOff);
            Vector256<int> acc = Vector256<int>.Zero;
            for (nuint d = 0; d < 64; d += 16)
            {
                Vector256<short> vq = Vector256.LoadUnsafe(ref qRef, d);
                Vector256<short> vk = Vector256.LoadUnsafe(ref kRef, d);
                acc = Avx2.Add(acc, Avx2.MultiplyAddAdjacent(vq, vk));
            }
            return Vector256.Sum(acc);
        }
        int dot = 0;
        for (int d = 0; d < 64; d++)
        {
            dot += q[qOff + d] * k[kOff + d];
        }
        return dot;
    }

    private static void MatVecQ7(short[] dst, sbyte[] w, int[] scaleQ23, short[] xQ7, int outDim, int inDim)
    {
        int o = 0;
        if (Avx2.IsSupported && inDim >= 16)
        {
            for (; o <= outDim - 4; o += 4)
            {
                Dot4RowsSbyteShortAvx2(w, o * inDim, inDim, xQ7, out int s0, out int s1, out int s2, out int s3);
                dst[o + 0] = ClampI16((int)(((long)s0 * scaleQ23[o + 0]) >> 23), -8192, 8192);
                dst[o + 1] = ClampI16((int)(((long)s1 * scaleQ23[o + 1]) >> 23), -8192, 8192);
                dst[o + 2] = ClampI16((int)(((long)s2 * scaleQ23[o + 2]) >> 23), -8192, 8192);
                dst[o + 3] = ClampI16((int)(((long)s3 * scaleQ23[o + 3]) >> 23), -8192, 8192);
            }
        }
        for (; o < outDim; o++)
        {
            int acc = DotSbyteShort(w, o * inDim, xQ7, inDim);
            long prod = (long)acc * scaleQ23[o];
            int yQ7 = (int)(prod >> 23);
            dst[o] = ClampI16(yQ7, -8192, 8192);
        }
    }

    private void ForwardOne(InferenceContext ctx, ushort token, int[]? logitsOut, bool spokenOnlyLogits)
    {
        if (ctx.Pos >= _maxSeqLen)
        {
            ctx.Pos = 0;
        }
        int pos = ctx.Pos;
        int D = _dModel;
        int H = _nHeads;
        int HD = _headDim;
        int halfHd = HD / 2;
        int FF = _dFf;

        int embBase = token * D;
        long embSc = _tokEmbScale[token];
        for (int d = 0; d < D; d++)
        {
            int v = (int)(((long)_tokEmbW[embBase + d] * embSc) >> 16);
            ctx.X[d] = ClampI16(v, -16384, 16384);
        }

        int ropeBase = pos * halfHd;
        Span<long> vAcc = stackalloc long[ExpectedHeadDim];

        for (int l = 0; l < _nLayers; l++)
        {
            LayerWeights ly = _layers[l];
            RmsNormQ7(ctx.Xb, ctx.X, ly.RmsAttW, D);
            MatVecQ7(ctx.Q, ly.Wq, ly.WqScale, ctx.Xb, D, D);
            MatVecQ7(ctx.K, ly.Wk, ly.WkScale, ctx.Xb, D, D);
            MatVecQ7(ctx.V, ly.Wv, ly.WvScale, ctx.Xb, D, D);

            for (int h = 0; h < H; h++)
            {
                int off = h * HD;
                for (int p = 0; p < halfHd; p++)
                {
                    int c = _ropeCosQ14[ropeBase + p];
                    int s = _ropeSinQ14[ropeBase + p];
                    int q0 = ctx.Q[off + 2 * p];
                    int q1 = ctx.Q[off + 2 * p + 1];
                    ctx.Q[off + 2 * p] = ClampI16((q0 * c - q1 * s) >> 14, -8192, 8192);
                    ctx.Q[off + 2 * p + 1] = ClampI16((q0 * s + q1 * c) >> 14, -8192, 8192);

                    int k0 = ctx.K[off + 2 * p];
                    int k1 = ctx.K[off + 2 * p + 1];
                    ctx.K[off + 2 * p] = ClampI16((k0 * c - k1 * s) >> 14, -8192, 8192);
                    ctx.K[off + 2 * p + 1] = ClampI16((k0 * s + k1 * c) >> 14, -8192, 8192);
                }
            }

            int layerCacheOffset = l * _maxSeqLen * D;
            Array.Copy(ctx.K, 0, ctx.KCache, layerCacheOffset + pos * D, D);
            Array.Copy(ctx.V, 0, ctx.VCache, layerCacheOffset + pos * D, D);

            for (int h = 0; h < H; h++)
            {
                int off = h * HD;
                int maxScore = -2147483647;

                for (int t = 0; t <= pos; t++)
                {
                    int ktBase = layerCacheOffset + t * D + off;
                    int dot;
                    if (HD == 64)
                    {
                        dot = Dot64ShortShort(ctx.Q, off, ctx.KCache, ktBase);
                    }
                    else
                    {
                        dot = 0;
                        for (int d = 0; d < HD; d++)
                        {
                            dot += ctx.Q[off + d] * ctx.KCache[ktBase + d];
                        }
                    }
                    int sc = dot >> 10;
                    ctx.Scores[t] = sc;
                    if (sc > maxScore) maxScore = sc;
                }

                ulong sumW = 0;
                for (int t = 0; t <= pos; t++)
                {
                    int idx = ClampI32(ctx.Scores[t] - maxScore + ExpMaxDelta, 0, ExpMaxDelta);
                    uint w = _expLutQ15[idx];
                    ctx.Weights[t] = w;
                    sumW += w;
                }
                if (sumW == 0) sumW = 1;

                vAcc.Clear();
                for (int t = 0; t <= pos; t++)
                {
                    long wt = ctx.Weights[t];
                    int vtBase = layerCacheOffset + t * D + off;
                    for (int d = 0; d < HD; d++)
                    {
                        vAcc[d] += wt * ctx.VCache[vtBase + d];
                    }
                }
                for (int d = 0; d < HD; d++)
                {
                    ctx.AttOut[off + d] = ClampI16((int)(vAcc[d] / (long)sumW), -8192, 8192);
                }
            }

            MatVecQ7(ctx.Xb, ly.Wo, ly.WoScale, ctx.AttOut, D, D);
            for (int d = 0; d < D; d++)
                ctx.X[d] = ClampI16(ctx.X[d] + ctx.Xb[d], -16384, 16384);

            RmsNormQ7(ctx.Xb, ctx.X, ly.RmsFfnW, D);
            MatVecQ7(ctx.Gate, ly.WGate, ly.WGateScale, ctx.Xb, FF, D);
            MatVecQ7(ctx.Up, ly.WUp, ly.WUpScale, ctx.Xb, FF, D);

            for (int j = 0; j < FF; j++)
            {
                int gIdx = ClampI32(ctx.Gate[j], -SiluHalf, SiluHalf) + SiluHalf;
                int sg = _siluLutQ7[gIdx];
                ctx.Gate[j] = ClampI16((sg * ctx.Up[j]) >> 7, -8192, 8192);
            }

            MatVecQ7(ctx.Xb, ly.WDown, ly.WDownScale, ctx.Gate, D, FF);
            for (int d = 0; d < D; d++)
                ctx.X[d] = ClampI16(ctx.X[d] + ctx.Xb[d], -16384, 16384);
        }

        ctx.Pos = pos + 1;

        if (logitsOut != null)
        {
            RmsNormQ7(ctx.Xb, ctx.X, _finalRmsW, D);
            int V = _vocabSize;
            int startT = 0;
            if (spokenOnlyLogits)
            {
                for (int k = 0; k < _directCharStart; k++)
                {
                    logitsOut[k] = -1000000;
                }
                int eosAcc = DotSbyteShort(_tokEmbW, TokEos * D, ctx.Xb, D);
                logitsOut[TokEos] = (int)(((long)eosAcc * _tokEmbScale[TokEos]) >> 23);
                startT = _directCharStart;
            }

            int t = startT;
            if (Avx2.IsSupported && D >= 16)
            {
                for (; t <= V - 4; t += 4)
                {
                    Dot4RowsSbyteShortAvx2(_tokEmbW, t * D, D, ctx.Xb, out int s0, out int s1, out int s2, out int s3);
                    logitsOut[t + 0] = (int)(((long)s0 * _tokEmbScale[t + 0]) >> 23);
                    logitsOut[t + 1] = (int)(((long)s1 * _tokEmbScale[t + 1]) >> 23);
                    logitsOut[t + 2] = (int)(((long)s2 * _tokEmbScale[t + 2]) >> 23);
                    logitsOut[t + 3] = (int)(((long)s3 * _tokEmbScale[t + 3]) >> 23);
                }
            }
            for (; t < V; t++)
            {
                int acc = DotSbyteShort(_tokEmbW, t * D, ctx.Xb, D);
                logitsOut[t] = (int)(((long)acc * _tokEmbScale[t]) >> 23);
            }
        }
    }

    // -------------------------------------------------------------------------
    // 1. Forward Neural Arithmetic Compressor & Decompressor (<COMPRESS> mode)
    // -------------------------------------------------------------------------

    private void BuildCompressCdf(int[] logits, uint[] cdfOut)
    {
        int V = _vocabSize;
        int maxL = -1000000;
        for (int t = 0; t < V; t++)
        {
            if (t == TokEos || t >= ByteOffset)
            {
                if (logits[t] > maxL) maxL = logits[t];
            }
        }

        Span<uint> rawW = stackalloc uint[MaxVocab];
        ulong sumW = 0;
        uint activeCount = 0;
        int bestT = TokEos;
        uint bestW = 0;

        for (int t = 0; t < V; t++)
        {
            if (t == TokEos || t >= ByteOffset)
            {
                int idx = ClampI32(logits[t] - maxL + ExpMaxDelta, 0, ExpMaxDelta);
                uint w = _expLutQ15[idx];
                if (w == 0) w = 1;
                rawW[t] = w;
                sumW += w;
                activeCount++;
                if (w > bestW)
                {
                    bestW = w;
                    bestT = t;
                }
            }
            else
            {
                rawW[t] = 0;
            }
        }

        uint rem = CompTotalFreq - activeCount;
        Span<uint> freq = stackalloc uint[MaxVocab];
        uint sumF = 0;
        for (int t = 0; t < V; t++)
        {
            if (rawW[t] == 0)
            {
                freq[t] = 0;
            }
            else
            {
                uint f = 1u + (uint)(((ulong)rawW[t] * rem) / sumW);
                freq[t] = f;
                sumF += f;
            }
        }
        freq[bestT] += (CompTotalFreq - sumF);

        cdfOut[0] = 0;
        for (int t = 0; t < V; t++)
        {
            cdfOut[t + 1] = cdfOut[t] + freq[t];
        }
    }

    public byte[]? Compress(ReadOnlySpan<byte> utf8In)
    {
        ushort[] toks = new ushort[utf8In.Length + 2];
        int nToks = 0;
        int pos = 0;
        while (pos < utf8In.Length)
        {
            int nb = Utf8DecodeOne(utf8In[pos..], out uint sc);
            if (nb > 0)
            {
                int directId = HashLookup(sc);
                if (directId >= _directCharStart)
                {
                    toks[nToks++] = (ushort)directId;
                    pos += nb;
                    continue;
                }
            }
            else
            {
                nb = 1;
            }
            for (int k = 0; k < nb; k++)
            {
                toks[nToks++] = (ushort)(ByteOffset + utf8In[pos + k]);
            }
            pos += nb;
        }
        toks[nToks++] = TokEos;

        InferenceContext ctx = AcquireContext();
        try
        {
            int[] logits = ctx.Logits;
            uint[] cdf = ctx.CompCdf;

            ForwardOne(ctx, TokBos, null, false);
            ForwardOne(ctx, TokCompress, logits, false);

            int cap = Math.Max(utf8In.Length * 2 + 64, 256);
            byte[] outBuf = new byte[cap];
            int bitPos = 0;
            bool overflow = false;

            void PutBit(byte bit)
            {
                int bIdx = bitPos >> 3;
                if (bIdx >= outBuf.Length) { overflow = true; return; }
                if ((bitPos & 7) == 0) outBuf[bIdx] = 0;
                if (bit != 0) outBuf[bIdx] |= (byte)(1 << (7 - (bitPos & 7)));
                bitPos++;
            }

            ulong low = 0;
            ulong high = WncTopMask;
            ulong pending = 0;

            for (int i = 0; i < nToks; i++)
            {
                BuildCompressCdf(logits, cdf);
                ushort t = toks[i];
                ulong cLo = cdf[t];
                ulong cHi = cdf[t + 1];

                ulong range = high - low + 1UL;
                ulong step = range >> CompTotalBits;
                high = (cHi == CompTotalFreq) ? high : (low + step * cHi - 1UL);
                low = low + step * cLo;

                for (;;)
                {
                    if ((low & WncHalf) == (high & WncHalf))
                    {
                        byte b = (byte)((low >> 47) & 1UL);
                        PutBit(b);
                        while (pending > 0)
                        {
                            PutBit((byte)(b ^ 1));
                            pending--;
                        }
                    }
                    else if (low >= WncQuarter && high < WncThreeQuarter)
                    {
                        pending++;
                        low -= WncQuarter;
                        high -= WncQuarter;
                    }
                    else
                    {
                        break;
                    }
                    low = (low << 1) & WncTopMask;
                    high = ((high << 1) | 1UL) & WncTopMask;
                }

                if (i + 1 < nToks)
                {
                    ForwardOne(ctx, t, logits, false);
                    if (ctx.Pos >= 400)
                    {
                        ctx.Pos = 0;
                        ForwardOne(ctx, TokBos, null, false);
                        ForwardOne(ctx, TokCompress, logits, false);
                    }
                }
            }

            pending++;
            if (low < WncQuarter)
            {
                PutBit(0);
                while (pending > 0) { PutBit(1); pending--; }
            }
            else
            {
                PutBit(1);
                while (pending > 0) { PutBit(0); pending--; }
            }

            if (overflow) return null;
            int totalBytes = Math.Max(1, (bitPos + 7) >> 3);
            return outBuf.AsSpan(0, totalBytes).ToArray();
        }
        finally
        {
            ReleaseContext(ctx);
        }
    }

    private static int Utf8CompletePrefixLen(ReadOnlySpan<byte> buf)
    {
        int len = buf.Length;
        if (len == 0) return 0;
        int check = len < 4 ? len : 4;
        for (int back = 1; back <= check; back++)
        {
            byte b = buf[len - back];
            if ((b & 0xC0) == 0x80) continue;
            int need = 1;
            if (b < 0x80) need = 1;
            else if ((b & 0xE0) == 0xC0) need = 2;
            else if ((b & 0xF0) == 0xE0) need = 3;
            else if ((b & 0xF8) == 0xF0) need = 4;
            return back >= need ? len : (len - back);
        }
        return len;
    }

    public byte[]? Decompress(ReadOnlySpan<byte> compIn, int maxOutputBytes = 16384, Action<string>? onDelta = null)
    {
        if (compIn.IsEmpty) return null;

        InferenceContext ctx = AcquireContext();
        try
        {
            int[] logits = ctx.Logits;
            uint[] cdf = ctx.CompCdf;

            ForwardOne(ctx, TokBos, null, false);
            ForwardOne(ctx, TokCompress, logits, false);

            int bitPos = 0;
            int totalBits = compIn.Length * 8;
            ulong value = 0;
            for (int i = 0; i < 48; i++)
            {
                byte b = 0;
                if (bitPos < totalBits)
                {
                    b = (byte)((compIn[bitPos >> 3] >> (7 - (bitPos & 7))) & 1);
                    bitPos++;
                }
                value = (value << 1) | b;
            }

            ulong low = 0;
            ulong high = WncTopMask;
            byte[] utf8Out = new byte[maxOutputBytes];
            int outLen = 0;
            int flushedLen = 0;
            int V = _vocabSize;

            for (int stepIdx = 0; stepIdx < maxOutputBytes + 16; stepIdx++)
            {
                BuildCompressCdf(logits, cdf);

                ulong range = high - low + 1UL;
                ulong step = range >> CompTotalBits;
                ulong scaled = (value - low) / step;
                if (scaled >= CompTotalFreq) scaled = CompTotalFreq - 1UL;

                uint loT = 0, hiT = (uint)(V - 1);
                while (loT < hiT)
                {
                    uint mid = (loT + hiT + 1u) >> 1;
                    if (cdf[mid] <= scaled) loT = mid;
                    else hiT = mid - 1u;
                }
                ushort t = (ushort)loT;
                if (t == TokEos)
                {
                    if (onDelta is not null && outLen > flushedLen)
                    {
                        onDelta(Encoding.UTF8.GetString(utf8Out, flushedLen, outLen - flushedLen));
                    }
                    return utf8Out.AsSpan(0, outLen).ToArray();
                }

                if (t >= _directCharStart)
                {
                    int nb = Utf8EncodeOne(_tokenScalars[t], utf8Out.AsSpan(outLen));
                    if (nb < 0) return null;
                    outLen += nb;
                }
                else if (t >= ByteOffset && t < _directCharStart)
                {
                    if (outLen >= utf8Out.Length) return null;
                    utf8Out[outLen++] = (byte)(t - ByteOffset);
                }
                else
                {
                    return null;
                }

                if (onDelta is not null && (outLen - flushedLen) >= 18)
                {
                    int ready = Utf8CompletePrefixLen(utf8Out.AsSpan(flushedLen, outLen - flushedLen));
                    if (ready > 0)
                    {
                        onDelta(Encoding.UTF8.GetString(utf8Out, flushedLen, ready));
                        flushedLen += ready;
                    }
                }

                ulong cLo = cdf[t];
                ulong cHi = cdf[t + 1];
                high = (cHi == CompTotalFreq) ? high : (low + step * cHi - 1UL);
                low = low + step * cLo;

                for (;;)
                {
                    if ((low & WncHalf) == (high & WncHalf))
                    {
                        // top bit matched
                    }
                    else if (low >= WncQuarter && high < WncThreeQuarter)
                    {
                        low -= WncQuarter;
                        high -= WncQuarter;
                        value -= WncQuarter;
                    }
                    else
                    {
                        break;
                    }
                    low = (low << 1) & WncTopMask;
                    high = ((high << 1) | 1UL) & WncTopMask;
                    byte b = 0;
                    if (bitPos < totalBits)
                    {
                        b = (byte)((compIn[bitPos >> 3] >> (7 - (bitPos & 7))) & 1);
                        bitPos++;
                    }
                    value = ((value << 1) | b) & WncTopMask;
                }

                ForwardOne(ctx, t, logits, false);
                if (ctx.Pos >= 400)
                {
                    ctx.Pos = 0;
                    ForwardOne(ctx, TokBos, null, false);
                    ForwardOne(ctx, TokCompress, logits, false);
                }
            }

            return null;
        }
        finally
        {
            ReleaseContext(ctx);
        }
    }

    // -------------------------------------------------------------------------
    // 2. Settled-Bit Persona-Conditioned Spoken Steganography Codec
    // -------------------------------------------------------------------------

    private struct StegoCand
    {
        public int Logit;
        public ushort Tok;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CandBetter(StegoCand a, StegoCand b) =>
        a.Logit != b.Logit ? a.Logit > b.Logit : a.Tok < b.Tok;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Top20Insert(Span<StegoCand> items, ref uint count, StegoCand c)
    {
        if (count == 20u && !CandBetter(c, items[19]))
            return;
        uint pos = count < 20u ? count : 19u;
        while (pos > 0u && CandBetter(c, items[(int)(pos - 1u)]))
        {
            items[(int)pos] = items[(int)(pos - 1u)];
            pos--;
        }
        items[(int)pos] = c;
        if (count < 20u) count++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Top20Cutoff(ReadOnlySpan<StegoCand> items, uint count)
    {
        if (count == 0u) return -2147483647;
        int gateCut = items[0].Logit - 352;
        if (count == 20u && items[19].Logit >= gateCut)
            return items[19].Logit + 1;
        return gateCut;
    }

    private uint BuildSpokenCdf(
        int[] logits,
        ReadOnlySpan<ushort> history,
        int stepIndex,
        bool allowEos,
        int eosBoostQ7,
        ushort[] keptToks,
        uint[] cdfOut)
    {
        int V = _vocabSize;
        ushort sp = (ushort)_spaceTokenId;
        ushort prevToken = stepIndex > 0 ? history[stepIndex - 1] : (ushort)0;
        bool afterSep = stepIndex > 0 && prevToken >= _directCharStart &&
                        (_tokFlags[prevToken] & TfSepPunct) != 0;

        Span<byte> blocked = stackalloc byte[MaxVocab];
        Span<byte> recentCnt = stackalloc byte[MaxVocab];
        blocked.Slice(0, V).Clear();
        recentCnt.Slice(0, V).Clear();

        if (stepIndex >= 2 && history[stepIndex - 1] == history[stepIndex - 2])
        {
            ushort rep = history[stepIndex - 1];
            if (rep < V) blocked[rep] = 1;
        }
        if (stepIndex >= 4)
        {
            ushort h0 = history[stepIndex - 4];
            ushort h1 = history[stepIndex - 3];
            ushort h2 = history[stepIndex - 2];
            ushort h3 = history[stepIndex - 1];
            for (int p = 0; p + 4 < stepIndex; p++)
            {
                if (history[p] == h0 && history[p + 1] == h1 &&
                    history[p + 2] == h2 && history[p + 3] == h3)
                {
                    ushort banned = history[p + 4];
                    if (banned < V && banned != sp)
                    {
                        blocked[banned] = 1;
                    }
                }
            }
        }

        int winStart = stepIndex > 24 ? (stepIndex - 24) : 0;
        for (int p = winStart; p < stepIndex; p++)
        {
            ushort ht = history[p];
            if (ht >= _directCharStart && ht < V && (_tokFlags[ht] & TfSepPunct) == 0)
            {
                if (recentCnt[ht] < 3) recentCnt[ht]++;
            }
        }

        int rawBestChar = -1000000;
        for (int t = _directCharStart; t < V; t++)
        {
            byte fl = _tokFlags[t];
            if ((fl & TfValid) != 0 && (fl & TfPeriod) == 0 && blocked[t] == 0)
            {
                int l = logits[t];
                if (l > rawBestChar) rawBestChar = l;
            }
        }
        int rawEosGap = logits[TokEos] - rawBestChar;
        bool atClauseEnd = (rawEosGap >= -416) || (eosBoostQ7 >= 2048);

        Span<StegoCand> topItems = stackalloc StegoCand[20];
        uint topCount = 0;

        if (allowEos && !afterSep && stepIndex > 0 && atClauseEnd)
        {
            Top20Insert(topItems, ref topCount, new StegoCand
            {
                Tok = TokEos,
                Logit = logits[TokEos] + eosBoostQ7
            });
        }

        int cutoff = Top20Cutoff(topItems, topCount);
        bool forbidSep = stepIndex == 0 || afterSep;

        for (int t = _directCharStart; t < V; t++)
        {
            int rawL = logits[t];
            if (rawL < cutoff) continue;

            byte fl = _tokFlags[t];
            if ((fl & TfValid) == 0 || (fl & TfPeriod) != 0) continue;
            if (blocked[t] != 0) continue;
            if (forbidSep && (fl & TfSepPunct) != 0) continue;
            if (stepIndex > 0 && (ushort)t == prevToken && (fl & TfCjk) != 0 && rawL < rawBestChar) continue;

            int adjL = rawL - recentCnt[t] * 32;
            if (adjL < cutoff) continue;

            Top20Insert(topItems, ref topCount, new StegoCand
            {
                Logit = adjL,
                Tok = (ushort)t
            });
            cutoff = Top20Cutoff(topItems, topCount);
        }

        if (topCount == 0u)
        {
            for (int t = _directCharStart; t < V; t++)
            {
                byte fl = _tokFlags[t];
                if ((fl & TfValid) == 0 || (fl & (TfSepPunct | TfPeriod)) != 0) continue;
                Top20Insert(topItems, ref topCount, new StegoCand { Logit = logits[t], Tok = (ushort)t });
                if (topCount >= 16u) break;
            }
        }

        int maxL = topItems[0].Logit;
        uint capN = topCount;
        uint eligibleN = 0;
        ulong totalW = 0;
        for (uint i = 0; i < capN; i++)
        {
            int rawDiff = topItems[(int)i].Logit - maxL;
            if (i >= 1u && rawDiff < -352) break;
            int scaledDiff = (rawDiff * 64) >> 7;
            int idx = ClampI32(scaledDiff + ExpMaxDelta, 0, ExpMaxDelta);
            uint w = _expLutQ15[idx];
            totalW += w;
            eligibleN++;
        }
        if (totalW == 0) totalW = 1;

        Span<uint> rawW = stackalloc uint[StegoMaxKeep];
        ulong keptSumW = 0;
        uint K = 0;

        for (uint i = 0; i < eligibleN; i++)
        {
            int scaledDiff = ((topItems[(int)i].Logit - maxL) * 64) >> 7;
            int idx = ClampI32(scaledDiff + ExpMaxDelta, 0, ExpMaxDelta);
            uint w = _expLutQ15[idx];
            if (w == 0) w = 1;
            keptToks[K] = topItems[(int)i].Tok;
            rawW[(int)K] = w;
            keptSumW += w;
            K++;
            if (keptSumW * 100UL >= totalW * 97UL)
                break;
        }

        if (allowEos && !afterSep && stepIndex > 0 && atClauseEnd)
        {
            bool hasEos = false;
            for (uint i = 0; i < K; i++)
            {
                if (keptToks[i] == TokEos) { hasEos = true; break; }
            }
            if (!hasEos)
            {
                int eosL = logits[TokEos] + eosBoostQ7;
                int scaledDiff = ((eosL - maxL) * 64) >> 7;
                int idx = ClampI32(scaledDiff + ExpMaxDelta, 0, ExpMaxDelta);
                uint w = _expLutQ15[idx];
                if (w < 4096u) w = 4096u;
                if (K < StegoMaxKeep)
                {
                    keptToks[K] = TokEos;
                    rawW[(int)K] = w;
                    keptSumW += w;
                    K++;
                }
                else
                {
                    keptSumW -= rawW[(int)(K - 1)];
                    keptToks[K - 1] = TokEos;
                    rawW[(int)(K - 1)] = w;
                    keptSumW += w;
                }
            }
        }

        uint rem = StegoTotalFreq - K;
        Span<uint> freq = stackalloc uint[StegoMaxKeep];
        uint sumF = 0;
        for (uint i = 0; i < K; i++)
        {
            uint f = 1u + (uint)(((ulong)rawW[(int)i] * rem) / keptSumW);
            freq[(int)i] = f;
            sumF += f;
        }
        freq[0] += (StegoTotalFreq - sumF);

        cdfOut[0] = 0;
        for (uint i = 0; i < K; i++)
        {
            cdfOut[i + 1] = cdfOut[i] + freq[(int)i];
        }
        return K;
    }

    private sealed class SettledTracker
    {
        public readonly byte[] Bytes;
        public int SettledBits;
        public bool HeaderParsed;
        public int TargetBits;
        public bool InvalidHeader;
        public int PostTargetSteps;

        public SettledTracker(int byteCap)
        {
            Bytes = new byte[byteCap];
        }

        public void PushBit(byte bit)
        {
            int bIdx = SettledBits >> 3;
            if (bIdx < Bytes.Length)
            {
                if ((SettledBits & 7) == 0) Bytes[bIdx] = 0;
                if (bit != 0) Bytes[bIdx] |= (byte)(1 << (7 - (SettledBits & 7)));
            }
            SettledBits++;

            if (!HeaderParsed && SettledBits == 24)
            {
                ushort salt16 = (ushort)((Bytes[0] << 8) | Bytes[1]);
                ushort mask16 = LengthMask16(salt16);
                byte b2 = (byte)(Bytes[2] ^ (byte)(mask16 >> 8));
                if ((b2 & 0x80) == 0)
                {
                    HeaderParsed = true;
                    ushort plen = b2;
                    if (plen < 6 || (3 + plen) > Bytes.Length)
                    {
                        InvalidHeader = true;
                    }
                    else
                    {
                        TargetBits = 24 + plen * 8;
                    }
                }
            }
            else if (!HeaderParsed && SettledBits == 32)
            {
                HeaderParsed = true;
                ushort salt16 = (ushort)((Bytes[0] << 8) | Bytes[1]);
                ushort mask16 = LengthMask16(salt16);
                byte b2 = (byte)(Bytes[2] ^ (byte)(mask16 >> 8));
                byte b3 = (byte)(Bytes[3] ^ (byte)(mask16 & 0xFF));
                ushort plen = (ushort)(((b2 & 0x7F) << 8) | b3);
                if (plen < 128 || plen > 4096 || (4 + plen) > Bytes.Length)
                {
                    InvalidHeader = true;
                }
                else
                {
                    TargetBits = 32 + plen * 8;
                }
            }
        }

        public void ComputeEosPolicy(out bool allowEos, out int eosBoostQ7)
        {
            if (!HeaderParsed || InvalidHeader || SettledBits < TargetBits)
            {
                allowEos = false;
                eosBoostQ7 = 0;
                return;
            }
            allowEos = true;
            int boost = 640 + PostTargetSteps * 32;
            if (boost > 2048) boost = 2048;
            eosBoostQ7 = boost;
        }
    }

    public bool IsPlausibleSpoken(ReadOnlySpan<byte> utf8Text)
    {
        if (utf8Text.Length < 12) return false;
        int pos = 0;
        int charCount = 0;
        ushort prevTok = 0;
        ushort sp = (ushort)_spaceTokenId;

        while (pos < utf8Text.Length)
        {
            int nb = Utf8DecodeOne(utf8Text[pos..], out uint sc);
            if (nb <= 0 || sc == 0x3002u) return false;
            int tok = HashLookup(sc);
            if (tok < _directCharStart) return false;
            if (charCount == 0 && (_tokFlags[tok] & TfSepPunct) != 0) return false;
            if (charCount > 0 && prevTok >= _directCharStart &&
                (_tokFlags[prevTok] & TfSepPunct) != 0 &&
                (_tokFlags[tok] & TfSepPunct) != 0) return false;
            prevTok = (ushort)tok;
            charCount++;
            pos += nb;
        }
        if (prevTok == sp) return false;
        return charCount >= 8;
    }

    public string? EncodeSpoken(
        int personaToken,
        ReadOnlySpan<byte> sivPacket,
        ushort rawPayloadLen,
        ReadOnlySpan<byte> tailSeed16,
        Action<string>? onDelta = null)
    {
        if (personaToken < TokPLife || personaToken > TokPBiz) return null;
        int hdrLen = rawPayloadLen <= 127 ? 3 : 4;
        if (rawPayloadLen < 6 || rawPayloadLen > 4096 || sivPacket.Length != (hdrLen + rawPayloadLen)) return null;

        ushort salt16 = (ushort)((sivPacket[0] << 8) | sivPacket[1]);
        TailPrng rng = default;
        rng.Init(tailSeed16, salt16);

        int srcBitPos = 0;
        int packetBits = sivPacket.Length * 8;
        var st = new SettledTracker(sivPacket.Length + 64);

        InferenceContext ctx = AcquireContext();
        try
        {
            int[] logits = ctx.Logits;
            ushort[] keptToks = ctx.KeptToks;
            uint[] cdf = ctx.StegoCdf;
            ushort[] history = ctx.History;

            ForwardOne(ctx, TokBos, null, true);
            ForwardOne(ctx, (ushort)personaToken, logits, true);

            ulong value = 0;
            for (int i = 0; i < 48; i++)
            {
                byte b;
                if (srcBitPos < packetBits)
                {
                    b = (byte)((sivPacket[srcBitPos >> 3] >> (7 - (srcBitPos & 7))) & 1);
                    srcBitPos++;
                }
                else
                {
                    b = rng.NextBit();
                }
                value = (value << 1) | b;
            }

            ulong low = 0;
            ulong high = WncTopMask;
            ulong pending = 0;
            int outCap = Math.Max(sivPacket.Length * 24 + 512, 2048);
            byte[] utf8Out = new byte[outCap];
            int outLen = 0;
            int flushedLen = 0;
            int toksSinceFlush = 0;

            for (int stepIdx = 0; stepIdx < 4096; stepIdx++)
            {
                st.ComputeEosPolicy(out bool allowEos, out int eosBoost);
                uint K = BuildSpokenCdf(logits, history, stepIdx, allowEos, eosBoost, keptToks, cdf);

                ulong range = high - low + 1UL;
                ulong step = range >> StegoTotalBits;
                ulong scaled = (value - low) / step;
                if (scaled >= StegoTotalFreq) scaled = StegoTotalFreq - 1UL;

                uint chosenIdx = 0;
                for (uint i = 0; i < K; i++)
                {
                    if (scaled >= cdf[i] && scaled < cdf[i + 1])
                    {
                        chosenIdx = i;
                        break;
                    }
                }
                ushort chosenTok = keptToks[chosenIdx];
                if (chosenTok == TokEos)
                {
                    if (onDelta is not null && outLen > flushedLen)
                    {
                        onDelta(Encoding.UTF8.GetString(utf8Out, flushedLen, outLen - flushedLen));
                    }
                    return Encoding.UTF8.GetString(utf8Out, 0, outLen);
                }

                if (allowEos)
                {
                    st.PostTargetSteps++;
                }

                int nb = Utf8EncodeOne(_tokenScalars[chosenTok], utf8Out.AsSpan(outLen));
                if (nb < 0) return null;
                outLen += nb;
                history[stepIdx] = chosenTok;
                toksSinceFlush++;

                if (onDelta is not null && (toksSinceFlush >= 12 || (toksSinceFlush >= 5 && (_tokFlags[chosenTok] & TfSepPunct) != 0)))
                {
                    onDelta(Encoding.UTF8.GetString(utf8Out, flushedLen, outLen - flushedLen));
                    flushedLen = outLen;
                    toksSinceFlush = 0;
                }

                ulong cLo = cdf[chosenIdx];
                ulong cHi = cdf[chosenIdx + 1];
                high = (cHi == StegoTotalFreq) ? high : (low + step * cHi - 1UL);
                low = low + step * cLo;

                for (;;)
                {
                    if ((low & WncHalf) == (high & WncHalf))
                    {
                        byte b = (byte)((low >> 47) & 1UL);
                        st.PushBit(b);
                        while (pending > 0)
                        {
                            st.PushBit((byte)(b ^ 1));
                            pending--;
                        }
                    }
                    else if (low >= WncQuarter && high < WncThreeQuarter)
                    {
                        pending++;
                        low -= WncQuarter;
                        high -= WncQuarter;
                        value -= WncQuarter;
                    }
                    else
                    {
                        break;
                    }
                    low = (low << 1) & WncTopMask;
                    high = ((high << 1) | 1UL) & WncTopMask;
                    byte nbBit;
                    if (srcBitPos < packetBits)
                    {
                        nbBit = (byte)((sivPacket[srcBitPos >> 3] >> (7 - (srcBitPos & 7))) & 1);
                        srcBitPos++;
                    }
                    else
                    {
                        nbBit = rng.NextBit();
                    }
                    value = ((value << 1) | nbBit) & WncTopMask;
                }

                if (st.InvalidHeader) return null;
                ForwardOne(ctx, chosenTok, logits, true);
                if ((ctx.Pos >= 320 && chosenTok == (ushort)_spaceTokenId) || ctx.Pos >= 400)
                {
                    ctx.Pos = 0;
                    ForwardOne(ctx, TokBos, null, true);
                    ForwardOne(ctx, (ushort)personaToken, logits, true);
                }
            }

            return null;
        }
        finally
        {
            ReleaseContext(ctx);
        }
    }

    public byte[]? DecodeSpoken(int personaToken, ReadOnlySpan<byte> utf8Spoken)
    {
        if (personaToken < TokPLife || personaToken > TokPBiz) return null;
        if (!IsPlausibleSpoken(utf8Spoken)) return null;

        ushort[] toks = new ushort[utf8Spoken.Length + 1];
        int nToks = 0;
        int pos = 0;
        while (pos < utf8Spoken.Length)
        {
            int nb = Utf8DecodeOne(utf8Spoken[pos..], out uint sc);
            if (nb <= 0) return null;
            int tok = HashLookup(sc);
            if (tok < _directCharStart) return null;
            toks[nToks++] = (ushort)tok;
            pos += nb;
        }

        int outCap = Math.Min(Math.Max(utf8Spoken.Length + 64, 512), 4160);
        var st = new SettledTracker(outCap);

        InferenceContext ctx = AcquireContext();
        try
        {
            int[] logits = ctx.Logits;
            ushort[] keptToks = ctx.KeptToks;
            uint[] cdf = ctx.StegoCdf;

            ForwardOne(ctx, TokBos, null, true);
            ForwardOne(ctx, (ushort)personaToken, logits, true);

            ulong low = 0;
            ulong high = WncTopMask;
            ulong pending = 0;

            for (int stepIdx = 0; stepIdx < nToks; stepIdx++)
            {
                st.ComputeEosPolicy(out bool allowEos, out int eosBoost);
                uint K = BuildSpokenCdf(logits, toks, stepIdx, allowEos, eosBoost, keptToks, cdf);

                ushort targetTok = toks[stepIdx];
                int foundIdx = -1;
                for (uint i = 0; i < K; i++)
                {
                    if (keptToks[i] == targetTok)
                    {
                        foundIdx = (int)i;
                        break;
                    }
                }
                if (foundIdx < 0) return null;

                if (allowEos)
                {
                    st.PostTargetSteps++;
                }
                ulong range = high - low + 1UL;
                ulong step = range >> StegoTotalBits;
                ulong cLo = cdf[foundIdx];
                ulong cHi = cdf[foundIdx + 1];
                high = (cHi == StegoTotalFreq) ? high : (low + step * cHi - 1UL);
                low = low + step * cLo;

                for (;;)
                {
                    if ((low & WncHalf) == (high & WncHalf))
                    {
                        byte b = (byte)((low >> 47) & 1UL);
                        st.PushBit(b);
                        while (pending > 0)
                        {
                            st.PushBit((byte)(b ^ 1));
                            pending--;
                        }
                    }
                    else if (low >= WncQuarter && high < WncThreeQuarter)
                    {
                        pending++;
                        low -= WncQuarter;
                        high -= WncQuarter;
                    }
                    else
                    {
                        break;
                    }
                    low = (low << 1) & WncTopMask;
                    high = ((high << 1) | 1UL) & WncTopMask;
                }

                if (st.InvalidHeader) return null;
                if (stepIdx + 1 < nToks)
                {
                    ForwardOne(ctx, targetTok, logits, true);
                    if ((ctx.Pos >= 320 && targetTok == (ushort)_spaceTokenId) || ctx.Pos >= 400)
                    {
                        ctx.Pos = 0;
                        ForwardOne(ctx, TokBos, null, true);
                        ForwardOne(ctx, (ushort)personaToken, logits, true);
                    }
                }
            }

            st.ComputeEosPolicy(out bool finalAllowEos, out _);
            if (!finalAllowEos) return null;

            int byteLen = st.TargetBits >> 3;
            return st.Bytes.AsSpan(0, byteLen).ToArray();
        }
        finally
        {
            ReleaseContext(ctx);
        }
    }
}
