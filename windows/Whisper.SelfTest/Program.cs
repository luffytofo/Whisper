using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Whisper.Core;

namespace Whisper.SelfTest;

internal sealed class VectorFile
{
    [JsonPropertyName("protocolVersion")]
    public string ProtocolVersion { get; set; } = "";

    [JsonPropertyName("vectors")]
    public List<VectorEntry> Vectors { get; set; } = new();
}

internal sealed class VectorEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("passphrase")]
    public string Passphrase { get; set; } = "";

    [JsonPropertyName("nonceHex")]
    public string NonceHex { get; set; } = "";

    [JsonPropertyName("paddingHex")]
    public string PaddingHex { get; set; } = "";

    [JsonPropertyName("plaintext")]
    public string Plaintext { get; set; } = "";

    [JsonPropertyName("masterKeyHex")]
    public string MasterKeyHex { get; set; } = "";

    [JsonPropertyName("messageKeyHex")]
    public string MessageKeyHex { get; set; } = "";

    [JsonPropertyName("ciphertextAndTagHex")]
    public string CiphertextAndTagHex { get; set; } = "";

    [JsonPropertyName("hanziWithDot")]
    public string HanziWithDot { get; set; } = "";

    [JsonPropertyName("hanziNoDot")]
    public string HanziNoDot { get; set; } = "";

    [JsonPropertyName("mojibake")]
    public string Mojibake { get; set; } = "";

    [JsonPropertyName("techToken")]
    public string TechToken { get; set; } = "";

    [JsonPropertyName("emoji")]
    public string Emoji { get; set; } = "";

    [JsonPropertyName("spokenSalt16Hex")]
    public string SpokenSalt16Hex { get; set; } = "";

    [JsonPropertyName("spokenTailSeedHex")]
    public string SpokenTailSeedHex { get; set; } = "";

    [JsonPropertyName("spokenLife")]
    public string SpokenLife { get; set; } = "";

    [JsonPropertyName("spokenTech")]
    public string SpokenTech { get; set; } = "";

    [JsonPropertyName("spokenBro")]
    public string SpokenBro { get; set; } = "";
}

