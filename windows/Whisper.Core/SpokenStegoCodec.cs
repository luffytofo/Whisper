using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Whisper.Core;

/// <summary>
/// Whisper v2.3 Single-Topic Coherent Colloquial Steganography (<c>WSP4</c>).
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

        public readonly string[] Lead;
        public readonly string[] Deg;
        public readonly string[] Part;
        public readonly string[] Conn3;
        public readonly string[] CloseLead;
        public readonly string[] CloseAct;

        public readonly string[][] V1;
        public readonly string[][] Item1;
        public readonly string[][] C2;
        public readonly string[][] Eval1;
        public readonly string[][] V3;
        public readonly string[][] Item2;

        public readonly Dictionary<string, int> LeadMap;
        public readonly Dictionary<string, int> DegMap;
        public readonly Dictionary<string, int> PartMap;
        public readonly Dictionary<string, int> Conn3Map;
        public readonly Dictionary<string, int> CloseLeadMap;
        public readonly Dictionary<string, int> CloseActMap;

        public readonly Dictionary<string, int>[] V1Maps;
        public readonly Dictionary<string, (int Scenario, int Index)> Item1GlobalMap;
        public readonly Dictionary<string, int>[] C2Maps;
        public readonly Dictionary<string, int>[] Eval1Maps;
        public readonly Dictionary<string, int>[] V3Maps;
        public readonly Dictionary<string, int>[] Item2Maps;

        private static Dictionary<string, int> MakeMap(string[] arr)
        {
            var m = new Dictionary<string, int>(arr.Length, StringComparer.Ordinal);
            for (int i = 0; i < arr.Length; i++) m[arr[i]] = i;
            return m;
        }

        private LexiconAsset(
            string[] t0, string[] t1, Rune[] top64, Rune[] t2, Rune[] t3,
            string[] lead, string[] deg, string[] part, string[] conn3, string[] closeLead, string[] closeAct,
            string[][] v1, string[][] item1, string[][] c2, string[][] eval1, string[][] v3, string[][] item2)
        {
            T0 = t0; T1 = t1; Top64 = top64; T2 = t2; T3 = t3;
            Lead = lead; Deg = deg; Part = part; Conn3 = conn3; CloseLead = closeLead; CloseAct = closeAct;
            V1 = v1; Item1 = item1; C2 = c2; Eval1 = eval1; V3 = v3; Item2 = item2;

            T0Map = MakeMap(t0);
            T1Map = MakeMap(t1);
            Top64Map = new Dictionary<int, int>(64);
            for (int i = 0; i < top64.Length; i++) Top64Map[top64[i].Value] = i;
            T2Map = new Dictionary<int, int>(512);
            for (int i = 0; i < t2.Length; i++) T2Map[t2[i].Value] = i;
            T3Map = new Dictionary<int, int>(4096);
            for (int i = 0; i < t3.Length; i++) T3Map[t3[i].Value] = i;

            LeadMap = MakeMap(lead);
            DegMap = MakeMap(deg);
            PartMap = MakeMap(part);
            Conn3Map = MakeMap(conn3);
            CloseLeadMap = MakeMap(closeLead);
            CloseActMap = MakeMap(closeAct);

            V1Maps = new Dictionary<string, int>[8];
            C2Maps = new Dictionary<string, int>[8];
            Eval1Maps = new Dictionary<string, int>[8];
            V3Maps = new Dictionary<string, int>[8];
            Item2Maps = new Dictionary<string, int>[8];
            Item1GlobalMap = new Dictionary<string, (int, int)>(1024, StringComparer.Ordinal);
            for (int s = 0; s < 8; s++)
            {
                V1Maps[s] = MakeMap(v1[s]);
                C2Maps[s] = MakeMap(c2[s]);
                Eval1Maps[s] = MakeMap(eval1[s]);
                V3Maps[s] = MakeMap(v3[s]);
                Item2Maps[s] = MakeMap(item2[s]);
                for (int i = 0; i < item1[s].Length; i++) Item1GlobalMap[item1[s][i]] = (s, i);
            }
        }

        public static LexiconAsset? Load(byte[] bytes)
        {
            if (bytes.Length < 28) return null;
            if (bytes[0] != 0x57 || bytes[1] != 0x53 || bytes[2] != 0x50 || bytes[3] != 0x34) return null;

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
            int leadCount = ReadU32();
            if (version != 4 || t0Count != 128 || t1Count != 2048 || top64Count != 64 ||
                t2Count != 512 || leadCount != 128)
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
            string[]? lead = ReadStrList(leadCount);
            string[]? deg = ReadStrList(8);
            string[]? part = ReadStrList(8);
            string[]? conn3 = ReadStrList(16);
            string[]? closeLead = ReadStrList(32);
            string[]? closeAct = ReadStrList(64);
            if (t0 is null || t1 is null || top64Strs is null || t2Strs is null ||
                lead is null || deg is null || part is null || conn3 is null || closeLead is null || closeAct is null)
            {
                return null;
            }

            var v1 = new string[8][];
            var item1 = new string[8][];
            var c2 = new string[8][];
            var eval1 = new string[8][];
            var v3 = new string[8][];
            var item2 = new string[8][];
            for (int s = 0; s < 8; s++)
            {
                string[]? sv1 = ReadStrList(32);
                string[]? si1 = ReadStrList(128);
                string[]? sc2 = ReadStrList(16);
                string[]? se1 = ReadStrList(64);
                string[]? sv3 = ReadStrList(32);
                string[]? si2 = ReadStrList(64);
                if (sv1 is null || si1 is null || sc2 is null || se1 is null || sv3 is null || si2 is null) return null;
                v1[s] = sv1; item1[s] = si1; c2[s] = sc2; eval1[s] = se1; v3[s] = sv3; item2[s] = si2;
            }

            var top64 = new Rune[64];
            for (int i = 0; i < 64; i++) top64[i] = Rune.GetRuneAt(top64Strs[i], 0);
            var t2 = new Rune[512];
            for (int i = 0; i < 512; i++) t2[i] = Rune.GetRuneAt(t2Strs[i], 0);
            Rune[] t3 = HanziCodec.Vocabulary;
            if (t3.Length != 4096) return null;

            return new LexiconAsset(t0, t1, top64, t2, t3, lead, deg, part, conn3, closeLead, closeAct, v1, item1, c2, eval1, v3, item2);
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

    private static int PersonaLeadMask(int persona) => persona switch
    {
        PersonaTech => 0x2A,
        PersonaBro => 0x55,
        _ => 0x00
    };

    private static int PersonaEvalMask(int persona) => persona switch
    {
        PersonaTech => 0x15,
        PersonaBro => 0x2A,
        _ => 0x00
    };

    private static int PersonaScenarioXor(int persona) => persona switch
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

        int lMask = PersonaLeadMask(persona);
        int eMask = PersonaEvalMask(persona);
        int sXor = PersonaScenarioXor(persona);
        var result = new StringBuilder((bits.Length / 2) + 16);
        int paraIdx = 0;

        void EmitDelta(string d)
        {
            result.Append(d);
            onDelta?.Invoke(d);
        }

        while (pos < bits.Length)
        {
            string leadSep = "";
            if (paraIdx > 0)
            {
                int sep = Take(1);
                leadSep = sep == 0 ? "。" : "，";
                if (pos >= bits.Length || (bits.Length - pos) <= 14)
                {
                    int cl = Take(5);
                    int ca = Take(6) ^ eMask;
                    int pt = Take(3);
                    EmitDelta(leadSep + asset.CloseLead[cl] + asset.CloseAct[ca] + asset.Part[pt]);
                    break;
                }
            }

            // Beat 1 (6 chars = 22 bits): LEAD(7) + SCENARIO(3) + V1(5) + ITEM1(7)
            int li = Take(7) ^ lMask;
            int si = Take(3) ^ sXor;
            int v1i = Take(5);
            int it1i = Take(7);
            EmitDelta(leadSep + asset.Lead[li] + asset.V1[si][v1i] + asset.Item1[si][it1i]);

            if (pos >= bits.Length) break;
            // Beat 2 (6 chars = 16 bits + 1b sep)
            string sep2 = Take(1) == 0 ? "，" : " ";
            int c2i = Take(4);
            int di = Take(3);
            int e1i = Take(6) ^ eMask;
            int p1i = Take(3);
            EmitDelta(sep2 + asset.C2[si][c2i] + asset.Deg[di] + asset.Eval1[si][e1i] + asset.Part[p1i]);

            if (pos >= bits.Length) break;
            int rem3 = bits.Length - pos;
            string sep3 = Take(1) == 0 ? "，" : " ";
            if (rem3 <= 15)
            {
                int cl = Take(5);
                int ca = Take(6) ^ eMask;
                int pt = Take(3);
                EmitDelta(sep3 + asset.CloseLead[cl] + asset.CloseAct[ca] + asset.Part[pt]);
                break;
            }

            // Beat 3 (6 chars = 15 bits): CONN3(4) + V3(5) + ITEM2(6)
            int c3i = Take(4);
            int v3i = Take(5);
            int it2i = Take(6);
            EmitDelta(sep3 + asset.Conn3[c3i] + asset.V3[si][v3i] + asset.Item2[si][it2i]);

            if (pos >= bits.Length) break;
            // Beat 4 (5 chars = 14 bits + 1b sep)
            string sep4 = Take(1) == 0 ? "，" : " ";
            int cl4 = Take(5);
            int ca4 = Take(6) ^ eMask;
            int pt4 = Take(3);
            EmitDelta(sep4 + asset.CloseLead[cl4] + asset.CloseAct[ca4] + asset.Part[pt4]);
            paraIdx++;
        }

        return result.ToString();
    }

    // ---- Decrypt ----

    private static byte[]? ExtractBitsFromSpoken(string spokenText, int persona, LexiconAsset asset)
    {
        if (spokenText.Length < 6) return null;

        var clauses = new List<string>();
        var seps = new List<char>();
        var cur = new StringBuilder(8);

        foreach (char ch in spokenText)
        {
            if (ch == '，' || ch == ' ' || ch == '。')
            {
                if (cur.Length == 0) return null;
                clauses.Add(cur.ToString());
                cur.Clear();
                seps.Add(ch);
            }
            else
            {
                cur.Append(ch);
            }
        }
        if (cur.Length == 0) return null;
        clauses.Add(cur.ToString());

        int lMask = PersonaLeadMask(persona);
        int eMask = PersonaEvalMask(persona);
        int sXor = PersonaScenarioXor(persona);
        var bits = new List<byte>(spokenText.Length * 4 + 16);

        int idx = 0;
        int paraIdx = 0;
        while (idx < clauses.Count)
        {
            if (paraIdx > 0)
            {
                char s = seps[idx - 1];
                if (s == '。') bits.Add(0);
                else if (s == '，') bits.Add(1);
                else return null;
            }

            string c1 = clauses[idx];
            if (c1.Length == 5 && paraIdx > 0)
            {
                if (!asset.CloseLeadMap.TryGetValue(c1[..2], out int cl) ||
                    !asset.CloseActMap.TryGetValue(c1[2..4], out int ca) ||
                    !asset.PartMap.TryGetValue(c1[4..5], out int pt)) return null;
                AppendBits(bits, (ulong)cl, 5);
                AppendBits(bits, (ulong)(ca ^ eMask), 6);
                AppendBits(bits, (ulong)pt, 3);
                idx++;
                break;
            }

            // Beat 1 (6 chars)
            if (c1.Length != 6 ||
                !asset.LeadMap.TryGetValue(c1[..2], out int li) ||
                !asset.Item1GlobalMap.TryGetValue(c1[4..6], out var hit) ||
                !asset.V1Maps[hit.Scenario].TryGetValue(c1[2..4], out int v1i)) return null;
            int si = hit.Scenario;
            AppendBits(bits, (ulong)(li ^ lMask), 7);
            AppendBits(bits, (ulong)(si ^ sXor), 3);
            AppendBits(bits, (ulong)v1i, 5);
            AppendBits(bits, (ulong)hit.Index, 7);
            idx++;
            if (idx >= clauses.Count) break;

            // Beat 2 (6 chars)
            char sep2 = seps[idx - 1];
            if (sep2 != '，' && sep2 != ' ') return null;
            bits.Add((byte)(sep2 == '，' ? 0 : 1));
            string c2 = clauses[idx];
            if (c2.Length != 6 ||
                !asset.C2Maps[si].TryGetValue(c2[..2], out int c2i) ||
                !asset.DegMap.TryGetValue(c2[2..3], out int di) ||
                !asset.Eval1Maps[si].TryGetValue(c2[3..5], out int e1i) ||
                !asset.PartMap.TryGetValue(c2[5..6], out int p1i)) return null;
            AppendBits(bits, (ulong)c2i, 4);
            AppendBits(bits, (ulong)di, 3);
            AppendBits(bits, (ulong)(e1i ^ eMask), 6);
            AppendBits(bits, (ulong)p1i, 3);
            idx++;
            if (idx >= clauses.Count) break;

            // Next: Beat 4 (5 chars) OR Beat 3 (6 chars)
            char sep3 = seps[idx - 1];
            if (sep3 != '，' && sep3 != ' ') return null;
            bits.Add((byte)(sep3 == '，' ? 0 : 1));
            string c3 = clauses[idx];
            if (c3.Length == 5)
            {
                if (!asset.CloseLeadMap.TryGetValue(c3[..2], out int cl) ||
                    !asset.CloseActMap.TryGetValue(c3[2..4], out int ca) ||
                    !asset.PartMap.TryGetValue(c3[4..5], out int pt)) return null;
                AppendBits(bits, (ulong)cl, 5);
                AppendBits(bits, (ulong)(ca ^ eMask), 6);
                AppendBits(bits, (ulong)pt, 3);
                idx++;
                break;
            }
            if (c3.Length != 6 ||
                !asset.Conn3Map.TryGetValue(c3[..2], out int c3i) ||
                !asset.V3Maps[si].TryGetValue(c3[2..4], out int v3i) ||
                !asset.Item2Maps[si].TryGetValue(c3[4..6], out int it2i)) return null;
            AppendBits(bits, (ulong)c3i, 4);
            AppendBits(bits, (ulong)v3i, 5);
            AppendBits(bits, (ulong)it2i, 6);
            idx++;
            if (idx >= clauses.Count) break;

            // Beat 4 (5 chars)
            char sep4 = seps[idx - 1];
            if (sep4 != '，' && sep4 != ' ') return null;
            bits.Add((byte)(sep4 == '，' ? 0 : 1));
            string c4 = clauses[idx];
            if (c4.Length != 5 ||
                !asset.CloseLeadMap.TryGetValue(c4[..2], out int cl4) ||
                !asset.CloseActMap.TryGetValue(c4[2..4], out int ca4) ||
                !asset.PartMap.TryGetValue(c4[4..5], out int pt4)) return null;
            AppendBits(bits, (ulong)cl4, 5);
            AppendBits(bits, (ulong)(ca4 ^ eMask), 6);
            AppendBits(bits, (ulong)pt4, 3);
            idx++;
            paraIdx++;
        }

        return idx == clauses.Count && bits.Count >= 27 ? bits.ToArray() : null;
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
