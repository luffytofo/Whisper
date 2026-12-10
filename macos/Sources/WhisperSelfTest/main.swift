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
}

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
    print("  ✅ 无 · 隐蔽模式 + @提及加密后：\(enc1Stealth)")
} else {
    assertTrue(false, "Failed stealth @张三 test")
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
var cipherChars = Array(try engine.encrypt("机密指令：今晚九点出发"))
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
let profileDefault = PassphraseProfile(name: "默认通用", passphrase: SaltedCrypto.defaultPassphrase, hideDotPrefix: false)
let profileFriends = PassphraseProfile(name: "老友群", passphrase: "wsp-ABCDEFG-HJKLMNP-QRSTUVW-2345678", hideDotPrefix: false)
let profileStealth = PassphraseProfile(name: "隐蔽审查组", passphrase: "stealth-custom-passphrase", hideDotPrefix: true)
let allProfiles = [profileDefault, profileFriends, profileStealth]

for targetProfile in allProfiles {
    let plain = "测试分组「\(targetProfile.name)」今晚老地方见！"
    let inputWithAt = "@张三\(wxSpace)\(plain)"
    let enc = try engine.encrypt(inputWithAt, using: targetProfile)
    if targetProfile.hideDotPrefix {
        assertTrue(!enc.contains("·"), "Stealth profile should omit · prefix")
    } else {
        assertTrue(enc.hasPrefix("@张三\(wxSpace)·"), "Standard profile should include · prefix")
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
let v1HanziDot = HanziCodec.encode(stream: v1Stream, includePrefix: true)
let v1HanziNoDot = HanziCodec.encode(stream: v1Stream, includePrefix: false)
assertTrue(try engine.decrypt(v1HanziDot, passphrase: v1Pass) == v1Plain, "Vector 1 dot decrypt failed")
assertTrue(try engine.decrypt(v1HanziNoDot, passphrase: v1Pass) == v1Plain, "Vector 1 no-dot decrypt failed")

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
let v2HanziDot = HanziCodec.encode(stream: v2Stream, includePrefix: true)
let v2HanziNoDot = HanziCodec.encode(stream: v2Stream, includePrefix: false)
assertTrue(try engine.decrypt(v2HanziDot, passphrase: v2Pass) == v2Plain, "Vector 2 dot decrypt failed")
assertTrue(try engine.decrypt(v2HanziNoDot, passphrase: v2Pass) == v2Plain, "Vector 2 no-dot decrypt failed")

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
}

struct VectorFile: Codable, Equatable {
    let protocolVersion: String
    let argon2id: [String: String]
    let vectors: [VectorEntry]
}

let generatedFile = VectorFile(
    protocolVersion: "Whisper.v1",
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
            hanziNoDot: v1HanziNoDot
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
            hanziNoDot: v2HanziNoDot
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

print("\n🎉 All 8 Whisper v1 (ChaCha20-Poly1305 + Argon2id + Stealth + @mention) self-tests passed!")