internal static class Program
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            Console.Error.WriteLine($"❌ ASSERTION FAILED: {message}");
            Environment.Exit(1);
        }
    }

    private static string FindRepoRoot()
    {
        string? dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir, "spec", "test_vectors.json")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir, "spec", "test_vectors.json")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate spec/test_vectors.json");
    }

    private static string ToHex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    private static byte[] FromHex(string hex) => Convert.FromHexString(hex);

    public static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string repoRoot = FindRepoRoot();

        // 1. RFC 9106 Section 5.3 official Argon2id vector
        Console.WriteLine("🔎 [1/9] Verifying RFC 9106 Section 5.3 Argon2id Official Test Vector...");
        {
            byte[] pwd = Enumerable.Repeat((byte)0x01, 32).ToArray();
            byte[] salt = Enumerable.Repeat((byte)0x02, 16).ToArray();
            byte[] secret = Enumerable.Repeat((byte)0x03, 8).ToArray();
            byte[] ad = Enumerable.Repeat((byte)0x04, 12).ToArray();

            byte[] tag = Argon2id.Hash(pwd, salt, secret, ad, iterations: 3, memoryKiB: 32, parallelism: 4, outputLength: 32);
            string expectedHex = "0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659";
            string actualHex = ToHex(tag);
            Require(actualHex == expectedHex, $"RFC 9106 Argon2id mismatch: got {actualHex}, expected {expectedHex}");
            Console.WriteLine("  ✅ RFC 9106 Section 5.3 Argon2id vector matched bit-for-bit!");
        }

        // 2. RFC 8439 Section 2.8.2 ChaCha20-Poly1305 official test vector
        Console.WriteLine("🔎 [2/9] Verifying RFC 8439 Section 2.8.2 ChaCha20-Poly1305 AEAD Vector...");
        {
            byte[] key = FromHex("808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f");
            byte[] nonce = FromHex("070000004041424344454647");
            byte[] aad = FromHex("50515253c0c1c2c3c4c5c6c7");
            byte[] pt = Encoding.ASCII.GetBytes("Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.");
            var (ct, tag) = ChaCha20Poly1305Engine.Seal(key, nonce, pt, aad);
            Require(ToHex(ct) == "d31a8d34648e60db7b86afbc53ef7ec2a4aded51296e08fea9e2b5a736ee62d63dbea45e8ca9671282fafb69da92728b1a71de0a9e060b2905d6a5b67ecd3b3692ddbd7f2d778b8c9803aee328091b58fab324e4fad675945585808b4831d7bc3ff4def08e4b7a9de576d26586cec64b6116",
                "RFC 8439 ciphertext mismatch");
            Require(ToHex(tag) == "1ae10b594f09e26a7e902ecbd0600691", "RFC 8439 tag mismatch");
            byte[] opened = ChaCha20Poly1305Engine.Open(key, nonce, ct, tag, aad);
            Require(opened.AsSpan().SequenceEqual(pt), "RFC 8439 open round-trip mismatch");
            Console.WriteLine("  ✅ RFC 8439 ChaCha20-Poly1305 matched bit-for-bit!");
        }

        // 3. Frozen 4096-Hanzi vocabulary parity
        Console.WriteLine("🔎 [3/9] Verifying Frozen 4096-Hanzi Vocabulary & spec/vocabulary_4096.txt...");
        {
            Require(HanziCodec.Vocabulary.Length == 4096, $"Expected 4096 vocab runes, got {HanziCodec.Vocabulary.Length}");
            Require(HanziCodec.Vocabulary.Select(r => r.Value).Distinct().Count() == 4096, "Duplicate characters in Hanzi vocabulary");
            foreach (Rune r in HanziCodec.Vocabulary)
            {
                Require(!HanziCodec.ExcludedRadicals.Contains(r.Value), $"Radical leaked into vocab: {r}");
                Require(!HanziCodec.ExcludedUnpleasant.Contains(r.Value), $"Unpleasant char leaked into vocab: {r}");
            }
            string specVocab = File.ReadAllText(Path.Combine(repoRoot, "spec", "vocabulary_4096.txt"), Encoding.UTF8).Trim();
            Require(specVocab == HanziCodec.FrozenVocabularyString, "HanziCodec.FrozenVocabularyString diverged from spec/vocabulary_4096.txt");

            Require(DisguiseCodec.MojibakeVocabulary.Length == 4096, $"Expected 4096 mojibake runes, got {DisguiseCodec.MojibakeVocabulary.Length}");
            Require(DisguiseCodec.MojibakeVocabulary.Select(r => r.Value).Distinct().Count() == 4096, "Duplicate runes in Mojibake-4096 vocabulary");
            string specMojibake = File.ReadAllText(Path.Combine(repoRoot, "spec", "mojibake_4096.txt"), Encoding.UTF8).Trim();
            Require(specMojibake == DisguiseCodec.FrozenMojibake4096String, "DisguiseCodec.FrozenMojibake4096String diverged from spec/mojibake_4096.txt");
            var hanziRuneSet = HanziCodec.Vocabulary.Select(r => r.Value).ToHashSet();
            foreach (Rune r in DisguiseCodec.MojibakeVocabulary)
            {
                Require(!hanziRuneSet.Contains(r.Value), $"Mojibake vocab overlaps vocabulary_4096: {r}");
            }

            Require(DisguiseCodec.EmojiVocabulary.Length == 256, $"Expected 256 emoji runes, got {DisguiseCodec.EmojiVocabulary.Length}");
            Require(DisguiseCodec.EmojiVocabulary.Select(r => r.Value).Distinct().Count() == 256, "Duplicate runes in Emoji-256 vocabulary");
            string specEmoji = File.ReadAllText(Path.Combine(repoRoot, "spec", "emoji_256.txt"), Encoding.UTF8).Trim();
            Require(specEmoji == DisguiseCodec.FrozenEmoji256String, "DisguiseCodec.FrozenEmoji256String diverged from spec/emoji_256.txt");
            Console.WriteLine("  ✅ 4,096 Hanzi & 256 Emoji vocabularies verified bit-for-bit against spec/!");
        }

        // 4. CompactTextCodec & Raw DEFLATE round-trip
        Console.WriteLine("🔎 [4/9] Verifying Cross-Platform CompactTextCodec & Raw DEFLATE...");
        {
            string[] codecSamples =
            {
                "好",
                "今晚老地方见，别迟到！",
                "Hello Whisper! 12345 @#$% —— 「测试」😀🎉🚀",
                "@张三\u2005今晚 20:30 老地方见",
                string.Concat(Enumerable.Repeat("这是一段较长的中文加密测试文本，用于验证跨平台RawDEFLATE压缩与解压的比特级一致性。", 6))
            };
            foreach (string s in codecSamples)
            {
                byte[] packed = CompactTextCodec.EncodeCompactCJK(s);
                string unpacked = CompactTextCodec.DecodeCompactCJK(packed);
                Require(unpacked == s, $"CompactCJK round-trip failed for: {s}");

                var (optData, isComp) = CompactTextCodec.EncodeOptimal(s);
                string decoded = CompactTextCodec.Decode(optData, isComp);
                Require(decoded == s, $"EncodeOptimal round-trip failed for: {s}");
            }
            Console.WriteLine("  ✅ CompactCJK + Raw DEFLATE verified!");
        }

        // 5. WhisperEngine round-trip + padding + stealth no-dot + 140-bit key
        Console.WriteLine("🔎 [5/9] Verifying Argon2id + ChaCha20-Poly1305 + 8B Padding + Stealth No-Dot + 140-bit Key...");
        var engine = new WhisperEngine();
        {
            string highEntropyKey = PassphraseProfile.GenerateHighEntropyKey();
            Require(highEntropyKey.StartsWith("wsp-") && highEntropyKey.Length == 35, $"Unexpected key format: {highEntropyKey}");

            string c1 = engine.Encrypt("好", highEntropyKey, hideDotPrefix: false);
            string c2 = engine.Encrypt("好", highEntropyKey, hideDotPrefix: false);
            Require(c1 != c2, "Salted encryption should produce randomized outputs");
            Require(c1.Length == c2.Length && c1.StartsWith("·"), "Standard ciphertext prefix/length check failed");

            string c3 = engine.Encrypt("不同意", highEntropyKey, hideDotPrefix: false);
            Require(c1.Length == c3.Length, $"8B block padding should hide 1-char vs 3-char reply lengths ({c1.Length} vs {c3.Length})");
            Require(engine.Decrypt(c1, highEntropyKey) == "好", "Decrypt '好' failed");
            Require(engine.Decrypt(c3, highEntropyKey) == "不同意", "Decrypt '不同意' failed");

            string stealth = engine.Encrypt("今晚老地方见，别迟到！", highEntropyKey, hideDotPrefix: true);
            Require(!stealth.StartsWith("·") && DisguiseCodec.Analyze(stealth).Kind == DisguiseAnalysisKind.ImplicitCandidate,
                "Stealth cipher should omit leading dot");
            Require(engine.Decrypt(stealth, highEntropyKey) == "今晚老地方见，别迟到！", "Stealth decryption failed");

            // All 5 disguise styles compactness & round-trip checks
            foreach (EncodingStyle style in EncodingStyleExtensions.AllStyles)
            {
                string disguised = engine.Encrypt("今晚老地方见，别迟到！", highEntropyKey, style);
                Require(engine.Decrypt(disguised, highEntropyKey) == "今晚老地方见，别迟到！", $"Decrypt failed for style {style}");
                SmartTransformResult smart = engine.SmartTransform(disguised, highEntropyKey, style);
                Require(smart.Kind == SmartTransformKind.Decrypted && smart.Value == "今晚老地方见，别迟到！", $"SmartTransform failed for style {style}");
            }

            string minPlain = "在";
            string mojMin = engine.Encrypt(minPlain, highEntropyKey, EncodingStyle.Mojibake);
            int mojMinRunes = mojMin.EnumerateRunes().Count();
            Require(mojMin.StartsWith("锘\uFFFD", StringComparison.Ordinal) && mojMin.Contains("锟斤拷", StringComparison.Ordinal) && mojMinRunes is >= 35 and <= 47,
                $"Minimal mojibake rune count out of range: {mojMinRunes}");
            Require(engine.Decrypt(mojMin[1..], highEntropyKey) == minPlain, "Forgiving mojibake decrypt without leading 锘 failed");
            if (mojMin.EndsWith('\uFFFD'))
            {
                Require(engine.Decrypt(mojMin[..^1], highEntropyKey) == minPlain, "Forgiving mojibake decrypt without trailing U+FFFD failed");
            }
            string tkMin = engine.Encrypt(minPlain, highEntropyKey, EncodingStyle.TechToken);
            Require(tkMin.StartsWith("tk_", StringComparison.Ordinal) && tkMin.Length == 53 && !tkMin.Contains('-'),
                $"Minimal techToken length mismatch: {tkMin.Length}");
            string emoMin = engine.Encrypt(minPlain, highEntropyKey, EncodingStyle.Emoji);
            Require(emoMin.EnumerateRunes().Count() == 36, "Minimal emoji count mismatch");

            // Legacy JSON migration (`hideDotPrefix` -> `EncodingStyle`)
            const string legacyTrueJson = "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"LegacyStealth\",\"passphrase\":\"abc\",\"hideDotPrefix\":true}";
            var legacyTrue = JsonSerializer.Deserialize<PassphraseProfile>(legacyTrueJson)!;
            Require(legacyTrue.EncodingStyle == EncodingStyle.HanziStealth && legacyTrue.HideDotPrefix, "Legacy hideDotPrefix=true migration failed");
            const string legacyFalseJson = "{\"id\":\"22222222-2222-2222-2222-222222222222\",\"name\":\"LegacyDot\",\"passphrase\":\"abc\",\"hideDotPrefix\":false}";
            var legacyFalse = JsonSerializer.Deserialize<PassphraseProfile>(legacyFalseJson)!;
            Require(legacyFalse.EncodingStyle == EncodingStyle.HanziDot && !legacyFalse.HideDotPrefix, "Legacy hideDotPrefix=false migration failed");
            Console.WriteLine("  ✅ 64 MiB Argon2id + ChaCha20-Poly1305 + 5 disguise styles verified!");
        }

        // 6. WeChat @mention preservation & email encryption
        Console.WriteLine("🔎 [6/9] Verifying WeChat @mention preservation (Standard & Stealth Modes)...");
        {
            string secretKey = "wsp-WECHATM-ENTION2-3456789-ABCDEFG";
            string msg1 = "@张三\u2005今晚 21:00 老地方见，别迟到！";
            string enc1 = engine.Encrypt(msg1, secretKey, hideDotPrefix: false);
            Require(enc1.StartsWith("@张三\u2005·"), $"Expected @张三\\u2005· prefix, got {enc1}");
            Require(engine.Decrypt(enc1, secretKey) == "今晚 21:00 老地方见，别迟到！", "WeChat leading mention decrypt display mismatch");

            string encStealth = engine.Encrypt(msg1, secretKey, hideDotPrefix: true);
            Require(encStealth.StartsWith("@张三\u2005") && !encStealth.Contains('·'), "Stealth @mention format mismatch");
            Require(engine.Decrypt(encStealth, secretKey) == "今晚 21:00 老地方见，别迟到！", "Stealth @mention decrypt mismatch");

            string msgInline = "记得叫上 @张三\u2005一起过来";
            string encInline = engine.Encrypt(msgInline, secretKey, hideDotPrefix: false);
            Require(encInline.Contains("@张三\u2005"), "Inline @mention missing");
            Require(engine.Decrypt(encInline, secretKey) == "记得叫上 @张三 一起过来", "Inline @mention decrypt mismatch");

            string msgEmail = "联系邮箱 user@company.com 明天再发";
            string encEmail = engine.Encrypt(msgEmail, secretKey, hideDotPrefix: false);
            Require(!encEmail.Contains("company.com") && !encEmail.Contains('@'), "Email address leaked unencrypted!");
            Require(engine.Decrypt(encEmail, secretKey) == msgEmail, "Email plaintext decrypt mismatch");

            foreach (EncodingStyle style in EncodingStyleExtensions.AllStyles)
            {
                string styledAt = engine.Encrypt(msg1, secretKey, style);
                Require(styledAt.StartsWith("@张三\u2005", StringComparison.Ordinal), $"Missing @mention prefix for style {style}");
                Require(engine.Decrypt(styledAt, secretKey) == "今晚 21:00 老地方见，别迟到！", $"@mention decrypt failed for style {style}");
            }
            Console.WriteLine($"  ✅ 极简无前缀模式 + @提及加密后：{encStealth}");
        }

        // 7. Tamper, truncation, and wrong-key rejection
        Console.WriteLine("🔎 [7/9] Verifying 128-bit Poly1305 Tamper, Truncation & Wrong-Key Rejection...");
        {
            string cipher = engine.Encrypt("私密备忘测试", "correct-passphrase-123");
            bool wrongKeyFailed = false;
            try { _ = engine.Decrypt(cipher, "wrong-passphrase-456"); }
            catch (WhisperCryptoException) { wrongKeyFailed = true; }
            Require(wrongKeyFailed, "Wrong passphrase should throw");

            string truncated = cipher[..^2];
            bool truncFailed = false;
            try { _ = engine.Decrypt(truncated, "correct-passphrase-123"); }
            catch (WhisperCryptoException) { truncFailed = true; }
            Require(truncFailed, "Truncated ciphertext should throw");

            // Flip last Hanzi character to another valid vocab Hanzi -> must fail Poly1305 auth
            var runes = cipher.EnumerateRunes().ToList();
            Rune lastRune = runes[^1];
            Rune replacement = HanziCodec.Vocabulary.First(v => v.Value != lastRune.Value);
            runes[^1] = replacement;
            string tampered = string.Concat(runes.Select(r => r.ToString()));
            bool tamperFailed = false;
            try { _ = engine.Decrypt(tampered, "correct-passphrase-123"); }
            catch (WhisperCryptoException) { tamperFailed = true; }
            Require(tamperFailed, "Tampered ciphertext must fail Poly1305 authentication");

            foreach (EncodingStyle style in new[] { EncodingStyle.Mojibake, EncodingStyle.TechToken, EncodingStyle.Emoji })
            {
                string cStyle = engine.Encrypt("跨样式防篡改测试", "correct-passphrase-123", style);
                bool badKey = false;
                try { _ = engine.Decrypt(cStyle, "wrong-pass"); }
                catch (WhisperCryptoException) { badKey = true; }
                Require(badKey, $"Wrong passphrase should fail for {style}");

                bool badTrunc = false;
                try { _ = engine.Decrypt(cStyle[..^4], "correct-passphrase-123"); }
                catch (WhisperCryptoException) { badTrunc = true; }
                Require(badTrunc, $"Truncated cipher should fail for {style}");

                var styleRunes = cStyle.EnumerateRunes().ToList();
                int idx = styleRunes.Count / 2;
                if (style == EncodingStyle.TechToken)
                {
                    styleRunes[idx] = new Rune(styleRunes[idx].Value == 'A' ? 'B' : 'A');
                }
                else if (style == EncodingStyle.Emoji)
                {
                    Rune e0 = DisguiseCodec.EmojiVocabulary[0];
                    Rune e1 = DisguiseCodec.EmojiVocabulary[1];
                    styleRunes[idx] = styleRunes[idx].Value == e0.Value ? e1 : e0;
                }
                else
                {
                    int hIdx = styleRunes.FindIndex(r => DisguiseCodec.TryGetMojibakeSymbol(r, out _));
                    Rune m0 = DisguiseCodec.MojibakeVocabulary[0];
                    Rune m1 = DisguiseCodec.MojibakeVocabulary[1];
                    styleRunes[hIdx] = styleRunes[hIdx].Value == m0.Value ? m1 : m0;
                }
                bool badTamper = false;
                try { _ = engine.Decrypt(string.Concat(styleRunes.Select(r => r.ToString())), "correct-passphrase-123"); }
                catch (WhisperCryptoException) { badTamper = true; }
                Require(badTamper, $"Tampered {style} ciphertext must fail Poly1305");
            }
            Console.WriteLine("  ✅ Poly1305 tamper, truncation & wrong-key rejection verified!");
        }

        // 8. 150 randomized variable-length payloads fuzz test (without '@' so leading @mentions aren't intentionally stripped)
        Console.WriteLine("🔎 [8/9] Fuzzing 150 variable-length payloads...");
        {
            var rng = new Random(20261210);
            const string pool = "你好世界Whisper暗号密码测试1234567890!#$%^&*()_+-=，。！？、：；“”\n ";
            const string fuzzPass = "fuzz-test-passphrase";
            for (int i = 0; i < 150; i++)
            {
                int len = rng.Next(1, 220);
                var sb = new StringBuilder(len);
                for (int k = 0; k < len; k++) sb.Append(pool[rng.Next(pool.Length)]);
                string trimmedPlain = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(trimmedPlain)) trimmedPlain = "非空测试";

                EncodingStyle fuzzStyle = EncodingStyleExtensions.AllStyles[i % EncodingStyleExtensions.AllStyles.Length];
                string enc = engine.Encrypt(trimmedPlain, fuzzPass, fuzzStyle);
                string dec = engine.Decrypt(enc, fuzzPass);
                Require(dec == trimmedPlain, $"Fuzz round-trip mismatch at iteration {i} (style={fuzzStyle}): expected [{trimmedPlain}], got [{dec}], enc=[{enc}]");
            }
            Console.WriteLine("  ✅ 150 fuzz payloads passed!");
        }

        // 9. Cross-platform spec/test_vectors.json + Windows DPAPI DeviceVaultStore verification
        Console.WriteLine("🔎 [9/9] Verifying Cross-Platform spec/test_vectors.json & DeviceVaultStore...");
        {
            string vecJson = File.ReadAllText(Path.Combine(repoRoot, "spec", "test_vectors.json"), Encoding.UTF8);
            VectorFile vecFile = JsonSerializer.Deserialize<VectorFile>(vecJson)
                ?? throw new InvalidDataException("Failed to deserialize spec/test_vectors.json");
            Require(vecFile.Vectors.Count >= 2, "Expected >= 2 vectors in test_vectors.json");

            var crypto = new SaltedCrypto();
            for (int idx = 0; idx < vecFile.Vectors.Count; idx++)
            {
                VectorEntry v = vecFile.Vectors[idx];
                byte[] masterKey = crypto.DerivedMasterKey(v.Passphrase);
                Require(ToHex(masterKey) == v.MasterKeyHex, $"Vector {v.Name} masterKeyHex mismatch");

                byte[] nonce = FromHex(v.NonceHex);
                byte[] msgKey = SaltedCrypto.DeriveMessageKey(masterKey, nonce);
                Require(ToHex(msgKey) == v.MessageKeyHex, $"Vector {v.Name} messageKeyHex mismatch");

                if (v.Name == "short_cjk_high_entropy_key")
                {
                    SaltedBitStream detStream = crypto.EncryptToBitStreamDeterministic(
                        v.Plaintext,
                        v.Passphrase,
                        nonce,
                        FromHex(v.PaddingHex));
                    Require(ToHex(detStream.CiphertextAndTag) == v.CiphertextAndTagHex,
                        $"Vector {v.Name} deterministic ciphertextAndTagHex mismatch");
                    Require(DisguiseCodec.Encode(detStream, EncodingStyle.HanziDot) == v.HanziWithDot,
                        $"Vector {v.Name} hanziWithDot mismatch");
                    Require(DisguiseCodec.Encode(detStream, EncodingStyle.HanziStealth) == v.HanziNoDot,
                        $"Vector {v.Name} hanziNoDot mismatch");
                    Require(DisguiseCodec.Encode(detStream, EncodingStyle.Mojibake) == v.Mojibake,
                        $"Vector {v.Name} mojibake mismatch");
                    Require(DisguiseCodec.Encode(detStream, EncodingStyle.TechToken) == v.TechToken,
                        $"Vector {v.Name} techToken mismatch");
                    Require(DisguiseCodec.Encode(detStream, EncodingStyle.Emoji) == v.Emoji,
                        $"Vector {v.Name} emoji mismatch");
                }

                // Cross-platform decryption of macOS-generated ciphertexts across all 8 styles
                Require(engine.Decrypt(v.HanziWithDot, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(hanziWithDot) mismatch");
                Require(engine.Decrypt(v.HanziNoDot, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(hanziNoDot) mismatch");
                Require(engine.Decrypt(v.Mojibake, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(mojibake) mismatch");
                Require(engine.Decrypt(v.TechToken, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(techToken) mismatch");
                Require(engine.Decrypt(v.Emoji, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(emoji) mismatch");

                Require(SpokenStegoCodec.IsModelAvailable, "SpokenStegoCodec lexicon whisper_spoken_v2.bin must be available");
                byte[] spokenSaltBytes = FromHex(v.SpokenSalt16Hex);
                ushort spokenSalt16 = (ushort)((spokenSaltBytes[0] << 8) | spokenSaltBytes[1]);
                byte[] spokenTailSeed = FromHex(v.SpokenTailSeedHex);

                string detLife = SpokenStegoCodec.EncryptSpokenDeterministic(
                    v.Plaintext, v.Passphrase, EncodingStyle.SpokenLife, spokenSalt16, spokenTailSeed, crypto);
                string detTech = SpokenStegoCodec.EncryptSpokenDeterministic(
                    v.Plaintext, v.Passphrase, EncodingStyle.SpokenTech, spokenSalt16, spokenTailSeed, crypto);
                string detBro = SpokenStegoCodec.EncryptSpokenDeterministic(
                    v.Plaintext, v.Passphrase, EncodingStyle.SpokenBro, spokenSalt16, spokenTailSeed, crypto);

                Require(detLife == v.SpokenLife,
                    $"Vector {v.Name} deterministic spokenLife mismatch:\n  C#:  [{detLife}]\n  Mac: [{v.SpokenLife}]");
                Require(detTech == v.SpokenTech,
                    $"Vector {v.Name} deterministic spokenTech mismatch:\n  C#:  [{detTech}]\n  Mac: [{v.SpokenTech}]");
                Require(detBro == v.SpokenBro,
                    $"Vector {v.Name} deterministic spokenBro mismatch:\n  C#:  [{detBro}]\n  Mac: [{v.SpokenBro}]");

                Require(engine.Decrypt(v.SpokenLife, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(spokenLife) mismatch");
                Require(engine.Decrypt(v.SpokenTech, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(spokenTech) mismatch");
                Require(engine.Decrypt(v.SpokenBro, v.Passphrase) == v.Plaintext,
                    $"Vector {v.Name} Decrypt(spokenBro) mismatch");
            }
            Console.WriteLine("  ✅ spec/test_vectors.json verified bit-for-bit (macOS ↔ Windows compatible)!");

            // Multi-profile auto-decryption test (including Spoken styles & ordinary plaintext safety)
            var p1 = PassphraseProfile.MakeDefault();
            var p2 = new PassphraseProfile(Guid.NewGuid(), "丹", "wsp-2345678-ABCDEFG-HJKLMNP-QRSTUV2", EncodingStyle.Emoji);
            var p3 = new PassphraseProfile(Guid.NewGuid(), "老张运维", "wsp-TECH234-56789AB-CDEFGHJ-KLMNPQR", EncodingStyle.SpokenTech);
            string cipherP2 = engine.Encrypt("今晚老地方见，别迟到！", p2);
            MultiProfileAnalysis multi = engine.AnalyzeForMultiProfile(cipherP2, new[] { p1, p2, p3 }, preferredProfileId: p1.Id);
            Require(multi.Kind == MultiProfileAnalysisKind.Decrypted && multi.Match?.Profile.Id == p2.Id && multi.Match?.Plaintext == "今晚老地方见，别迟到！",
                "Multi-profile auto-decryption mismatch");

            string cipherP3 = engine.Encrypt("@老张\u2005今晚十点1806见，别带工作手机", p3);
            MultiProfileAnalysis multi3 = engine.AnalyzeForMultiProfile(cipherP3, new[] { p1, p2, p3 }, preferredProfileId: p1.Id);
            Require(multi3.Kind == MultiProfileAnalysisKind.Decrypted && multi3.Match?.Profile.Id == p3.Id && multi3.Match?.Plaintext == "今晚十点1806见，别带工作手机",
                "Multi-profile SpokenTech auto-decryption mismatch");

            string casualHuman = "刚下楼拿了个外卖 今天外头风还挺大的";
            MultiProfileAnalysis multiHuman = engine.AnalyzeForMultiProfile(casualHuman, new[] { p1, p2, p3 }, preferredProfileId: p3.Id);
            Require(multiHuman.Kind == MultiProfileAnalysisKind.NeedsEncryption,
                "Ordinary non-stego human remark must return NeedsEncryption");

            string formalPeriod = "今天下午三点开会。大家记得准时参加。";
            Require(engine.AnalyzeForMultiProfile(formalPeriod, new[] { p1, p2, p3 }, preferredProfileId: p3.Id).Kind == MultiProfileAnalysisKind.NeedsEncryption,
                "Ordinary sentence with periods must return NeedsEncryption");
            string formalEnc = engine.Encrypt(formalPeriod, p3);
            Require(engine.Decrypt(formalEnc, p3.Passphrase) == formalPeriod, "Plaintext periods must round-trip losslessly");

            engine.Prewarm(new[] { p1, p2, p3 });
            string longEssay = "明早九点半在二号会议室对齐新版接口的灰度切流方案，记得提前把压测报告和回滚脚本发到群里。另外下午三点客户那边要过一遍验收清单，老张和前端同学先把权限校验的边界用例再跑一轮确认没问题。晚上大家不用加班早点回去休息，周末如果天气不错咱们再去江边骑车透透气顺便尝尝那家新开的潮汕牛肉火锅。刚才看了一眼线上监控各项读写延迟和容器内存指标都很平稳，剩余百分之三十的流量可以按原计划在明天低峰期全部切完。";
            var encDeltas = new List<string>();
            var swLongEnc = System.Diagnostics.Stopwatch.StartNew();
            string longSpoken = engine.Encrypt(longEssay, p3, delta => encDeltas.Add(delta));
            swLongEnc.Stop();
            Require(encDeltas.Count >= 4, $"Expected >= 4 streaming deltas, got {encDeltas.Count}");
            Require(string.Concat(encDeltas) == longSpoken, "Streaming encryption deltas must concatenate to exact final string");
            Require(longSpoken.Length <= (int)(longEssay.Length * 4.2), $"Long essay spoken expansion must stay compact (got {longSpoken.Length} for {longEssay.Length})");

            var decPartials = new List<string>();
            var swLongDec = System.Diagnostics.Stopwatch.StartNew();
            MultiProfileAnalysis longMulti = engine.AnalyzeForMultiProfile(
                longSpoken,
                new[] { p1, p2, p3 },
                preferredProfileId: p1.Id,
                onPartialDecrypted: (partial, _) => decPartials.Add(partial));
            swLongDec.Stop();
            Require(longMulti.Kind == MultiProfileAnalysisKind.Decrypted && longMulti.Match?.Plaintext == longEssay && longMulti.Match?.Profile.Id == p3.Id,
                "WSP4 spoken decryption mismatch");
            Require(decPartials.Count >= 1 && decPartials[^1] == longEssay, "Expected decrypted partial ending at full plaintext");
            Console.WriteLine($"  ⚡ Windows WSP4 E2E ({longEssay.Length} chars -> {longSpoken.Length} chars, {(double)longSpoken.Length / longEssay.Length:F2}x): Enc={swLongEnc.Elapsed.TotalMilliseconds:F2} ms / Dec={swLongDec.Elapsed.TotalMilliseconds:F2} ms");

            if (OperatingSystem.IsWindows())
            {
                string tmpVault = Path.Combine(Path.GetTempPath(), $"whisper_vault_test_{Guid.NewGuid():N}.bin");
                Environment.SetEnvironmentVariable("WHISPER_VAULT_PATH", tmpVault);
                try
                {
                    DeviceVaultStore.SaveProfiles(new[] { p1, p2 });
                    List<PassphraseProfile>? loaded = DeviceVaultStore.LoadProfiles();
                    Require(loaded is not null && loaded.Count == 2 && loaded[1].Passphrase == p2.Passphrase && loaded[1].EncodingStyle == EncodingStyle.Emoji,
                        "DeviceVaultStore DPAPI save/load mismatch");

                    // Tamper last byte and assert authentication failure returns null
                    byte[] rawVault = File.ReadAllBytes(tmpVault);
                    rawVault[^1] ^= 0xFF;
                    File.WriteAllBytes(tmpVault, rawVault);
                    Require(DeviceVaultStore.LoadProfiles() is null, "Tampered vault should fail authentication");
                    Console.WriteLine("  ✅ Windows DPAPI DeviceVaultStore save/load & tamper rejection verified!");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("WHISPER_VAULT_PATH", null);
                    if (File.Exists(tmpVault)) File.Delete(tmpVault);
                }
            }
        }

        Console.WriteLine("\n🎉 All 9 Windows Whisper v2 (ChaCha20-Poly1305 + ChaCha20-SIV + Neural Spoken Stego) self-tests passed!");
        return 0;
    }
}
