import Foundation
import CryptoKit
import WhisperCore

func assertTrue(_ cond: Bool, _ msg: String) {
    if !cond {
        fputs("❌ FAILED: \(msg)\n", stderr)
        exit(1)
    }
}

func hexString(_ data: Data) -> String {
    data.map { String(format: "%02x", $0) }.joined()
}

func dataFromHex(_ hex: String) -> Data {
    var data = Data()
    var idx = hex.startIndex
    while idx < hex.endIndex {
        let next = hex.index(idx, offsetBy: 2)
        if let byte = UInt8(hex[idx..<next], radix: 16) {
            data.append(byte)
        }
        idx = next
    }
    return data
}

print("🔎 [1/8] Verifying RFC 9106 Section 5.3 Argon2id Official Test Vector...")
let rfcTag = try SaltedCrypto.argon2idRaw(
    password: Data(repeating: 0x01, count: 32),
    salt: Data(repeating: 0x02, count: 16),
    secret: Data(repeating: 0x03, count: 8),
    associatedData: Data(repeating: 0x04, count: 12),
    iterations: 3,
    memoryKiB: 32,
    parallelism: 4,
    outputLength: 32
)
let expectedRfcTag = "0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659"
assertTrue(hexString(rfcTag) == expectedRfcTag, "RFC 9106 Argon2id vector mismatch: got \(hexString(rfcTag))")
print("  ✅ RFC 9106 Section 5.3 Argon2id vector matched bit-for-bit!")

print("🔎 [2/8] Verifying Frozen 4096-Hanzi Vocabulary & spec/vocabulary_4096.txt...")
assertTrue(HanziCodec.vocabulary.count == 4096, "Vocabulary count \(HanziCodec.vocabulary.count) != 4096")
assertTrue(Set(HanziCodec.vocabulary).count == 4096, "Vocabulary has duplicate characters")

for ch in HanziCodec.vocabulary {
    assertTrue(ch.unicodeScalars.count == 1, "Non-single scalar char: \(ch)")
    let v = ch.unicodeScalars.first!.value
    assertTrue((0x4E00...0x9FA5).contains(v), "Char outside CJK Unified Ideographs: \(ch)")
    assertTrue(!HanziCodec.excludedRadicals.contains(ch), "Standalone radical leaked: \(ch)")
    assertTrue(!HanziCodec.excludedUnpleasant.contains(ch), "Unpleasant char leaked: \(ch)")
}
assertTrue(!HanziCodec.vocabulary.contains("讠"), "Radical 讠 must not be in vocabulary")
assertTrue(!HanziCodec.vocabulary.contains("氵"), "Radical 氵 must not be in vocabulary")
assertTrue(!HanziCodec.vocabulary.contains("钅"), "Radical 钅 must not be in vocabulary")

let vocabSpecURL = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent() // WhisperSelfTest
    .deletingLastPathComponent() // Sources
    .deletingLastPathComponent() // macos
    .deletingLastPathComponent() // repo root
    .appendingPathComponent("spec/vocabulary_4096.txt")
if FileManager.default.fileExists(atPath: vocabSpecURL.path) {
    let diskVocab = try String(contentsOf: vocabSpecURL, encoding: .utf8)
        .trimmingCharacters(in: .whitespacesAndNewlines)
    assertTrue(diskVocab == HanziCodec.frozenVocabularyString, "spec/vocabulary_4096.txt does not match HanziCodec.frozenVocabularyString")
} else {
    assertTrue(false, "Missing spec/vocabulary_4096.txt at \(vocabSpecURL.path)")
}

let mojibakeSpecURL = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent() // WhisperSelfTest
    .deletingLastPathComponent() // Sources
    .deletingLastPathComponent() // macos
    .deletingLastPathComponent() // repo root
    .appendingPathComponent("spec/mojibake_4096.txt")
if FileManager.default.fileExists(atPath: mojibakeSpecURL.path) {
    let diskMoj = try String(contentsOf: mojibakeSpecURL, encoding: .utf8)
        .trimmingCharacters(in: .whitespacesAndNewlines)
    assertTrue(diskMoj == DisguiseCodec.frozenMojibake4096String, "spec/mojibake_4096.txt does not match DisguiseCodec.frozenMojibake4096String")
} else {
    assertTrue(false, "Missing spec/mojibake_4096.txt at \(mojibakeSpecURL.path)")
}
assertTrue(DisguiseCodec.mojibakeVocabulary.count == 4096, "Mojibake vocabulary count \(DisguiseCodec.mojibakeVocabulary.count) != 4096")
assertTrue(Set(DisguiseCodec.mojibakeVocabulary).count == 4096, "Mojibake vocabulary has duplicates")
let vocabSet = Set(HanziCodec.vocabulary)
for ch in DisguiseCodec.mojibakeVocabulary {
    assertTrue(!vocabSet.contains(ch), "Mojibake table must be disjoint from vocabulary_4096: \(ch)")
    assertTrue(!"锘锟斤拷".contains(ch), "Mojibake table must exclude decoration char: \(ch)")
}

let emojiSpecURL = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent() // WhisperSelfTest
    .deletingLastPathComponent() // Sources
    .deletingLastPathComponent() // macos
    .deletingLastPathComponent() // repo root
    .appendingPathComponent("spec/emoji_256.txt")
