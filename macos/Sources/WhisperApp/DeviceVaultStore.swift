import Foundation
import IOKit
import CryptoKit
import WhisperCore

/// Hardware-bound encrypted vault (`~/Library/Application Support/com.whisper.macos/vault.v1.bin`):
/// - Derives a per-device vault key via `HKDF-SHA256` from the host Mac's hardware `IOPlatformUUID`.
/// - Encrypts the entire `[PassphraseProfile]` JSON payload (names + passphrases + flags) with
///   `ChaCha20-Poly1305` (random 16B file salt + 12B CSPRNG nonce + 16B Poly1305 tag).
/// - Eliminates macOS Keychain password prompts across Ad-hoc signed app updates while leaving zero
///   plaintext on disk and preventing vault files copied to another Mac from decrypting.
public enum DeviceVaultStore {
    private static let magic = Data([0x57, 0x53, 0x50, 0x56]) // "WSPV"
    private static let formatVersion: UInt8 = 0x01
    private static let fileSaltLength = 16
    private static let nonceLength = 12
    private static let tagLength = 16
    private static let headerAADLength = 4 + 1 + fileSaltLength // 21 bytes
    private static let hkdfInfo = Data("Whisper.DeviceVault.v1.ChaCha20Poly1305".utf8)

    private static var vaultDirectoryURL: URL {
        if let customPath = ProcessInfo.processInfo.environment["WHISPER_VAULT_PATH"], !customPath.isEmpty {
            return URL(fileURLWithPath: customPath).deletingLastPathComponent()
        }
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support", isDirectory: true)
        return base.appendingPathComponent("com.whisper.macos", isDirectory: true)
    }

    public static var vaultFileURL: URL {
        if let customPath = ProcessInfo.processInfo.environment["WHISPER_VAULT_PATH"], !customPath.isEmpty {
            return URL(fileURLWithPath: customPath)
        }
        return vaultDirectoryURL.appendingPathComponent("vault.v1.bin", isDirectory: false)
    }

    public static func loadProfiles() -> [PassphraseProfile]? {
        guard let data = try? Data(contentsOf: vaultFileURL) else {
            return nil
        }

        let minLength = headerAADLength + nonceLength + 2 + tagLength // at least "[]" (2B) ciphertext
        guard data.count >= minLength else {
            return nil
        }

        let base = data.startIndex
        guard Data(data[base..<(base + 4)]) == magic,
              data[base + 4] == formatVersion else {
            return nil
        }

        let fileSalt = Data(data[(base + 5)..<(base + headerAADLength)])
        let aad = Data(data[base..<(base + headerAADLength)])
        let nonceData = Data(data[(base + headerAADLength)..<(base + headerAADLength + nonceLength)])
        let ctStart = base + headerAADLength + nonceLength
        let tagStart = data.endIndex - tagLength
        guard tagStart > ctStart else {
            return nil
        }

        let ciphertext = Data(data[ctStart..<tagStart])
        let tag = Data(data[tagStart..<data.endIndex])

        let vaultKey = deriveVaultKey(fileSalt: fileSalt)
        guard let nonce = try? ChaChaPoly.Nonce(data: nonceData),
              let box = try? ChaChaPoly.SealedBox(nonce: nonce, ciphertext: ciphertext, tag: tag),
              let plaintext = try? ChaChaPoly.open(box, using: vaultKey, authenticating: aad),
              let decoded = try? JSONDecoder().decode([PassphraseProfile].self, from: plaintext),
              !decoded.isEmpty else {
            return nil
        }

        return decoded
    }

    @discardableResult
    public static func saveProfiles(_ profiles: [PassphraseProfile]) -> Bool {
        guard let json = try? JSONEncoder().encode(profiles),
              let fileSalt = try? SaltedCrypto.randomBytes(count: fileSaltLength),
              let nonceData = try? SaltedCrypto.randomBytes(count: nonceLength),
              let nonce = try? ChaChaPoly.Nonce(data: nonceData) else {
            return false
        }

        var aad = Data(capacity: headerAADLength)
        aad.append(magic)
        aad.append(formatVersion)
        aad.append(fileSalt)

        let vaultKey = deriveVaultKey(fileSalt: fileSalt)
        guard let sealed = try? ChaChaPoly.seal(json, using: vaultKey, nonce: nonce, authenticating: aad) else {
            return false
        }

        var packet = Data(capacity: headerAADLength + nonceLength + sealed.ciphertext.count + sealed.tag.count)
        packet.append(aad)
        packet.append(nonceData)
        packet.append(sealed.ciphertext)
        packet.append(sealed.tag)

        let fm = FileManager.default
        let dirURL = vaultDirectoryURL
        do {
            try fm.createDirectory(
                at: dirURL,
                withIntermediateDirectories: true,
                attributes: [.posixPermissions: 0o700]
            )
            try fm.setAttributes([.posixPermissions: 0o700], ofItemAtPath: dirURL.path)
            try packet.write(to: vaultFileURL, options: .atomic)
            try fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: vaultFileURL.path)
            return true
        } catch {
            NSLog("[Whisper] DeviceVaultStore save failed: %@", error.localizedDescription)
            return false
        }
    }

    // MARK: - Hardware-Bound Key Derivation

    private static func deriveVaultKey(fileSalt: Data) -> SymmetricKey {
        let ikmSource = "Whisper.DeviceVault.v1.IKM|\(hardwarePlatformUUID())"
        let ikmDigest = SHA256.hash(data: Data(ikmSource.utf8))
        return HKDF<SHA256>.deriveKey(
            inputKeyMaterial: SymmetricKey(data: Data(ikmDigest)),
            salt: fileSalt,
            info: hkdfInfo,
            outputByteCount: 32
        )
    }

    public static func hardwarePlatformUUID() -> String {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPlatformExpertDevice"))
        if service != 0 {
            defer { IOObjectRelease(service) }
            if let cfProp = IORegistryEntryCreateCFProperty(
                service,
                kIOPlatformUUIDKey as CFString,
                kCFAllocatorDefault,
                0
            )?.takeRetainedValue() as? String,
               !cfProp.isEmpty {
                return cfProp
            }
        }
        return Host.current().localizedName ?? "whisper-macos-fallback-device"
    }
}
