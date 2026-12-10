import Foundation
import Security

public struct PassphraseProfile: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var name: String
    public var passphrase: String
    public var hideDotPrefix: Bool

    public init(
        id: UUID = UUID(),
        name: String,
        passphrase: String,
        hideDotPrefix: Bool = false
    ) {
        self.id = id
        self.name = name
        self.passphrase = passphrase
        self.hideDotPrefix = hideDotPrefix
    }

    private enum CodingKeys: String, CodingKey {
        case id
        case name
        case passphrase
        case hideDotPrefix
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        self.id = try container.decode(UUID.self, forKey: .id)
        self.name = try container.decode(String.self, forKey: .name)
        self.passphrase = try container.decode(String.self, forKey: .passphrase)
        self.hideDotPrefix = try container.decodeIfPresent(Bool.self, forKey: .hideDotPrefix) ?? false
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
            hideDotPrefix: false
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