if FileManager.default.fileExists(atPath: emojiSpecURL.path) {
    let diskEmoji = try String(contentsOf: emojiSpecURL, encoding: .utf8)
        .trimmingCharacters(in: .whitespacesAndNewlines)
    assertTrue(diskEmoji == DisguiseCodec.frozenEmoji256String, "spec/emoji_256.txt does not match DisguiseCodec.frozenEmoji256String")
} else {
    assertTrue(false, "Missing spec/emoji_256.txt at \(emojiSpecURL.path)")
}
assertTrue(DisguiseCodec.emojiVocabulary.count == 256, "Emoji vocabulary count \(DisguiseCodec.emojiVocabulary.count) != 256")
assertTrue(Set(DisguiseCodec.emojiVocabulary.map(\.value)).count == 256, "Emoji vocabulary has duplicate scalars")
for scalar in DisguiseCodec.emojiVocabulary {
    assertTrue(scalar.properties.isEmoji && scalar.properties.isEmojiPresentation && !scalar.properties.isEmojiModifierBase,
               "Invalid Emoji-256 scalar: U+\(String(scalar.value, radix: 16))")
    assertTrue(String(scalar).count == 1, "Multi-character scalar leaked")
}

print("🔎 [3/8] Verifying Cross-Platform CompactTextCodec & Raw DEFLATE...")
let codecSamples = [
    "a",
    "Hello World! 123456 @#$%^&*()\nLine2\tTab",
    "今晚老地方见，别迟到！",
    "「测试」——“引号”与\u{2005}空格、卡尔·马克思",
    "中英混排 + Emoji + 扩展汉字：明天 3:30 见 🫡🫠🚀𠀀𪚥Café naïve résumé Ω ≈ √2",
    String(repeating: "明天下午三点半我们先在国贸地铁站C口碰头，把合同带上。", count: 5)
]
for text in codecSamples {
    let compact = CompactTextCodec.encodeCompactCJK(text)
    let restoredCompact = try CompactTextCodec.decodeCompactCJK(compact)
    assertTrue(restoredCompact == text, "CompactCJK round-trip failed for '\(text)'")

    let (optData, compressed) = CompactTextCodec.encodeOptimal(text)
    let restoredOpt = try CompactTextCodec.decode(optData, isCompressed: compressed)
    assertTrue(restoredOpt == text, "Optimal decode failed for '\(text)'")
}

print("🔎 [4/8] Verifying ChaCha20-Poly1305 + Argon2id (64 MiB) + 8B Padding + Stealth No-Dot + 140-bit Key...")
let keySet = (0..<20).map { _ in PassphraseProfile.generateHighEntropyKey() }
assertTrue(Set(keySet).count == 20, "Generated high-entropy keys collided")
for k in keySet {
    assertTrue(k.hasPrefix("wsp-") && k.count == 35, "Unexpected 140-bit key format: \(k)")
}

let engine = WhisperEngine()
let shortReplies = ["好", "不", "同意", "不同意"]
for r in shortReplies {
    let enc = try engine.encrypt(r)
    assertTrue(enc.first == "·", "Expected · prefix")
    assertTrue(enc.dropFirst().count == 25, "8-byte block padding failed: '\(r)' produced \(enc.dropFirst().count) Hanzi instead of 25")
    assertTrue(try engine.decrypt(enc) == r, "Short reply decrypt failed for '\(r)'")
}

let samples = [
    "在",
    "在吗",
    "今晚老地方见，别迟到！",
    "卡尔·马克思与列夫·托尔斯泰今晚老地方见",
    "Hello World! 123456 @#$%^&*()",
    "中英混排 + Emoji + 生僻扩展汉字：明天 3:30 见 🫡🫠🚀𠀀𪚥",
    "明天下午三点半我们先在国贸地铁站C口碰头，把上次那份合同和报价单带上，谈完之后顺便去旁边那家潮汕牛肉火锅吃晚饭，记得提前跟我确认一下人数！"
]
for sample in samples {
    guard case .encrypted(let cDot) = engine.smartTransform(sample) else {
        assertTrue(false, "Plaintext failed to encrypt: '\(sample)'")
        continue
    }
    let cStealth = try engine.encrypt(sample, hideDotPrefix: true)
    assertTrue(cDot.first == "·", "Standard ciphertext must start with ·")
    assertTrue(cStealth.first != "·", "Stealth ciphertext must NOT start with ·: \(cStealth)")
    assertTrue(cDot != cStealth, "96-bit CSPRNG nonce must make outputs unique")

    assertTrue(engine.smartTransform(cDot) == .decrypted(sample), "Smart decrypt failed for · ciphertext")
    assertTrue(engine.smartTransform(cStealth) == .decrypted(sample), "Stealth no-dot auto-decrypt failed")
    assertTrue(engine.smartTransform(" \n \(cStealth) \n ") == .decrypted(sample), "Whitespace-padded stealth decrypt failed")

    for style in EncodingStyle.allCases {
        let disguised = try engine.encrypt(sample, style: style)
        do {
            let dec = try engine.decrypt(disguised)
            assertTrue(dec == sample, "Decrypt mismatch for style \(style.rawValue)")
        } catch {
            assertTrue(false, "Decrypt threw \(error) for sample='\(sample)' style=\(style.rawValue) disguised='\(disguised)'")
        }
        assertTrue(engine.smartTransform(disguised) == .decrypted(sample), "Smart decrypt failed for style \(style.rawValue)")
    }
}

