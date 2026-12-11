using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Whisper.Core;

/// <summary>
/// Whisper v2.2 Lightweight High-Density Semantic-Aligned Spoken Steganography (<c>WSP3</c>).
/// Bit-for-bit compatible with macOS <c>SpokenStegoCodec.swift</c>.
/// </summary>
public static class SpokenStegoCodec
{
    public const int PersonaLife = 4;
    public const int PersonaTech = 5;
    public const int PersonaBro = 6;

    private static readonly int[] AllPersonas = { PersonaLife, PersonaTech, PersonaBro };

    private static readonly byte[] SivMacSalt = Encoding.UTF8.GetBytes("Whisper.v2.SpokenSIV.Salt");
    private static readonly byte[] SivMacInfo = Encoding.UTF8.GetBytes("Whisper.v2.SpokenSIV.MacKey");
    private static readonly byte[] SivEncInfo = Encoding.UTF8.GetBytes("Whisper.v2.SpokenSIV20.EncKeyNonce");

    private const string Alnum64Chars = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ-_";
    private static readonly Dictionary<int, int> Alnum64Map = BuildAlnum64Map();
    private static readonly int[] DigitBits = { 0, 4, 7, 10, 14, 17, 20, 24, 27, 30, 34, 37, 40, 44, 47, 50, 54 };
    private static readonly ulong[] Pow10 =
    {
        1UL, 10UL, 100UL, 1_000UL, 10_000UL, 100_000UL, 1_000_000UL, 10_000_000UL,
        100_000_000UL, 1_000_000_000UL, 10_000_000_000UL, 100_000_000_000UL,
        1_000_000_000_000UL, 10_000_000_000_000UL, 100_000_000_000_000UL,
        1_000_000_000_000_000UL, 10_000_000_000_000_000UL
    };

    private static Dictionary<int, int> BuildAlnum64Map()
    {
        var map = new Dictionary<int, int>(64);
        for (int i = 0; i < Alnum64Chars.Length; i++)
        {
            map[Alnum64Chars[i]] = i;
        }
        return map;
    }

    private sealed class LexiconAsset
    {
        public readonly string[] T0;
        public readonly string[] T1;
        public readonly Rune[] Top64;
        public readonly Rune[] T2;
        public readonly Rune[] T3;

        public readonly Dictionary<string, int> T0Map;
        public readonly Dictionary<string, int> T1Map;
        public readonly Dictionary<int, int> Top64Map;
        public readonly Dictionary<int, int> T2Map;
        public readonly Dictionary<int, int> T3Map;

        public readonly string[] Slot0;
        public readonly string[][] Verbs;
        public readonly string[][] Nouns;
        public readonly string[][] Evals;

        public readonly Dictionary<string, int> Slot0Map;
        public readonly Dictionary<string, int>[] VerbMaps;
        public readonly Dictionary<string, int>[] EvalMaps;
        public readonly Dictionary<string, (int Bucket, int Index)> NounGlobalMap;

        private LexiconAsset(
            string[] t0, string[] t1, Rune[] top64, Rune[] t2, Rune[] t3,
            string[] slot0, string[][] verbs, string[][] nouns, string[][] evals)
        {
            T0 = t0; T1 = t1; Top64 = top64; T2 = t2; T3 = t3;
            Slot0 = slot0; Verbs = verbs; Nouns = nouns; Evals = evals;

            T0Map = new Dictionary<string, int>(t0.Length, StringComparer.Ordinal);
            for (int i = 0; i < t0.Length; i++) T0Map[t0[i]] = i;
            T1Map = new Dictionary<string, int>(t1.Length, StringComparer.Ordinal);
            for (int i = 0; i < t1.Length; i++) T1Map[t1[i]] = i;
            Top64Map = new Dictionary<int, int>(64);
            for (int i = 0; i < top64.Length; i++) Top64Map[top64[i].Value] = i;
            T2Map = new Dictionary<int, int>(512);
            for (int i = 0; i < t2.Length; i++) T2Map[t2[i].Value] = i;
            T3Map = new Dictionary<int, int>(4096);
            for (int i = 0; i < t3.Length; i++) T3Map[t3[i].Value] = i;

            Slot0Map = new Dictionary<string, int>(256, StringComparer.Ordinal);
            for (int i = 0; i < slot0.Length; i++) Slot0Map[slot0[i]] = i;

            VerbMaps = new Dictionary<string, int>[8];
            EvalMaps = new Dictionary<string, int>[8];
            NounGlobalMap = new Dictionary<string, (int, int)>(1024, StringComparer.Ordinal);
            for (int b = 0; b < 8; b++)
            {
                var vm = new Dictionary<string, int>(128, StringComparer.Ordinal);
                for (int i = 0; i < verbs[b].Length; i++) vm[verbs[b][i]] = i;
                VerbMaps[b] = vm;
                var em = new Dictionary<string, int>(128, StringComparer.Ordinal);
                for (int i = 0; i < evals[b].Length; i++) em[evals[b][i]] = i;
                EvalMaps[b] = em;
                for (int i = 0; i < nouns[b].Length; i++) NounGlobalMap[nouns[b][i]] = (b, i);
            }
        }

