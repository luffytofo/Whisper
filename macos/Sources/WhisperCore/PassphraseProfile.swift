import Foundation
import Security

/// Outer text disguise presentation for encrypted `SaltedBitStream` packets.
/// All styles wrap the exact same `Argon2id + HKDF-SHA256 + ChaCha20-Poly1305` payload
/// and are automatically recognized by the receiver regardless of sender style.
public enum EncodingStyle: String, Codable, CaseIterable, Equatable, Sendable {
    case hanziDot = "hanzi_dot"
    case hanziStealth = "hanzi_stealth"
    case mojibake = "mojibake"
    case techToken = "tech_token"
    case emoji = "emoji"

    public var displayName: String {
        switch self {
        case .hanziDot: return "纯汉字 · 经典标记"
        case .hanziStealth: return "纯汉字 · 隐蔽无前缀"
        case .mojibake: return "仿真乱码 · U+FFFD"
        case .techToken: return "技术参数 · tk_ Token"
        case .emoji: return "日常表情串 · Emoji"
        }
    }

    public var shortBadge: String {
        switch self {
        case .hanziDot: return "·汉字"
        case .hanziStealth: return "无·"
        case .mojibake: return "乱码"
        case .techToken: return "tk_"
        case .emoji: return "表情"
        }
    }

    public var subtitle: String {
        switch self {
        case .hanziDot: return "开头带「·」+ 端正汉字（最短 26 字）· 接收全自动识别"
        case .hanziStealth: return "无「·」纯汉字（最短 25 字，防前缀特征）· 接收全自动识别"
        case .mojibake: return "真实 GBK 损坏乱码（锘 / 锟斤拷 / \u{FFFD}）· 接收全自动识别"
        case .techToken: return "伪装接口参数 tk_…（双击整段全选）· 接收全自动识别"
        case .emoji: return "纯日常 Emoji 表情串（最短 36 个）· 接收全自动识别"
        }
    }
}

public struct PassphraseProfile: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var name: String
    public var passphrase: String
    public var encodingStyle: EncodingStyle

    public var hideDotPrefix: Bool {
        get { encodingStyle == .hanziStealth }
        set { encodingStyle = newValue ? .hanziStealth : .hanziDot }
    }

    public init(
        id: UUID = UUID(),
        name: String,
        passphrase: String,
        encodingStyle: EncodingStyle
    ) {
        self.id = id
        self.name = name
        self.passphrase = passphrase
        self.encodingStyle = encodingStyle
    }

    public init(
        id: UUID = UUID(),
        name: String,
        passphrase: String,
        hideDotPrefix: Bool = false
    ) {
        self.id = id
        self.name = name
        self.passphrase = passphrase
        self.encodingStyle = hideDotPrefix ? .hanziStealth : .hanziDot
    }

    private enum CodingKeys: String, CodingKey {
        case id
        case name
        case passphrase
        case encodingStyle
        case hideDotPrefix
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        self.id = try container.decode(UUID.self, forKey: .id)
        self.name = try container.decode(String.self, forKey: .name)
        self.passphrase = try container.decode(String.self, forKey: .passphrase)
        if let rawStyle = try container.decodeIfPresent(String.self, forKey: .encodingStyle),
           let parsedStyle = EncodingStyle(rawValue: rawStyle) {
            self.encodingStyle = parsedStyle
        } else {
            let legacyHide = try container.decodeIfPresent(Bool.self, forKey: .hideDotPrefix) ?? false
            self.encodingStyle = legacyHide ? .hanziStealth : .hanziDot
        }
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: CodingKeys.self)
        try container.encode(id, forKey: .id)
        try container.encode(name, forKey: .name)
        try container.encode(passphrase, forKey: .passphrase)
        try container.encode(encodingStyle.rawValue, forKey: .encodingStyle)
        try container.encode(hideDotPrefix, forKey: .hideDotPrefix)
    }

    public var isPublicDefault: Bool {
        passphrase.isEmpty || passphrase == SaltedCrypto.defaultPassphrase
    }

    public var hasHighEntropyKeyFormat: Bool {
        passphrase.hasPrefix("wsp-") && passphrase.count >= 31
    }

    public static func makeDefault() -> PassphraseProfile {
        PassphraseProfile(
            name: "默认通用",
            passphrase: SaltedCrypto.defaultPassphrase,
            encodingStyle: .hanziDot
        )
    }

    /// Generates an unbiased 140-bit CSPRNG key using hardware randomness (`SecRandomCopyBytes`)
    /// formatted in 32-character Crockford Base32 (`wsp-XXXXXXX-XXXXXXX-XXXXXXX-XXXXXXX`).
    public static func generateHighEntropyKey() -> String {
        let alphabet = Array("ABCDEFGHJKLMNPQRSTUVWXYZ23456789") // 32 unambiguous characters (5 bits/char)
        let charCount = 28 // 28 * 5 = 140 bits of hardware CSPRNG entropy
        var randomBytes = [UInt8](repeating: 0, count: charCount)
        let status = SecRandomCopyBytes(kSecRandomDefault, charCount, &randomBytes)

        var body = ""
        body.reserveCapacity(charCount + 3)

        for i in 0..<charCount {
            let idx: Int
            if status == errSecSuccess {
                idx = Int(randomBytes[i] & 0x1F)
            } else {
                idx = Int(UInt8.random(in: 0..<32))
            }
            if i > 0 && i % 7 == 0 {
                body.append("-")
            }
            body.append(alphabet[idx])
        }
        return "wsp-\(body)"
    }

    public static func generateReadablePassphrase() -> String {
        generateHighEntropyKey()
    }
}