// Verify compactness bounds on minimal packet ("在", 36B) and typical short CJK ("今晚老地方见，别迟到！", 52B)
let minSample = "在"
let mojMin = try engine.encrypt(minSample, style: .mojibake)
assertTrue(mojMin.hasPrefix("锘\u{FFFD}") && mojMin.contains("\u{FFFD}") && mojMin.contains("锟斤拷"), "Mojibake sample missing authentic markers")
assertTrue(mojMin.count >= 35 && mojMin.count <= 47, "Minimal mojibake length \(mojMin.count) out of [35, 47]")
assertTrue(try engine.encrypt(minSample, style: .techToken).count == 53, "Minimal tech token must be 53 ASCII chars")
assertTrue(try engine.encrypt(minSample, style: .emoji).count == 36, "Minimal emoji must be 36 Emojis")

let compactSample = "今晚老地方见，别迟到！"
let mojSample = try engine.encrypt(compactSample, style: .mojibake)
assertTrue(mojSample.hasPrefix("锘\u{FFFD}") && mojSample.contains("\u{FFFD}") && mojSample.contains("锟斤拷"), "Mojibake sample missing authentic markers")
assertTrue(mojSample.count <= 60, "Short CJK mojibake length \(mojSample.count) exceeded 60 chars")
// Forgiving decrypt if user missed leading '锘' or trailing '\u{FFFD}'
let mojNoLead = String(mojSample.dropFirst())
assertTrue(try engine.decrypt(mojNoLead) == compactSample, "Mojibake decrypt failed without leading '锘'")
if mojSample.last == "\u{FFFD}" {
    assertTrue(try engine.decrypt(String(mojSample.dropLast())) == compactSample, "Mojibake decrypt failed without trailing U+FFFD")
}

let tkSample = try engine.encrypt(compactSample, style: .techToken)
assertTrue(tkSample.hasPrefix("tk_") && tkSample.count == 75 && !tkSample.contains("-"), "Tech token compactness failed: len=\(tkSample.count)")

let emoSample = try engine.encrypt(compactSample, style: .emoji)
assertTrue(emoSample.count == 52, "Emoji compactness failed: len=\(emoSample.count)")

// Legacy vault JSON migration (`hideDotPrefix` -> `encodingStyle`)
let legacyTrueJson = #"{"id":"11111111-1111-1111-1111-111111111111","name":"LegacyStealth","passphrase":"abc","hideDotPrefix":true}"#
let legacyTrueDecoded = try JSONDecoder().decode(PassphraseProfile.self, from: Data(legacyTrueJson.utf8))
assertTrue(legacyTrueDecoded.encodingStyle == .hanziStealth && legacyTrueDecoded.hideDotPrefix, "Legacy hideDotPrefix=true migration failed")
let legacyFalseJson = #"{"id":"22222222-2222-2222-2222-222222222222","name":"LegacyDot","passphrase":"abc","hideDotPrefix":false}"#
let legacyFalseDecoded = try JSONDecoder().decode(PassphraseProfile.self, from: Data(legacyFalseJson.utf8))
assertTrue(legacyFalseDecoded.encodingStyle == .hanziDot && !legacyFalseDecoded.hideDotPrefix, "Legacy hideDotPrefix=false migration failed")

print("🔎 [5/8] Verifying WeChat @mention preservation (Standard & Stealth Modes)...")
let wxSpace = "\u{2005}"
let atMsg1 = "@张三\(wxSpace)今晚老地方见，别迟到！"
if case .encrypted(let enc1) = engine.smartTransform(atMsg1) {
    assertTrue(enc1.hasPrefix("@张三\(wxSpace)·"), "Must preserve @张三\\u{2005} in standard mode")
    assertTrue(engine.smartTransform(enc1) == .decrypted("今晚老地方见，别迟到！"), "Decrypt @张三 standard failed")
} else {
    assertTrue(false, "Failed standard @张三 test")
}
if case .encrypted(let enc1Stealth) = engine.smartTransform(atMsg1, hideDotPrefix: true) {
    assertTrue(enc1Stealth.hasPrefix("@张三\(wxSpace)") && !enc1Stealth.contains("·"), "Stealth mode must preserve @张三\\u{2005} without ·, got: \(enc1Stealth)")
    assertTrue(engine.smartTransform(enc1Stealth) == .decrypted("今晚老地方见，别迟到！"), "Decrypt @张三 stealth failed")
    print("  ✅ 极简无前缀模式 + @提及加密后：\(enc1Stealth)")
} else {
    assertTrue(false, "Failed stealth @张三 test")
}

for style in EncodingStyle.allCases {
    let styledWithAt = try engine.encrypt("@张三\(wxSpace)今晚老地方见，别迟到！", style: style)
    assertTrue(styledWithAt.hasPrefix("@张三\(wxSpace)"), "Missing @张三 prefix for style \(style.rawValue)")
    assertTrue(try engine.decrypt(styledWithAt) == "今晚老地方见，别迟到！", "Decrypt @张三 failed for style \(style.rawValue)")
    assertTrue(engine.smartTransform(styledWithAt) == .decrypted("今晚老地方见，别迟到！"), "Smart decrypt @张三 failed for style \(style.rawValue)")
}