        public static LexiconAsset? Load(byte[] bytes)
        {
            if (bytes.Length < 28) return null;
            if (bytes[0] != 0x57 || bytes[1] != 0x53 || bytes[2] != 0x50 || bytes[3] != 0x33) return null;

            int off = 4;
            int ReadU32()
            {
                int v = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(off, 4));
                off += 4;
                return v;
            }

            int version = ReadU32();
            int t0Count = ReadU32();
            int t1Count = ReadU32();
            int top64Count = ReadU32();
            int t2Count = ReadU32();
            int slot0Count = ReadU32();
            if (version != 3 || t0Count != 128 || t1Count != 2048 || top64Count != 64 ||
                t2Count != 512 || slot0Count != 256)
            {
                return null;
            }

            string[]? ReadStrList(int count)
            {
                var arr = new string[count];
                for (int i = 0; i < count; i++)
                {
                    if (off >= bytes.Length) return null;
                    int len = bytes[off++];
                    if (off + len > bytes.Length) return null;
                    arr[i] = Encoding.UTF8.GetString(bytes, off, len);
                    off += len;
                }
                return arr;
            }

            string[]? t0 = ReadStrList(t0Count);
            string[]? t1 = ReadStrList(t1Count);
            string[]? top64Strs = ReadStrList(top64Count);
            string[]? t2Strs = ReadStrList(t2Count);
            string[]? slot0 = ReadStrList(slot0Count);
            if (t0 is null || t1 is null || top64Strs is null || t2Strs is null || slot0 is null)
            {
                return null;
            }

            var verbs = new string[8][];
            var nouns = new string[8][];
            var evals = new string[8][];
            for (int b = 0; b < 8; b++)
            {
                string[]? vb = ReadStrList(128);
                string[]? nb = ReadStrList(128);
                string[]? eb = ReadStrList(128);
                if (vb is null || nb is null || eb is null) return null;
                verbs[b] = vb;
                nouns[b] = nb;
                evals[b] = eb;
            }

            var top64 = new Rune[64];
            for (int i = 0; i < 64; i++) top64[i] = Rune.GetRuneAt(top64Strs[i], 0);
            var t2 = new Rune[512];
            for (int i = 0; i < 512; i++) t2[i] = Rune.GetRuneAt(t2Strs[i], 0);
            Rune[] t3 = HanziCodec.Vocabulary;
            if (t3.Length != 4096) return null;

