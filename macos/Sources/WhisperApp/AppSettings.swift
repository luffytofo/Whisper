import Foundation
import Carbon
import AppKit
import WhisperCore

private struct LegacyProfileMetadata: Codable {
    var id: UUID
    var name: String
    var hideDotPrefix: Bool
}

public final class AppSettings: ObservableObject {
    public static let shared = AppSettings()

    private let defaults = UserDefaults.standard
    private enum Keys {
        static let legacyProfileMetadataV2 = "whisper.profiles.meta.v2"
        static let selectedProfileID = "whisper.selectedProfileID.v1"
        static let hotKeyCode = "whisper.hotkey.code.v1"
        static let hotKeyModifiers = "whisper.hotkey.modifiers.v1"
    }

    private var vaultSaveWorkItem: DispatchWorkItem?

    @Published public var profiles: [PassphraseProfile] {
        didSet {
            scheduleVaultSave()
            if !profiles.contains(where: { $0.id == selectedProfileID }), let first = profiles.first {
                selectedProfileID = first.id
            }
            onProfilesChanged?()
        }
    }

    @Published public var selectedProfileID: UUID {
        didSet {
            defaults.set(selectedProfileID.uuidString, forKey: Keys.selectedProfileID)
        }
    }

    @Published public var hotKeyCode: UInt32 {
        didSet {
            defaults.set(Int(hotKeyCode), forKey: Keys.hotKeyCode)
            onHotKeyChanged?()
        }
    }

    @Published public var hotKeyModifiers: UInt32 {
        didSet {
            defaults.set(Int(hotKeyModifiers), forKey: Keys.hotKeyModifiers)
            onHotKeyChanged?()
        }
    }

    @Published public var isRecordingShortcut: Bool = false {
        didSet {
            if isRecordingShortcut != oldValue {
                onHotKeyChanged?()
            }
        }
    }

    @Published public var activeSettingsTab: Int = 0

    public var onHotKeyChanged: (() -> Void)?
    public var onProfilesChanged: (() -> Void)?

    public static let defaultKeyCode = UInt32(kVK_ANSI_E)
    public static let defaultModifiers = UInt32(controlKey | shiftKey)

    private init() {
        let loadedProfiles: [PassphraseProfile]
        var needsInitialVaultSave = false

        if let vaultProfiles = DeviceVaultStore.loadProfiles(), !vaultProfiles.isEmpty {
            loadedProfiles = vaultProfiles
        } else if let legacyMetaData = defaults.data(forKey: Keys.legacyProfileMetadataV2),
                  let metas = try? JSONDecoder().decode([LegacyProfileMetadata].self, from: legacyMetaData),
                  !metas.isEmpty {
            // One-time migration from UserDefaults metadata without touching macOS Keychain
            loadedProfiles = metas.map { meta in
                PassphraseProfile(
                    id: meta.id,
                    name: meta.name,
                    passphrase: SaltedCrypto.defaultPassphrase,
                    hideDotPrefix: meta.hideDotPrefix
                )
            }
            needsInitialVaultSave = true
        } else {
            loadedProfiles = [PassphraseProfile.makeDefault()]
            needsInitialVaultSave = true
        }

        let initialSelectedID: UUID
        if let rawID = defaults.string(forKey: Keys.selectedProfileID),
           let parsedID = UUID(uuidString: rawID),
           loadedProfiles.contains(where: { $0.id == parsedID }) {
            initialSelectedID = parsedID
        } else {
            initialSelectedID = loadedProfiles[0].id
        }

        self.profiles = loadedProfiles
        self.selectedProfileID = initialSelectedID

        if defaults.object(forKey: Keys.hotKeyCode) != nil {
            self.hotKeyCode = UInt32(defaults.integer(forKey: Keys.hotKeyCode))
        } else {
            self.hotKeyCode = Self.defaultKeyCode
        }

        if defaults.object(forKey: Keys.hotKeyModifiers) != nil {
            self.hotKeyModifiers = UInt32(defaults.integer(forKey: Keys.hotKeyModifiers))
        } else {
            self.hotKeyModifiers = Self.defaultModifiers
        }

        // Scrub legacy plaintext metadata from UserDefaults .plist
        defaults.removeObject(forKey: Keys.legacyProfileMetadataV2)
        if needsInitialVaultSave {
            _ = DeviceVaultStore.saveProfiles(loadedProfiles)
        }
    }