// Verify tamper & truncation rejection for mojibake, techToken & emoji
for style in [EncodingStyle.mojibake, .techToken, .emoji] {
    let encStyle = try engine.encrypt("跨样式防篡改校验测试", passphrase: "tamper-pass", style: style)
    if case .error = engine.smartTransform(encStyle, passphrase: "wrong-pass") {
        // ok
    } else {
        assertTrue(false, "Wrong key must return .error for style \(style.rawValue)")
    }
    if case .error = engine.smartTransform(String(encStyle.dropLast(4)), passphrase: "tamper-pass") {
        // ok
    } else {
        assertTrue(false, "Truncated cipher must return .error for style \(style.rawValue)")
    }
    var arr = Array(encStyle)
    let targetIdx = arr.count / 2
    if style == .techToken {
        arr[targetIdx] = (arr[targetIdx] == "A") ? "B" : "A"
    } else if style == .emoji {
        let rep = Character(DisguiseCodec.emojiVocabulary[0])
        let alt = Character(DisguiseCodec.emojiVocabulary[1])
        arr[targetIdx] = (arr[targetIdx] == rep) ? alt : rep
    } else {
        let rep = DisguiseCodec.mojibakeVocabulary[0]
        let alt = DisguiseCodec.mojibakeVocabulary[1]
        let idx = arr.firstIndex(where: { ch in
            guard let scalar = ch.unicodeScalars.first, ch.unicodeScalars.count == 1 else { return false }
            return DisguiseCodec.mojibakeScalarToIndex[scalar.value] != nil
        })!
        arr[idx] = (arr[idx] == rep) ? alt : rep
    }
    if case .error = engine.smartTransform(String(arr), passphrase: "tamper-pass") {
        // ok
    } else {
        assertTrue(false, "Tampered cipher must fail Poly1305 for style \(style.rawValue)")
    }
}

let complexPrefix = "@Lily · 设计（上海）🏃\(wxSpace)@王总-A组\(wxSpace)"
let atMsg2 = "\(complexPrefix)今晚老地方见！"
if case .encrypted(let enc2) = engine.smartTransform(atMsg2) {
    assertTrue(enc2.hasPrefix("\(complexPrefix)·"), "Must preserve complex @mentions verbatim")
    assertTrue(engine.smartTransform(enc2) == .decrypted("今晚老地方见！"), "Decrypt complex @mentions failed")
} else {
    assertTrue(false, "Failed complex @mention test")
}

let atMsg3 = "今晚老地方见 @张三\(wxSpace)"
if case .encrypted(let enc3) = engine.smartTransform(atMsg3) {
    assertTrue(enc3.hasSuffix(" @张三\(wxSpace)"), "Trailing @mention mismatch")
    assertTrue(engine.smartTransform(enc3) == .decrypted("今晚老地方见"), "Decrypt trailing @mention failed")
} else {
    assertTrue(false, "Failed trailing @mention test")
}

let atMsg4 = "记得叫上 @张三\(wxSpace)一起过来"
if case .encrypted(let enc4) = engine.smartTransform(atMsg4) {
    assertTrue(enc4.contains("@张三\(wxSpace)"), "Inline @mention missing")
    assertTrue(engine.smartTransform(enc4) == .decrypted("记得叫上 @张三 一起过来"), "Inline @mention decrypt mismatch")
} else {
    assertTrue(false, "Failed inline @mention test")
}

let emailMsg = "@张三\(wxSpace)把报价发到 secret.user@company.com 谢谢"
if case .encrypted(let encEmail) = engine.smartTransform(emailMsg) {
    assertTrue(!encEmail.contains("company.com") && !encEmail.contains("secret.user"), "Email leaked!")
    assertTrue(engine.smartTransform(encEmail) == .decrypted("把报价发到 secret.user@company.com 谢谢"), "Email decrypt mismatch")
} else {
    assertTrue(false, "Failed email encryption test")
}

if case .error = engine.smartTransform("@张三\(wxSpace)") {
    // ok
} else {
    assertTrue(false, "Selecting only @mention must fail")
}

print("🔎 [6/8] Verifying 128-bit Poly1305 Tamper, Truncation & Wrong-Key Rejection...")
let cipherWithAt = "@张三\(wxSpace)" + (try engine.encrypt("今晚老地方见，别迟到！", passphrase: "alpha"))
if case .error = engine.smartTransform(cipherWithAt, passphrase: "beta") {
    // ok
} else {
    assertTrue(false, "Wrong key must return .error")
}
if case .error = engine.smartTransform(String(cipherWithAt.dropLast(1)), passphrase: "alpha") {
    // ok
} else {
    assertTrue(false, "Truncated ciphertext must return .error")
}
// Tamper middle Hanzi character and confirm authentication fails
var cipherChars = Array(try engine.encrypt("私密备忘：今晚九点出发"))
let midIdx = cipherChars.count / 2
cipherChars[midIdx] = (cipherChars[midIdx] == HanziCodec.vocabulary[0]) ? HanziCodec.vocabulary[1] : HanziCodec.vocabulary[0]
if case .error = engine.smartTransform(String(cipherChars)) {
    // ok
} else {
    assertTrue(false, "Tampered ciphertext must fail Poly1305 verification")
}

print("🔎 [7/8] Fuzzing 150 variable-length payloads...")
let fuzzCrypto = SaltedCrypto()
for len in 1...150 {
    let msg = String(repeating: "语", count: len / 2 + 1) + "#\(len)"
    let c = try engine.encrypt(msg)
    assertTrue(try engine.decrypt(c) == msg, "Fuzz mismatch at len=\(len)")
}