            return new LexiconAsset(t0, t1, top64, t2, t3, slot0, verbs, nouns, evals);
        }
    }

    private static readonly object AssetLock = new();
    private static LexiconAsset? _cachedAsset;
    private static bool _loadAttempted;

    public static void Prewarm() => _ = GetAsset();

    public static bool IsModelAvailable => GetAsset() is not null;

    private static LexiconAsset? GetAsset()
    {
        lock (AssetLock)
        {
            if (_loadAttempted) return _cachedAsset;
            _loadAttempted = true;

            string? envPath = Environment.GetEnvironmentVariable("WHISPER_SPOKEN_ASSET_PATH");
            if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
            {
                _cachedAsset = LexiconAsset.Load(File.ReadAllBytes(envPath));
                if (_cachedAsset is not null) return _cachedAsset;
            }

            Assembly asm = typeof(SpokenStegoCodec).Assembly;
            using Stream? resStream = asm.GetManifestResourceStream("Whisper.Core.whisper_spoken_v2.bin");
            if (resStream is not null)
            {
                using var ms = new MemoryStream();
                resStream.CopyTo(ms);
                _cachedAsset = LexiconAsset.Load(ms.ToArray());
                if (_cachedAsset is not null) return _cachedAsset;
            }

            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "whisper_spoken_v2.bin"),
                Path.Combine(Directory.GetCurrentDirectory(), "spec", "whisper_spoken_v2.bin"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "spec", "whisper_spoken_v2.bin"),
                Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "spec", "whisper_spoken_v2.bin")
            };
            foreach (string p in candidates)
            {
                if (File.Exists(p))
                {
                    _cachedAsset = LexiconAsset.Load(File.ReadAllBytes(p));
                    if (_cachedAsset is not null) return _cachedAsset;
                }
            }
            return null;
        }
    }

    // ---- Bit Buffer Helpers ----

    private static void AppendBits(List<byte> bits, ulong val, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits.Add((byte)((val >> i) & 1UL));
        }
    }

    private static bool TryReadBits(byte[] bits, ref int pos, int count, out ulong val)
    {
        val = 0;
        if (pos + count > bits.Length) return false;
        for (int i = 0; i < count; i++)
        {
            val = (val << 1) | bits[pos++];
        }
        return true;
    }

    // ---- Optimal DP Prefix Compressor / Decompressor ----

    private enum ActKind { C64, T0, T1, T2, T3, Digits, Alnum, RawUtf8 }

    private readonly struct CompAction
    {
        public readonly ActKind Kind;
        public readonly int IdOrLen;
        public readonly ulong DigitVal;
        public readonly int[]? AlnumIds;
        public readonly byte[]? RawBytes;

        public CompAction(ActKind kind, int idOrLen, ulong digitVal = 0, int[]? alnumIds = null, byte[]? rawBytes = null)
        {
            Kind = kind; IdOrLen = idOrLen; DigitVal = digitVal; AlnumIds = alnumIds; RawBytes = rawBytes;
        }
    }

    private static byte[] CompressBits(string text, LexiconAsset asset)
    {
        var runes = new List<Rune>(text.Length);
        foreach (Rune r in text.EnumerateRunes()) runes.Add(r);
        int n = runes.Count;
        const int inf = 1_000_000_000;
        var dpCost = new int[n + 1];
        Array.Fill(dpCost, inf);
        var dpAct = new CompAction[n + 1];
        var dpNext = new int[n + 1];
        dpCost[n] = 7;

        var subSb = new StringBuilder(16);
        for (int i = n - 1; i >= 0; i--)
        {
            int maxL = Math.Min(5, n - i);
            if (maxL >= 2)
            {
                subSb.Clear();
                subSb.Append(runes[i].ToString());
                for (int l = 2; l <= maxL; l++)
                {
                    subSb.Append(runes[i + l - 1].ToString());
                    string sub = subSb.ToString();
                    if (asset.T0Map.TryGetValue(sub, out int id0) && 9 + dpCost[i + l] < dpCost[i])
                    {
                        dpCost[i] = 9 + dpCost[i + l];
                        dpAct[i] = new CompAction(ActKind.T0, id0);
                        dpNext[i] = i + l;
                    }
                    if (asset.T1Map.TryGetValue(sub, out int id1) && 13 + dpCost[i + l] < dpCost[i])
                    {
                        dpCost[i] = 13 + dpCost[i + l];
                        dpAct[i] = new CompAction(ActKind.T1, id1);
                        dpNext[i] = i + l;
                    }
                }
            }

            int rv = runes[i].Value;
            if (asset.Top64Map.TryGetValue(rv, out int id64) && 8 + dpCost[i + 1] < dpCost[i])
            {
                dpCost[i] = 8 + dpCost[i + 1];
                dpAct[i] = new CompAction(ActKind.C64, id64);
                dpNext[i] = i + 1;
            }
            if (asset.T2Map.TryGetValue(rv, out int id2) && 12 + dpCost[i + 1] < dpCost[i])
            {
                dpCost[i] = 12 + dpCost[i + 1];
                dpAct[i] = new CompAction(ActKind.T2, id2);
                dpNext[i] = i + 1;
            }
            if (asset.T3Map.TryGetValue(rv, out int id3) && 16 + dpCost[i + 1] < dpCost[i])
            {
                dpCost[i] = 16 + dpCost[i + 1];
                dpAct[i] = new CompAction(ActKind.T3, id3);
                dpNext[i] = i + 1;
            }

            if (rv >= 0x30 && rv <= 0x39)
            {
                ulong val = 0;
                int md = 0;
                while (md < 16 && i + md < n)
                {
                    int dv = runes[i + md].Value;
                    if (dv < 0x30 || dv > 0x39) break;
                    val = val * 10UL + (ulong)(dv - 0x30);
                    md++;
                    int c = 9 + DigitBits[md] + dpCost[i + md];
                    if (c < dpCost[i])
                    {
                        dpCost[i] = c;
                        dpAct[i] = new CompAction(ActKind.Digits, md, val);
                        dpNext[i] = i + md;
                    }
                }
            }

            if (Alnum64Map.ContainsKey(rv))
            {
                var ids = new List<int>(16);
                int ma = 0;
                while (ma < 16 && i + ma < n && Alnum64Map.TryGetValue(runes[i + ma].Value, out int aid))
                {
                    ids.Add(aid);
                    ma++;
                    int c = 10 + 6 * ma + dpCost[i + ma];
                    if (c < dpCost[i])
                    {
                        dpCost[i] = c;
                        dpAct[i] = new CompAction(ActKind.Alnum, ma, 0, ids.ToArray());
                        dpNext[i] = i + ma;
                    }
                }
            }

            byte[] rb = Encoding.UTF8.GetBytes(runes[i].ToString());
            if (rb.Length is >= 1 and <= 4)
            {
                int c = 9 + 8 * rb.Length + dpCost[i + 1];
                if (c < dpCost[i])
                {
                    dpCost[i] = c;
                    dpAct[i] = new CompAction(ActKind.RawUtf8, rb.Length, 0, null, rb);
                    dpNext[i] = i + 1;
                }
            }
        }

        var bits = new List<byte>(dpCost[0] + 16);
        int idx = 0;
        while (idx < n)
        {
            CompAction act = dpAct[idx];
            switch (act.Kind)
            {
                case ActKind.C64:
                    AppendBits(bits, 0b00, 2); AppendBits(bits, (ulong)act.IdOrLen, 6); break;
                case ActKind.T0:
                    AppendBits(bits, 0b01, 2); AppendBits(bits, (ulong)act.IdOrLen, 7); break;
                case ActKind.T1:
                    AppendBits(bits, 0b10, 2); AppendBits(bits, (ulong)act.IdOrLen, 11); break;
                case ActKind.T2:
                    AppendBits(bits, 0b110, 3); AppendBits(bits, (ulong)act.IdOrLen, 9); break;
                case ActKind.T3:
                    AppendBits(bits, 0b1110, 4); AppendBits(bits, (ulong)act.IdOrLen, 12); break;
                case ActKind.Digits:
                    AppendBits(bits, 0b11110, 5); AppendBits(bits, (ulong)(act.IdOrLen - 1), 4);
                    AppendBits(bits, act.DigitVal, DigitBits[act.IdOrLen]); break;
                case ActKind.Alnum:
                    AppendBits(bits, 0b111110, 6); AppendBits(bits, (ulong)(act.IdOrLen - 1), 4);
                    foreach (int aid in act.AlnumIds!) AppendBits(bits, (ulong)aid, 6); break;
                case ActKind.RawUtf8:
                    AppendBits(bits, 0b1111110, 7); AppendBits(bits, (ulong)(act.IdOrLen - 1), 2);
                    foreach (byte b in act.RawBytes!) AppendBits(bits, b, 8); break;
            }
            idx = dpNext[idx];
        }
        AppendBits(bits, 0b1111111, 7); // <EOS>
        return bits.ToArray();
    }

    private static string? DecompressBits(byte[] bits, LexiconAsset asset)
    {
        int pos = 0;
        var sb = new StringBuilder(bits.Length / 4);
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        while (true)
        {
            if (!TryReadBits(bits, ref pos, 1, out ulong b0)) return null;
            if (b0 == 0)
            {
                if (!TryReadBits(bits, ref pos, 1, out ulong b1)) return null;
                if (b1 == 0)
                {
                    if (!TryReadBits(bits, ref pos, 6, out ulong id)) return null;
                    sb.Append(asset.Top64[(int)id].ToString());
                }
                else
                {
                    if (!TryReadBits(bits, ref pos, 7, out ulong id)) return null;
                    sb.Append(asset.T0[(int)id]);
                }
            }
            else
            {
                if (!TryReadBits(bits, ref pos, 1, out ulong b1)) return null;
                if (b1 == 0)
                {
                    if (!TryReadBits(bits, ref pos, 11, out ulong id)) return null;
                    sb.Append(asset.T1[(int)id]);
                }
                else
                {
                    if (!TryReadBits(bits, ref pos, 1, out ulong b2)) return null;
                    if (b2 == 0)
                    {
                        if (!TryReadBits(bits, ref pos, 9, out ulong id)) return null;
                        sb.Append(asset.T2[(int)id].ToString());
                    }
                    else
                    {
                        if (!TryReadBits(bits, ref pos, 1, out ulong b3)) return null;
                        if (b3 == 0)
                        {
                            if (!TryReadBits(bits, ref pos, 12, out ulong id)) return null;
                            sb.Append(asset.T3[(int)id].ToString());
                        }
                        else
                        {
                            if (!TryReadBits(bits, ref pos, 1, out ulong b4)) return null;
                            if (b4 == 0)
                            {
                                if (!TryReadBits(bits, ref pos, 4, out ulong lRaw)) return null;
                                int len = (int)lRaw + 1;
                                if (!TryReadBits(bits, ref pos, DigitBits[len], out ulong val) || val >= Pow10[len]) return null;
                                sb.Append(val.ToString().PadLeft(len, '0'));
                            }
                            else
                            {
                                if (!TryReadBits(bits, ref pos, 1, out ulong b5)) return null;
                                if (b5 == 0)
                                {
                                    if (!TryReadBits(bits, ref pos, 4, out ulong lRaw)) return null;
                                    int len = (int)lRaw + 1;
                                    for (int k = 0; k < len; k++)
                                    {
                                        if (!TryReadBits(bits, ref pos, 6, out ulong aid)) return null;
                                        sb.Append(Alnum64Chars[(int)aid]);
                                    }
                                }
                                else
                                {
                                    if (!TryReadBits(bits, ref pos, 1, out ulong b6)) return null;
                                    if (b6 == 0)
                                    {
                                        if (!TryReadBits(bits, ref pos, 2, out ulong nbRaw)) return null;
                                        int nb = (int)nbRaw + 1;
                                        var rb = new byte[nb];
                                        for (int k = 0; k < nb; k++)
                                        {
                                            if (!TryReadBits(bits, ref pos, 8, out ulong bv)) return null;
                                            rb[k] = (byte)bv;
                                        }
                                        string ch;
                                        try { ch = strictUtf8.GetString(rb); }
                                        catch { return null; }
                                        int runeCount = 0;
                                        int firstVal = 0;
                                        foreach (Rune r in ch.EnumerateRunes())
                                        {
                                            if (runeCount == 0) firstVal = r.Value;
                                            runeCount++;
                                        }
                                        if (runeCount != 1) return null;
                                        if (firstVal < 0x20 && firstVal != 0x0A && firstVal != 0x09) return null;
                                        sb.Append(ch);
                                    }
                                    else
                                    {
                                        return sb.ToString();
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private static int PersonaSlot0Mask(int persona) => persona switch
    {
        PersonaTech => 0x55,
        PersonaBro => 0xAA,
        _ => 0x00
    };

    private static int PersonaEvalMask(int persona) => persona switch
    {
        PersonaTech => 0x2A,
        PersonaBro => 0x55,
        _ => 0x00
    };

    private static int PersonaBucketXor(int persona) => persona switch
    {
        PersonaTech => 5,
        PersonaBro => 3,
        _ => 0
    };

    // ---- Encrypt ----

    public static string EncryptSpoken(
        string plaintext,
        string passphrase,
        EncodingStyle style,
        SaltedCrypto crypto,
        Action<string>? onDelta = null)
    {
        byte[] saltBytes = SaltedCrypto.RandomBytes(2);
        ushort salt16 = BinaryPrimitives.ReadUInt16BigEndian(saltBytes);
        byte[] tailSeed16 = SaltedCrypto.RandomBytes(16);
        return EncryptSpokenDeterministic(plaintext, passphrase, style, salt16, tailSeed16, crypto, onDelta);
    }

    public static string EncryptSpokenDeterministic(
        string plaintext,
        string passphrase,
        EncodingStyle style,
        ushort salt16,
        byte[] tailSeed16,
        SaltedCrypto crypto,
        Action<string>? onDelta = null)
    {
        if (string.IsNullOrEmpty(plaintext))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);
        if (tailSeed16.Length != 16)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);

        LexiconAsset asset = GetAsset()
            ?? throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding, "未找到自然口语词库资产 whisper_spoken_v2.bin");

        int persona = (style.PersonaTokenId() >= PersonaLife && style.PersonaTokenId() <= PersonaBro)
            ? style.PersonaTokenId() : PersonaLife;
        byte[] masterKey = crypto.DerivedMasterKey(passphrase);
        byte[] macKey = DeriveSivMacKey(masterKey);

        byte salt6 = (byte)(salt16 & 0x3F);
        byte[] compBits = CompressBits(plaintext, asset);
        ushort siv14 = ComputeSiv14(macKey, persona, salt6, Encoding.UTF8.GetBytes(plaintext));
        byte maskedSalt6 = (byte)(salt6 ^ (siv14 & 0x3F));

        byte[] ksBits = KeystreamBits(masterKey, salt6, siv14, compBits.Length);
        var pktList = new List<byte>(20 + compBits.Length);
        AppendBits(pktList, siv14, 14);
        AppendBits(pktList, maskedSalt6, 6);
        for (int i = 0; i < compBits.Length; i++)
        {
            pktList.Add((byte)(compBits[i] ^ ksBits[i]));
        }
        byte[] bits = pktList.ToArray();

        byte[] padSeed = new byte[20];
        Buffer.BlockCopy(tailSeed16, 0, padSeed, 0, 16);
        padSeed[16] = (byte)(persona & 0xFF);
        padSeed[17] = (byte)((siv14 >> 8) & 0xFF);
        padSeed[18] = (byte)(siv14 & 0xFF);
        padSeed[19] = maskedSalt6;
        byte[] padHash = SHA256.HashData(padSeed);
        var padBits = new byte[256];
        for (int i = 0; i < 32; i++)
        {
            for (int shift = 7; shift >= 0; shift--)
            {
                padBits[i * 8 + (7 - shift)] = (byte)((padHash[i] >> shift) & 1);
            }
        }

        int pos = 0;
        int ppos = 0;
        int Take(int k)
        {
            int v = 0;
            for (int i = 0; i < k; i++)
            {
                byte bit = pos < bits.Length ? bits[pos++] : padBits[(ppos++) % padBits.Length];
                v = (v << 1) | bit;
            }
            return v;
        }

        int sMask = PersonaSlot0Mask(persona);
        int eMask = PersonaEvalMask(persona);
        int bXor = PersonaBucketXor(persona);
        var result = new StringBuilder((bits.Length / 3) + 16);
        int clauseCount = 0;

        while (pos < bits.Length)
        {
            var delta = new StringBuilder(10);
            if (clauseCount > 0)
            {
                int sepBit = Take(1);
                delta.Append(sepBit == 0 ? '，' : ' ');
                if (pos >= bits.Length)
                {
                    int ie = Take(7) ^ eMask;
                    delta.Append(asset.Evals[0][ie]);
                    string ds = delta.ToString();
                    result.Append(ds);
                    onDelta?.Invoke(ds);
                    break;
                }
            }

            int rem = bits.Length - pos;
            if (rem <= 7)
            {
                delta.Append(asset.Evals[0][Take(7) ^ eMask]);
            }
            else if (rem <= 15)
            {
                int i0 = Take(8) ^ sMask;
                int ie = Take(7) ^ eMask;
                delta.Append(asset.Slot0[i0]).Append(asset.Evals[0][ie]);
            }
            else if (rem <= 25)
            {
                int i0 = Take(8) ^ sMask;
                int bIdx = Take(3) ^ bXor;
                int iv = Take(7);
                int inoun = Take(7);
                delta.Append(asset.Slot0[i0]).Append(asset.Verbs[bIdx][iv]).Append(asset.Nouns[bIdx][inoun]);
            }
            else
            {
                int i0 = Take(8) ^ sMask;
                int bIdx = Take(3) ^ bXor;
                int iv = Take(7);
                int inoun = Take(7);
                int ie = Take(7) ^ eMask;
                delta.Append(asset.Slot0[i0]).Append(asset.Verbs[bIdx][iv]).Append(asset.Nouns[bIdx][inoun]).Append(asset.Evals[bIdx][ie]);
            }

            string deltaStr = delta.ToString();
            result.Append(deltaStr);
            onDelta?.Invoke(deltaStr);
            clauseCount++;
        }

        return result.ToString();
    }

    // ---- Decrypt ----

    private static byte[]? ExtractBitsFromSpoken(string spokenText, int persona, LexiconAsset asset)
    {
        if (spokenText.Length < 6) return null;

        var parts = new List<string>();
        var sepBits = new List<byte>();
        var cur = new StringBuilder(8);

        foreach (char ch in spokenText)
        {
            if (ch == '，')
            {
                if (cur.Length == 0) return null;
                parts.Add(cur.ToString());
                cur.Clear();
                sepBits.Add(0);
            }
            else if (ch == ' ')
            {
                if (cur.Length == 0) return null;
                parts.Add(cur.ToString());
                cur.Clear();
                sepBits.Add(1);
            }
            else
            {
                cur.Append(ch);
            }
        }
        if (cur.Length == 0) return null;
        parts.Add(cur.ToString());

        int sMask = PersonaSlot0Mask(persona);
        int eMask = PersonaEvalMask(persona);
        int bXor = PersonaBucketXor(persona);
        var bits = new List<byte>(spokenText.Length * 4 + 16);

        for (int idx = 0; idx < parts.Count; idx++)
        {
            if (idx > 0) bits.Add(sepBits[idx - 1]);
            string part = parts[idx];
            int len = part.Length;
            if (len == 2)
            {
                if (!asset.EvalMaps[0].TryGetValue(part, out int rawE)) return null;
                AppendBits(bits, (ulong)(rawE ^ eMask), 7);
            }
            else if (len == 4)
            {
                if (!asset.Slot0Map.TryGetValue(part[..2], out int raw0) ||
                    !asset.EvalMaps[0].TryGetValue(part[2..4], out int rawE)) return null;
                AppendBits(bits, (ulong)(raw0 ^ sMask), 8);
                AppendBits(bits, (ulong)(rawE ^ eMask), 7);
            }
            else if (len == 6)
            {
                if (!asset.Slot0Map.TryGetValue(part[..2], out int raw0) ||
                    !asset.NounGlobalMap.TryGetValue(part[4..6], out var nh) ||
                    !asset.VerbMaps[nh.Bucket].TryGetValue(part[2..4], out int iv)) return null;
                AppendBits(bits, (ulong)(raw0 ^ sMask), 8);
                AppendBits(bits, (ulong)(nh.Bucket ^ bXor), 3);
                AppendBits(bits, (ulong)iv, 7);
                AppendBits(bits, (ulong)nh.Index, 7);
            }
            else if (len == 8)
            {
                if (!asset.Slot0Map.TryGetValue(part[..2], out int raw0) ||
                    !asset.NounGlobalMap.TryGetValue(part[4..6], out var nh) ||
                    !asset.VerbMaps[nh.Bucket].TryGetValue(part[2..4], out int iv) ||
                    !asset.EvalMaps[nh.Bucket].TryGetValue(part[6..8], out int rawE)) return null;
                AppendBits(bits, (ulong)(raw0 ^ sMask), 8);
                AppendBits(bits, (ulong)(nh.Bucket ^ bXor), 3);
                AppendBits(bits, (ulong)iv, 7);
                AppendBits(bits, (ulong)nh.Index, 7);
                AppendBits(bits, (ulong)(rawE ^ eMask), 7);
            }
            else
            {
                return null;
            }
        }

        return bits.Count >= 27 ? bits.ToArray() : null;
    }

    public readonly record struct SpokenDecryptHit(string Plaintext, PassphraseProfile Profile);

    public static SpokenDecryptHit? TryDecryptSpokenMultiCore(
        string spokenText,
        IReadOnlyList<PassphraseProfile> orderedProfiles,
        SaltedCrypto crypto,
        Action<string, PassphraseProfile>? onDelta = null)
    {
        LexiconAsset? asset = GetAsset();
        if (asset is null || orderedProfiles.Count == 0 || string.IsNullOrEmpty(spokenText))
            return null;

        var orderedPersonas = new List<int>(3);
        int prefPersona = orderedProfiles[0].EncodingStyle.PersonaTokenId();
        if (prefPersona >= PersonaLife && prefPersona <= PersonaBro)
        {
            orderedPersonas.Add(prefPersona);
        }
        foreach (int p in AllPersonas)
        {
            if (!orderedPersonas.Contains(p)) orderedPersonas.Add(p);
        }

        foreach (int persona in orderedPersonas)
        {
            byte[]? extractedBits = ExtractBitsFromSpoken(spokenText, persona, asset);
            if (extractedBits is null) continue;

            ushort siv14 = 0;
            for (int i = 0; i < 14; i++) siv14 = (ushort)((siv14 << 1) | extractedBits[i]);
            byte maskedSalt6 = 0;
            for (int i = 14; i < 20; i++) maskedSalt6 = (byte)((maskedSalt6 << 1) | extractedBits[i]);
            byte salt6 = (byte)(maskedSalt6 ^ (siv14 & 0x3F));

            int ctLen = extractedBits.Length - 20;
            var decBits = new byte[ctLen];

            foreach (PassphraseProfile profile in orderedProfiles)
            {
                byte[] masterKey;
                try { masterKey = crypto.DerivedMasterKey(profile.Passphrase); }
                catch { continue; }

                byte[] ksBits = KeystreamBits(masterKey, salt6, siv14, ctLen);
                for (int i = 0; i < ctLen; i++)
                {
                    decBits[i] = (byte)(extractedBits[20 + i] ^ ksBits[i]);
                }

                string? plain = DecompressBits(decBits, asset);
                if (string.IsNullOrEmpty(plain)) continue;

                byte[] macKey = DeriveSivMacKey(masterKey);
                ushort expectedSiv = ComputeSiv14(macKey, persona, salt6, Encoding.UTF8.GetBytes(plain));
                if (expectedSiv == siv14)
                {
                    onDelta?.Invoke(plain, profile);
                    return new SpokenDecryptHit(plain, profile);
                }
            }
        }
        return null;
    }

    // ---- Cryptographic Primitives (HKDF-SHA256 + HMAC-SHA256-14 + RFC 8439 ChaCha20) ----

    private static byte[] DeriveSivMacKey(byte[] masterKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, SivMacSalt, SivMacInfo);

    private static ushort ComputeSiv14(byte[] macKey, int personaToken, byte salt6, byte[] plaintextUtf8)
    {
        using var hmac = new HMACSHA256(macKey);
        byte[] buf = new byte[2 + plaintextUtf8.Length];
        buf[0] = (byte)(personaToken & 0xFF);
        buf[1] = salt6;
        Buffer.BlockCopy(plaintextUtf8, 0, buf, 2, plaintextUtf8.Length);
        byte[] full = hmac.ComputeHash(buf);
        ushort raw16 = BinaryPrimitives.ReadUInt16BigEndian(full.AsSpan(0, 2));
        return (ushort)(raw16 & 0x3FFF);
    }

    private static byte[] KeystreamBits(byte[] masterKey, byte salt6, ushort siv14, int bitCount)
    {
        int byteLen = (bitCount + 7) / 8;
        byte[] hkdfSalt = { salt6, (byte)((siv14 >> 8) & 0xFF), (byte)(siv14 & 0xFF) };
        byte[] derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 44, hkdfSalt, SivEncInfo);
        byte[] encKey = derived[..32];
        byte[] nonce = derived[32..44];
        byte[] zeros = new byte[byteLen];
        byte[] ksBytes = new byte[byteLen];
        byte[] dummyTag = new byte[16];
        using var aead = new ChaCha20Poly1305(encKey);
        aead.Encrypt(nonce, zeros, ksBytes, dummyTag);

        var bits = new byte[bitCount];
        int bi = 0;
        for (int i = 0; i < ksBytes.Length && bi < bitCount; i++)
        {
            byte b = ksBytes[i];
            for (int shift = 7; shift >= 0 && bi < bitCount; shift--)
            {
                bits[bi++] = (byte)((b >> shift) & 1);
            }
        }
        return bits;
    }
}