    private func scheduleVaultSave() {
        vaultSaveWorkItem?.cancel()
        let snapshot = profiles
        let item = DispatchWorkItem { [weak self] in
            self?.vaultSaveWorkItem = nil
            DeviceVaultStore.saveProfiles(snapshot)
        }
        vaultSaveWorkItem = item
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25, execute: item)
    }

    public func flushPendingSaves() {
        if let pending = vaultSaveWorkItem {
            pending.cancel()
            vaultSaveWorkItem = nil
            DeviceVaultStore.saveProfiles(profiles)
        }
    }

    public var selectedProfile: PassphraseProfile {
        profiles.first(where: { $0.id == selectedProfileID }) ?? profiles[0]
    }

    public func selectProfile(_ id: UUID) {
        guard profiles.contains(where: { $0.id == id }) else { return }
        if selectedProfileID != id {
            selectedProfileID = id
        }
    }

    @discardableResult
    public func addProfile(name: String? = nil, passphrase: String? = nil) -> PassphraseProfile {
        let profileName = name ?? "分组 \(profiles.count + 1)"
        let profilePass = passphrase ?? PassphraseProfile.generateHighEntropyKey()
        let newProfile = PassphraseProfile(name: profileName, passphrase: profilePass, hideDotPrefix: false)
        profiles.append(newProfile)
        selectedProfileID = newProfile.id
        return newProfile
    }

    public func deleteProfile(id: UUID) {
        guard profiles.count > 1 else { return }
        profiles.removeAll { $0.id == id }
        if selectedProfileID == id, let first = profiles.first {
            selectedProfileID = first.id
        }
    }

    public func resetDefaultProfile() {
        if let idx = profiles.firstIndex(where: { $0.id == selectedProfileID }) {
            profiles[idx].passphrase = SaltedCrypto.defaultPassphrase
        } else if !profiles.isEmpty {
            profiles[0].passphrase = SaltedCrypto.defaultPassphrase
        }
    }

    public func resetHotKeyToDefault() {
        hotKeyCode = Self.defaultKeyCode
        hotKeyModifiers = Self.defaultModifiers
    }

    public var hotKeyDisplayString: String {
        Self.formatShortcut(keyCode: hotKeyCode, carbonModifiers: hotKeyModifiers)
    }

    public static func carbonModifiers(from flags: NSEvent.ModifierFlags) -> UInt32 {
        var result: UInt32 = 0
        if flags.contains(.control) { result |= UInt32(controlKey) }
        if flags.contains(.option) { result |= UInt32(optionKey) }
        if flags.contains(.shift) { result |= UInt32(shiftKey) }
        if flags.contains(.command) { result |= UInt32(cmdKey) }
        return result
    }

    public static func formatShortcut(keyCode: UInt32, carbonModifiers: UInt32) -> String {
        var s = ""
        if (carbonModifiers & UInt32(controlKey)) != 0 { s += "⌃" }
        if (carbonModifiers & UInt32(optionKey)) != 0 { s += "⌥" }
        if (carbonModifiers & UInt32(shiftKey)) != 0 { s += "⇧" }
        if (carbonModifiers & UInt32(cmdKey)) != 0 { s += "⌘" }
        s += keyName(for: keyCode)
        return s
    }

    public static func keyName(for keyCode: UInt32) -> String {
        let map: [UInt32: String] = [
            UInt32(kVK_ANSI_A): "A", UInt32(kVK_ANSI_B): "B", UInt32(kVK_ANSI_C): "C",
            UInt32(kVK_ANSI_D): "D", UInt32(kVK_ANSI_E): "E", UInt32(kVK_ANSI_F): "F",
            UInt32(kVK_ANSI_G): "G", UInt32(kVK_ANSI_H): "H", UInt32(kVK_ANSI_I): "I",
            UInt32(kVK_ANSI_J): "J", UInt32(kVK_ANSI_K): "K", UInt32(kVK_ANSI_L): "L",
            UInt32(kVK_ANSI_M): "M", UInt32(kVK_ANSI_N): "N", UInt32(kVK_ANSI_O): "O",
            UInt32(kVK_ANSI_P): "P", UInt32(kVK_ANSI_Q): "Q", UInt32(kVK_ANSI_R): "R",
            UInt32(kVK_ANSI_S): "S", UInt32(kVK_ANSI_T): "T", UInt32(kVK_ANSI_U): "U",
            UInt32(kVK_ANSI_V): "V", UInt32(kVK_ANSI_W): "W", UInt32(kVK_ANSI_X): "X",
            UInt32(kVK_ANSI_Y): "Y", UInt32(kVK_ANSI_Z): "Z",
            UInt32(kVK_ANSI_0): "0", UInt32(kVK_ANSI_1): "1", UInt32(kVK_ANSI_2): "2",
            UInt32(kVK_ANSI_3): "3", UInt32(kVK_ANSI_4): "4", UInt32(kVK_ANSI_5): "5",
            UInt32(kVK_ANSI_6): "6", UInt32(kVK_ANSI_7): "7", UInt32(kVK_ANSI_8): "8",
            UInt32(kVK_ANSI_9): "9",
            UInt32(kVK_Space): "Space",
            UInt32(kVK_Return): "↩",
            UInt32(kVK_Tab): "⇥",
            UInt32(kVK_ANSI_Slash): "/",
            UInt32(kVK_ANSI_Semicolon): ";",
            UInt32(kVK_ANSI_Quote): "'",
            UInt32(kVK_ANSI_LeftBracket): "[",
            UInt32(kVK_ANSI_RightBracket): "]",
            UInt32(kVK_ANSI_Grave): "`"
        ]
        return map[keyCode] ?? "Key(\(keyCode))"
    }
}