print("🔎 [8/8] Verifying Multi-Profile Auto-Decryption & Deterministic Cross-Platform Test Vectors...")
let profileDefault = PassphraseProfile(name: "默认通用", passphrase: SaltedCrypto.defaultPassphrase, encodingStyle: .hanziDot)
let profileFriends = PassphraseProfile(name: "老友群", passphrase: "wsp-ABCDEFG-HJKLMNP-QRSTUVW-2345678", encodingStyle: .mojibake)
let profileStealth = PassphraseProfile(name: "极简无前缀组", passphrase: "stealth-custom-passphrase", encodingStyle: .hanziStealth)
let profileTech = PassphraseProfile(name: "研发联调", passphrase: "tech-token-custom-key-2026", encodingStyle: .techToken)
let profileEmoji = PassphraseProfile(name: "表情包群", passphrase: "emoji-chat-custom-key-2026", encodingStyle: .emoji)
let profileSpokenLife = PassphraseProfile(name: "亲友口语组", passphrase: "wsp-LIFE234-56789AB-CDEFGHJ-KLMNPQR", encodingStyle: .spokenLife)
let profileSpokenTech = PassphraseProfile(name: "运维排障组", passphrase: "wsp-TECH234-56789AB-CDEFGHJ-KLMNPQR", encodingStyle: .spokenTech)
let profileSpokenBro  = PassphraseProfile(name: "兄弟开黑组", passphrase: "wsp-BRO2345-6789ABC-DEFGHJK-LMNPQRS", encodingStyle: .spokenBro)
let allProfiles = [
    profileDefault, profileFriends, profileStealth, profileTech, profileEmoji,
    profileSpokenLife, profileSpokenTech, profileSpokenBro
]

for targetProfile in allProfiles {
    let plain = "测试分组「\(targetProfile.name)」今晚老地方见！"
    let inputWithAt = "@张三\(wxSpace)\(plain)"
    let enc = try engine.encrypt(inputWithAt, using: targetProfile)
    if targetProfile.encodingStyle == .hanziStealth {
        assertTrue(!enc.contains("·"), "Stealth profile should omit · prefix")
    } else if targetProfile.encodingStyle == .hanziDot {
        assertTrue(enc.hasPrefix("@张三\(wxSpace)·"), "Standard profile should include · prefix")
    } else if targetProfile.encodingStyle == .mojibake {
        assertTrue(enc.hasPrefix("@张三\(wxSpace)锘\u{FFFD}"), "Mojibake profile should include 锘\\u{FFFD} prefix")
    } else if targetProfile.encodingStyle == .techToken {
        assertTrue(enc.hasPrefix("@张三\(wxSpace)tk_"), "TechToken profile should include tk_ prefix")
    } else if targetProfile.encodingStyle.isSpokenStyle {
        assertTrue(enc.hasPrefix("@张三\(wxSpace)"), "Spoken profile must preserve @mention prefix")
        let body = String(enc.dropFirst("@张三\(wxSpace)".count))
        assertTrue(!body.hasPrefix(" ") && !body.hasSuffix(" ") && !body.contains("  "), "Spoken output must not have leading/trailing/double spaces")
        assertTrue(!body.hasSuffix("。"), "Spoken WeChat output should omit trailing formal period")
    }
    let analysis = engine.analyzeForMultiProfile(
        enc,
        profiles: allProfiles,
        preferredProfileID: profileDefault.id
    )
    assertTrue(
        analysis == .decrypted(MatchedDecryption(plaintext: plain, profile: targetProfile)),
        "Multi-profile auto-decrypt failed for \(targetProfile.name), got \(analysis)"
    )
}

let unknownCipher = try engine.encrypt("未知口令消息", passphrase: "stranger-unknown-pass-999")
if case .error = engine.analyzeForMultiProfile(unknownCipher, profiles: allProfiles, preferredProfileID: profileDefault.id) {
    // ok
} else {
    assertTrue(false, "Unknown · ciphertext must return .error")
}

let normalPlain = "@李四\(wxSpace)明天上午十点开会"
assertTrue(
    engine.analyzeForMultiProfile(normalPlain, profiles: allProfiles, preferredProfileID: profileDefault.id) == .needsEncryption(normalPlain),
    "Normal plaintext must return .needsEncryption"
)

