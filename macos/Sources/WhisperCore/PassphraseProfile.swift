import Foundation
import Security

/// Outer text disguise presentation for encrypted `SaltedBitStream` packets.
/// All styles wrap the exact same `Argon2id + HKDF-SHA256 + ChaCha20-Poly1305` payload
/// and are automatically recognized by the receiver regardless of sender style.
public enum EncodingStyle: String, Codable, CaseIterable, Equatable, Sendable {
    case spokenLife = "spoken_life"
    case spokenTech = "spoken_tech"
    case spokenBro = "spoken_bro"
    case hanziDot = "hanzi_dot"
    case hanziStealth = "hanzi_stealth"
    case mojibake = "mojibake"
    case techToken = "tech_token"
    case emoji = "emoji"

    public var isSpokenStyle: Bool {
        switch self {
        case .spokenLife, .spokenTech, .spokenBro:
            return true
        default:
            return false
        }
    }

    public var personaTokenId: Int32 {
        switch self {
        case .spokenLife: return 4
        case .spokenTech: return 5
        case .spokenBro:  return 6
        default:          return 0
        }
    }

    public var displayName: String {
        switch self {
        case .spokenLife: return "自然口语 · 日常亲友"
        case .spokenTech: return "自然口语 · 职场技术"
        case .spokenBro: return "自然口语 · 兄弟闲聊"
        case .hanziDot: return "纯汉字 · 经典标记"
        case .hanziStealth: return "纯汉字 · 极简无前缀"
        case .mojibake: return "乱码风格 · U+FFFD"
        case .techToken: return "技术参数 · tk_ 字符串"
        case .emoji: return "趣味表情 · Emoji"
        }
    }

    public var shortBadge: String {
        switch self {
        case .spokenLife: return "口语·日常"
        case .spokenTech: return "口语·职场"
        case .spokenBro: return "口语·闲聊"
        case .hanziDot: return "·汉字"
        case .hanziStealth: return "无·"
        case .mojibake: return "乱码"
        case .techToken: return "tk_"
        case .emoji: return "表情"
        }
    }

    public var subtitle: String {
        switch self {
        case .spokenLife: return "日常生活口语 · 自动识别"
        case .spokenTech: return "办公技术口语 · 自动识别"
        case .spokenBro: return "朋友闲聊口语 · 自动识别"
        case .hanziDot: return "带「·」汉字 · 自动识别"
        case .hanziStealth: return "无「·」纯汉字 · 自动识别"
        case .mojibake: return "GBK 错码风格 · 自动识别"
        case .techToken: return "tk_ 参数串 · 双击全选"
        case .emoji: return "日常 Emoji 串 · 自动识别"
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