// Deterministic cross-platform vector verification & optional generation
let v1Pass = "wsp-TESTKEY-2345678-ABCDEFG-HJKLMNP"
let v1Plain = "今晚老地方见，别迟到！"
let v1Nonce = dataFromHex("00112233445566778899aabb")
let v1Pad = dataFromHex("deadbeefcafebabe")
let v1MasterKey = try fuzzCrypto.derivedMasterKey(for: v1Pass)
let v1MasterKeyData = v1MasterKey.withUnsafeBytes { Data($0) }
let v1MessageKey = SaltedCrypto.deriveMessageKey(masterKey: v1MasterKey, nonce: v1Nonce)
let v1MessageKeyData = v1MessageKey.withUnsafeBytes { Data($0) }
let v1Stream = try fuzzCrypto.encryptToBitStreamDeterministic(
    plaintext: v1Plain,
    passphrase: v1Pass,
    nonce: v1Nonce,
    paddingBytes: v1Pad
)
let v1HanziDot = DisguiseCodec.encode(stream: v1Stream, style: .hanziDot)
let v1HanziNoDot = DisguiseCodec.encode(stream: v1Stream, style: .hanziStealth)
let v1Mojibake = DisguiseCodec.encode(stream: v1Stream, style: .mojibake)
let v1TechToken = DisguiseCodec.encode(stream: v1Stream, style: .techToken)
let v1Emoji = DisguiseCodec.encode(stream: v1Stream, style: .emoji)
assertTrue(try engine.decrypt(v1HanziDot, passphrase: v1Pass) == v1Plain, "Vector 1 dot decrypt failed")
assertTrue(try engine.decrypt(v1HanziNoDot, passphrase: v1Pass) == v1Plain, "Vector 1 no-dot decrypt failed")
assertTrue(try engine.decrypt(v1Mojibake, passphrase: v1Pass) == v1Plain, "Vector 1 mojibake decrypt failed")
assertTrue(try engine.decrypt(v1TechToken, passphrase: v1Pass) == v1Plain, "Vector 1 techToken decrypt failed")
assertTrue(try engine.decrypt(v1Emoji, passphrase: v1Pass) == v1Plain, "Vector 1 emoji decrypt failed")
let v1SpokenSalt: UInt16 = 0x42A7
let v1SpokenSeed = dataFromHex("0123456789abcdeffedcba9876543210")
let v1SpokenLife = try SpokenStegoCodec.encryptSpokenDeterministic(
    plaintext: v1Plain, passphrase: v1Pass, style: .spokenLife,
    salt16: v1SpokenSalt, tailSeed16: v1SpokenSeed, crypto: fuzzCrypto
)
let v1SpokenTech = try SpokenStegoCodec.encryptSpokenDeterministic(
    plaintext: v1Plain, passphrase: v1Pass, style: .spokenTech,
    salt16: v1SpokenSalt, tailSeed16: v1SpokenSeed, crypto: fuzzCrypto
)
let v1SpokenBro = try SpokenStegoCodec.encryptSpokenDeterministic(
    plaintext: v1Plain, passphrase: v1Pass, style: .spokenBro,
    salt16: v1SpokenSalt, tailSeed16: v1SpokenSeed, crypto: fuzzCrypto
)
assertTrue(try engine.decrypt(v1SpokenLife, passphrase: v1Pass) == v1Plain, "Vector 1 spokenLife decrypt failed")
assertTrue(try engine.decrypt(v1SpokenTech, passphrase: v1Pass) == v1Plain, "Vector 1 spokenTech decrypt failed")
assertTrue(try engine.decrypt(v1SpokenBro, passphrase: v1Pass) == v1Plain, "Vector 1 spokenBro decrypt failed")

let v2Pass = SaltedCrypto.defaultPassphrase
let v2Plain = String(repeating: "Whisper跨平台协议测试，支持中英文、标点与长文本压缩！", count: 3)
let v2Nonce = dataFromHex("ffeeddccbbaa998877665544")
let v2Pad = dataFromHex("0102030405060708")
let v2MasterKeyData = try fuzzCrypto.derivedMasterKey(for: v2Pass).withUnsafeBytes { Data($0) }
let v2MessageKeyData = SaltedCrypto.deriveMessageKey(masterKey: SymmetricKey(data: v2MasterKeyData), nonce: v2Nonce).withUnsafeBytes { Data($0) }
let v2Stream = try fuzzCrypto.encryptToBitStreamDeterministic(
    plaintext: v2Plain,
    passphrase: v2Pass,
    nonce: v2Nonce,
    paddingBytes: v2Pad
)
let v2HanziDot = DisguiseCodec.encode(stream: v2Stream, style: .hanziDot)
let v2HanziNoDot = DisguiseCodec.encode(stream: v2Stream, style: .hanziStealth)
let v2Mojibake = DisguiseCodec.encode(stream: v2Stream, style: .mojibake)
let v2TechToken = DisguiseCodec.encode(stream: v2Stream, style: .techToken)
let v2Emoji = DisguiseCodec.encode(stream: v2Stream, style: .emoji)
assertTrue(try engine.decrypt(v2HanziDot, passphrase: v2Pass) == v2Plain, "Vector 2 dot decrypt failed")
assertTrue(try engine.decrypt(v2HanziNoDot, passphrase: v2Pass) == v2Plain, "Vector 2 no-dot decrypt failed")
assertTrue(try engine.decrypt(v2Mojibake, passphrase: v2Pass) == v2Plain, "Vector 2 mojibake decrypt failed")
assertTrue(try engine.decrypt(v2TechToken, passphrase: v2Pass) == v2Plain, "Vector 2 techToken decrypt failed")
assertTrue(try engine.decrypt(v2Emoji, passphrase: v2Pass) == v2Plain, "Vector 2 emoji decrypt failed")
let v2SpokenSalt: UInt16 = 0xBEEF
let v2SpokenSeed = dataFromHex("89abcdef012345671032547698badcfe")
let v2SpokenLife = try SpokenStegoCodec.encryptSpokenDeterministic(
    plaintext: v2Plain, passphrase: v2Pass, style: .spokenLife,
    salt16: v2SpokenSalt, tailSeed16: v2SpokenSeed, crypto: fuzzCrypto
)
let v2SpokenTech = try SpokenStegoCodec.encryptSpokenDeterministic(
    plaintext: v2Plain, passphrase: v2Pass, style: .spokenTech,
    salt16: v2SpokenSalt, tailSeed16: v2SpokenSeed, crypto: fuzzCrypto
)
let v2SpokenBro = try SpokenStegoCodec.encryptSpokenDeterministic(
    plaintext: v2Plain, passphrase: v2Pass, style: .spokenBro,
    salt16: v2SpokenSalt, tailSeed16: v2SpokenSeed, crypto: fuzzCrypto
)
assertTrue(try engine.decrypt(v2SpokenLife, passphrase: v2Pass) == v2Plain, "Vector 2 spokenLife decrypt failed")
assertTrue(try engine.decrypt(v2SpokenTech, passphrase: v2Pass) == v2Plain, "Vector 2 spokenTech decrypt failed")
assertTrue(try engine.decrypt(v2SpokenBro, passphrase: v2Pass) == v2Plain, "Vector 2 spokenBro decrypt failed")

struct VectorEntry: Codable, Equatable {
    let name: String
    let passphrase: String
    let plaintext: String
    let nonceHex: String
    let paddingHex: String
    let masterKeyHex: String
    let messageKeyHex: String
    let ciphertextAndTagHex: String
    let hanziWithDot: String
    let hanziNoDot: String
    let mojibake: String
    let techToken: String
    let emoji: String
    let spokenSalt16Hex: String
    let spokenTailSeedHex: String
    let spokenLife: String
    let spokenTech: String
    let spokenBro: String
}

struct VectorFile: Codable, Equatable {
    let protocolVersion: String
    let argon2id: [String: String]
    let vectors: [VectorEntry]
}

let generatedFile = VectorFile(
    protocolVersion: "Whisper.v2",
    argon2id: [
        "type": "argon2id",
        "version": "0x13",
        "saltUTF8": "Whisper.Protocol.v1.Argon2id.Salt",
        "memoryKiB": "65536",
        "iterations": "3",
        "parallelism": "1",
        "outputBytes": "32"
    ],
    vectors: [
        VectorEntry(
            name: "short_cjk_high_entropy_key",
            passphrase: v1Pass,
            plaintext: v1Plain,
            nonceHex: hexString(v1Nonce),
            paddingHex: hexString(v1Pad),
            masterKeyHex: hexString(v1MasterKeyData),
            messageKeyHex: hexString(v1MessageKeyData),
            ciphertextAndTagHex: hexString(v1Stream.ciphertextAndTag),
            hanziWithDot: v1HanziDot,
            hanziNoDot: v1HanziNoDot,
            mojibake: v1Mojibake,
            techToken: v1TechToken,
            emoji: v1Emoji,
            spokenSalt16Hex: String(format: "%04x", v1SpokenSalt),
            spokenTailSeedHex: hexString(v1SpokenSeed),
            spokenLife: v1SpokenLife,
            spokenTech: v1SpokenTech,
            spokenBro: v1SpokenBro
        ),
        VectorEntry(
            name: "long_deflated_default_passphrase",
            passphrase: v2Pass,
            plaintext: v2Plain,
            nonceHex: hexString(v2Nonce),
            paddingHex: hexString(v2Pad),
            masterKeyHex: hexString(v2MasterKeyData),
            messageKeyHex: hexString(v2MessageKeyData),
            ciphertextAndTagHex: hexString(v2Stream.ciphertextAndTag),
            hanziWithDot: v2HanziDot,
            hanziNoDot: v2HanziNoDot,
            mojibake: v2Mojibake,
            techToken: v2TechToken,
            emoji: v2Emoji,
            spokenSalt16Hex: String(format: "%04x", v2SpokenSalt),
            spokenTailSeedHex: hexString(v2SpokenSeed),
            spokenLife: v2SpokenLife,
            spokenTech: v2SpokenTech,
            spokenBro: v2SpokenBro
        )
    ]
)

let vectorsSpecURL = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent()
    .deletingLastPathComponent()
    .deletingLastPathComponent()
    .deletingLastPathComponent()
    .appendingPathComponent("spec/test_vectors.json")

if CommandLine.arguments.contains("--write-vectors") {
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
    let jsonData = try encoder.encode(generatedFile)
    try jsonData.write(to: vectorsSpecURL, options: .atomic)
    print("  📝 Wrote cross-platform test vectors to \(vectorsSpecURL.path)")
} else if FileManager.default.fileExists(atPath: vectorsSpecURL.path) {
    let existingData = try Data(contentsOf: vectorsSpecURL)
    let decoded = try JSONDecoder().decode(VectorFile.self, from: existingData)
    assertTrue(decoded == generatedFile, "spec/test_vectors.json drifted from implementation!")
    print("  ✅ spec/test_vectors.json verified bit-for-bit!")
}

print("🔎 [9/9] Verifying High-Density POS-Aligned Spoken Stego (WSP2) + ChaCha20-SIV...")
assertTrue(SpokenStegoCodec.isModelAvailable, "SpokenStegoCodec lexicon whisper_spoken_v2.bin must be available")
let spokenSample1 = try engine.encrypt("今晚十点1806见，别带工作手机", using: profileSpokenTech)
let spokenSample2 = try engine.encrypt("今晚十点1806见，别带工作手机", using: profileSpokenTech)
assertTrue(spokenSample1 != spokenSample2, "Salted spoken encryption must produce distinct sentences on repeat")
assertTrue(try engine.decrypt(spokenSample1, passphrase: profileSpokenTech.passphrase) == "今晚十点1806见，别带工作手机", "Spoken Tech decrypt mismatch")
print("  💬 Spoken Tech sample (\(spokenSample1.count) chars): \(spokenSample1)")

let spokenBroSample = try engine.encrypt("到了吗？楼下等你 🚀", using: profileSpokenBro)
assertTrue(try engine.decrypt(spokenBroSample, passphrase: profileSpokenBro.passphrase) == "到了吗？楼下等你 🚀", "Spoken Bro emoji plaintext decrypt mismatch")
print("  💬 Spoken Bro sample (\(spokenBroSample.count) chars): \(spokenBroSample)")

let casualNonStego = "刚下楼拿了个外卖 今天外头风还挺大的"
assertTrue(
    engine.analyzeForMultiProfile(casualNonStego, profiles: allProfiles, preferredProfileID: profileSpokenLife.id) == .needsEncryption(casualNonStego),
    "Ordinary non-stego WeChat speech must not false-positive decrypt"
)

let formalPeriodPlain = "今天下午三点开会。大家记得准时参加。"
assertTrue(
    engine.analyzeForMultiProfile(formalPeriodPlain, profiles: allProfiles, preferredProfileID: profileSpokenLife.id) == .needsEncryption(formalPeriodPlain),
    "Ordinary sentence with periods must return .needsEncryption"
)
let formalEnc = try engine.encrypt(formalPeriodPlain, using: profileSpokenLife)
assertTrue(try engine.decrypt(formalEnc, passphrase: profileSpokenLife.passphrase) == formalPeriodPlain, "Plaintext periods must round-trip losslessly")

// Multi-core parallel chunking + ordered streaming verification + live E2E benchmark (after prewarming Argon2id cache, matching runtime app)
engine.prewarm(profiles: allProfiles)
let longEssay = "明早九点半在二号会议室对齐新版接口的灰度切流方案，记得提前把压测报告和回滚脚本发到群里。另外下午三点客户那边要过一遍验收清单，老张和前端同学先把权限校验的边界用例再跑一轮确认没问题。晚上大家不用加班早点回去休息，周末如果天气不错咱们再去江边骑车透透气顺便尝尝那家新开的潮汕牛肉火锅。刚才看了一眼线上监控各项读写延迟和容器内存指标都很平稳，剩余百分之三十的流量可以按原计划在明天低峰期全部切完。"
var encStreamChunks: [String] = []
let tEnc0 = CFAbsoluteTimeGetCurrent()
let longSpoken = try engine.encrypt(longEssay, using: profileSpokenTech, onStreamDelta: { delta in
    encStreamChunks.append(delta)
})
let longEncMs = (CFAbsoluteTimeGetCurrent() - tEnc0) * 1000.0
assertTrue(encStreamChunks.count >= 4, "Expected >= 4 streaming encryption deltas on long essay, got \(encStreamChunks.count)")
assertTrue(encStreamChunks.joined() == longSpoken, "Streaming encryption deltas must concatenate to exact final string")
assertTrue(longSpoken.count <= Int(Double(longEssay.count) * 2.2), "Long essay spoken expansion must stay compact (got \(longSpoken.count) chars for \(longEssay.count) chars)")

var decPartials: [String] = []
let tDec0 = CFAbsoluteTimeGetCurrent()
let longAnalysis = engine.analyzeForMultiProfile(
    longSpoken,
    profiles: allProfiles,
    preferredProfileID: profileDefault.id,
    onPartialDecrypted: { partial, _ in
        decPartials.append(partial)
    }
)
let longDecMs = (CFAbsoluteTimeGetCurrent() - tDec0) * 1000.0
assertTrue(
    longAnalysis == .decrypted(MatchedDecryption(plaintext: longEssay, profile: profileSpokenTech)),
    "WSP2 spoken decryption mismatch"
)
assertTrue(!decPartials.isEmpty && decPartials.last == longEssay, "Expected decrypted partial ending at full plaintext")

let tShort0 = CFAbsoluteTimeGetCurrent()
let shortSp = try engine.encrypt("今晚老地方见，别迟到！", using: profileSpokenLife)
let shortEncMs = (CFAbsoluteTimeGetCurrent() - tShort0) * 1000.0
let tShortDec0 = CFAbsoluteTimeGetCurrent()
let shortDec = engine.analyzeForMultiProfile(shortSp, profiles: allProfiles, preferredProfileID: profileSpokenLife.id)
let shortDecMs = (CFAbsoluteTimeGetCurrent() - tShortDec0) * 1000.0
assertTrue(shortDec == .decrypted(MatchedDecryption(plaintext: "今晚老地方见，别迟到！", profile: profileSpokenLife)), "Short spoken benchmark round-trip failed")

print(String(format: "  ⚡ E2E Speed: 11-char (%d chars) Enc=%.2f ms / Dec=%.2f ms | %d-char (%d chars, %.2fx) Enc=%.2f ms / Dec=%.2f ms",
             shortSp.count, shortEncMs, shortDecMs, longEssay.count, longSpoken.count, Double(longSpoken.count) / Double(longEssay.count), longEncMs, longDecMs))

print("\n🎉 All 9 Whisper v2.1 (ChaCha20-Poly1305 + ChaCha20-SIV + High-Density WSP2 Spoken Stego + Streaming) self-tests passed!")
