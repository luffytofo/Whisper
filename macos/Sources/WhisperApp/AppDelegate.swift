import Foundation
import AppKit
import SwiftUI
import WhisperCore

public final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var statusItem: NSStatusItem!
    private let hotKeyManager = HotKeyManager()
    private let floatingPanel = FloatingPanelController()
    private let engine = WhisperEngine()
    private let settings = AppSettings.shared
    private let prewarmQueue = DispatchQueue(label: "com.whisper.macos.argon2-prewarm", qos: .utility)
    private let cryptoWorkQueue = DispatchQueue(label: "com.whisper.macos.crypto-work", qos: .userInitiated)
    private var prewarmDebounceItem: DispatchWorkItem?

    private var settingsWindow: NSWindow?
    private var isProcessingHotKey = false

    private var statusMenuItem: NSMenuItem?
    private var permissionMenuItem: NSMenuItem?
    private var profilesMenuItem: NSMenuItem?
    private var updateMenuItem: NSMenuItem?

    public func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
        installStandardMainMenu()
        setupStatusBar()
        syncHotKeyRegistration()

        settings.onHotKeyChanged = { [weak self] in
            self?.syncHotKeyRegistration()
            self?.refreshMenuState()
        }
        settings.onProfilesChanged = { [weak self] in
            self?.schedulePrewarm(immediate: false)
        }
        schedulePrewarm(immediate: true)

        DispatchQueue.main.asyncAfter(deadline: .now() + 4.0) {
            UpdateManager.shared.checkForUpdates(silent: true)
        }

        if !SystemTextBridge.isAccessibilityTrusted(prompt: false) {
            SystemTextBridge.resetStaleAccessibilityPermission { [weak self] in
                _ = SystemTextBridge.isAccessibilityTrusted(prompt: true)
                self?.openSettings(tab: 0)
            }
        }
    }

    public func applicationWillTerminate(_ notification: Notification) {
        hotKeyManager.unregister()
        floatingPanel.dismiss()
        settings.flushPendingSaves()
    }

    // MARK: - Standard Hidden MainMenu (Enables ⌘C, ⌘V, ⌘X, ⌘A, ⌘Z, ⌘W, ⌘Q in Windows)

    private func installStandardMainMenu() {
        let mainMenu = NSMenu()

        let appMenuItem = NSMenuItem()
        mainMenu.addItem(appMenuItem)
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "偏好设置...", action: #selector(openSettingsMenu), keyEquivalent: ",")
        appMenu.addItem(NSMenuItem.separator())
        appMenu.addItem(withTitle: "关闭窗口", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        appMenu.addItem(withTitle: "退出 Whisper", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appMenuItem.submenu = appMenu

        let editMenuItem = NSMenuItem()
        mainMenu.addItem(editMenuItem)
        let editMenu = NSMenu(title: "编辑")
        editMenu.addItem(withTitle: "撤销", action: Selector(("undo:")), keyEquivalent: "z")
        let redoItem = NSMenuItem(title: "重做", action: Selector(("redo:")), keyEquivalent: "Z")
        redoItem.keyEquivalentModifierMask = [.command, .shift]
        editMenu.addItem(redoItem)
        editMenu.addItem(NSMenuItem.separator())
        editMenu.addItem(withTitle: "剪切", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        editMenu.addItem(withTitle: "复制", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        editMenu.addItem(withTitle: "粘贴", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        editMenu.addItem(withTitle: "全选", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editMenuItem.submenu = editMenu

        NSApp.mainMenu = mainMenu
    }

    // MARK: - Status Bar Setup

    private func setupStatusBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem.button {
            button.image = Self.makeWhisperMenuBarIcon()
            button.toolTip = "Whisper"
        }

        let menu = NSMenu()
        menu.delegate = self

        let statusLine = NSMenuItem(title: "", action: nil, keyEquivalent: "")
        statusLine.isEnabled = false
        menu.addItem(statusLine)
        self.statusMenuItem = statusLine

        let permItem = NSMenuItem(title: "⚠️ 开启辅助功能权限...", action: #selector(requestAccessibility), keyEquivalent: "")
        permItem.target = self
        menu.addItem(permItem)
        self.permissionMenuItem = permItem

        let profilesItem = NSMenuItem(title: "默认加密分组", action: nil, keyEquivalent: "")
        profilesItem.submenu = NSMenu()
        menu.addItem(profilesItem)
        self.profilesMenuItem = profilesItem

        menu.addItem(NSMenuItem.separator())

        let settingsItem = NSMenuItem(title: "通用设置...", action: #selector(openSettingsMenu), keyEquivalent: ",")
        settingsItem.target = self
        menu.addItem(settingsItem)

        let groupsItem = NSMenuItem(title: "口令分组管理...", action: #selector(openGroupsMenu), keyEquivalent: "g")
        groupsItem.target = self
        menu.addItem(groupsItem)

        let playgroundItem = NSMenuItem(title: "打开试炼场...", action: #selector(openPlaygroundMenu), keyEquivalent: "t")
        playgroundItem.target = self
        menu.addItem(playgroundItem)

        let updItem = NSMenuItem(title: "检查更新...", action: #selector(checkOrApplyUpdateMenu), keyEquivalent: "")
        updItem.target = self
        menu.addItem(updItem)
        self.updateMenuItem = updItem

        menu.addItem(NSMenuItem.separator())

        let quitItem = NSMenuItem(title: "退出 Whisper", action: #selector(quitApp), keyEquivalent: "q")
        quitItem.target = self
        menu.addItem(quitItem)

        statusItem.menu = menu
        refreshMenuState()
    }

    private static func makeWhisperMenuBarIcon() -> NSImage {
        let size = NSSize(width: 18, height: 18)
        let image = NSImage(size: size, flipped: false) { _ in
            NSColor.black.setStroke()
            NSColor.black.setFill()

            let bubble = NSBezierPath()
            let r: CGFloat = 4.2
            let left: CGFloat = 2.0
            let right: CGFloat = 16.0
            let bottom: CGFloat = 4.2
            let top: CGFloat = 15.2

            bubble.move(to: NSPoint(x: left + r, y: top))
            bubble.line(to: NSPoint(x: right - r, y: top))
            bubble.appendArc(withCenter: NSPoint(x: right - r, y: top - r), radius: r, startAngle: 90, endAngle: 0, clockwise: true)
            bubble.line(to: NSPoint(x: right, y: bottom + r))
            bubble.appendArc(withCenter: NSPoint(x: right - r, y: bottom + r), radius: r, startAngle: 0, endAngle: -90, clockwise: true)
            bubble.line(to: NSPoint(x: 7.4, y: bottom))
            bubble.line(to: NSPoint(x: 4.5, y: 1.9))
            bubble.line(to: NSPoint(x: 4.9, y: bottom))
            bubble.line(to: NSPoint(x: left + r, y: bottom))
            bubble.appendArc(withCenter: NSPoint(x: left + r, y: bottom + r), radius: r, startAngle: -90, endAngle: -180, clockwise: true)
            bubble.line(to: NSPoint(x: left, y: top - r))
            bubble.appendArc(withCenter: NSPoint(x: left + r, y: top - r), radius: r, startAngle: 180, endAngle: 90, clockwise: true)
            bubble.close()

            bubble.lineWidth = 1.45
            bubble.lineJoinStyle = .round
            bubble.stroke()

            let barSpecs: [(x: CGFloat, halfH: CGFloat)] = [
                (6.4, 1.5),
                (9.0, 2.7),
                (11.6, 1.8)
            ]
            let midY: CGFloat = 9.7
            for bar in barSpecs {
                let p = NSBezierPath()
                p.move(to: NSPoint(x: bar.x, y: midY - bar.halfH))
                p.line(to: NSPoint(x: bar.x, y: midY + bar.halfH))
                p.lineWidth = 1.45
                p.lineCapStyle = .round
                p.stroke()
            }
            return true
        }
        image.isTemplate = true
        return image
    }

    public func menuWillOpen(_ menu: NSMenu) {
        refreshMenuState()
    }

    private func refreshMenuState() {
        let trusted = SystemTextBridge.isAccessibilityTrusted(prompt: false)
        statusMenuItem?.title = trusted
            ? "● 运行中 · 快捷键 \(settings.hotKeyDisplayString)"
            : "○ 待授权 · 快捷键 \(settings.hotKeyDisplayString)"
        permissionMenuItem?.isHidden = trusted

        if let profilesItem = profilesMenuItem {
            let showProfiles = settings.profiles.count > 1
            profilesItem.isHidden = !showProfiles
            if showProfiles, let sub = profilesItem.submenu {
                profilesItem.title = "默认分组：\(settings.selectedProfile.name)"
                sub.removeAllItems()
                for (index, profile) in settings.profiles.enumerated() {
                    let prefix = index < 9 ? "\(index + 1). " : ""
                    let item = NSMenuItem(
                        title: "\(prefix)\(profile.name.isEmpty ? "未命名分组" : profile.name)",
                        action: #selector(selectProfileFromMenu(_:)),
                        keyEquivalent: ""
                    )
                    item.target = self
                    item.representedObject = profile.id
                    item.state = (profile.id == settings.selectedProfileID) ? .on : .off
                    sub.addItem(item)
                }
            }
        }

        if let updItem = updateMenuItem {
            switch UpdateManager.shared.status {
            case .available(let release):
                updItem.title = "✨ 发现新版本 v\(release.version) · 点击更新"
                updItem.isEnabled = true
            case .downloading(let ver, let progress):
                updItem.title = "正在下载 v\(ver) (\(Int(progress * 100))%)..."
                updItem.isEnabled = false
            case .installing(let ver):
                updItem.title = "正在安装 v\(ver)..."
                updItem.isEnabled = false
            case .checking:
                updItem.title = "正在检查更新..."
                updItem.isEnabled = false
            default:
                updItem.title = "检查更新 (v\(UpdateManager.shared.currentVersion))..."
                updItem.isEnabled = true
            }
        }
    }

    @objc private func checkOrApplyUpdateMenu() {
        switch UpdateManager.shared.status {
        case .available(let release):
            openSettings(tab: 0)
            UpdateManager.shared.downloadAndInstall(release)
        default:
            openSettings(tab: 0)
            UpdateManager.shared.checkForUpdates(silent: false)
        }
    }

    @objc private func selectProfileFromMenu(_ sender: NSMenuItem) {
        guard let id = sender.representedObject as? UUID else { return }
        settings.selectProfile(id)
        refreshMenuState()
    }

    // MARK: - Global HotKey Flow

    private func syncHotKeyRegistration() {
        if settings.isRecordingShortcut {
            hotKeyManager.unregister()
            return
        }
        let ok = hotKeyManager.register(
            keyCode: settings.hotKeyCode,
            modifiers: settings.hotKeyModifiers
        ) { [weak self] in
            self?.handleHotKeyTriggered()
        }
        if !ok {
            NSLog("[Whisper] Failed to register hotkey \(settings.hotKeyDisplayString)")
        }
    }

    private func handleHotKeyTriggered() {
        guard !isProcessingHotKey, !settings.isRecordingShortcut else { return }

        if !SystemTextBridge.isAccessibilityTrusted(prompt: true) {
            floatingPanel.showWarning("请先在「系统设置 → 辅助功能」中允许 Whisper 控制", near: nil)
            return
        }

        isProcessingHotKey = true
        floatingPanel.dismiss()

        SystemTextBridge.captureSelection { [weak self] capture in
            guard let self = self else { return }
            guard let capture = capture else {
                self.floatingPanel.showWarning("未检测到选中文字，请先选中文字再按 \(self.settings.hotKeyDisplayString)", near: nil)
                self.isProcessingHotKey = false
                return
            }

            let profilesSnapshot = self.settings.profiles
            let selectedIDSnapshot = self.settings.selectedProfileID
            let engine = self.engine

            var analyzeHudShown = false
            var pasteboardRestored = false
            let analyzeHudTimer = DispatchWorkItem { [weak self] in
                guard let self = self, self.isProcessingHotKey else { return }
                analyzeHudShown = true
                self.floatingPanel.showProcessing("正在识别密文…", near: capture.anchorRect)
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.06, execute: analyzeHudTimer)

            self.cryptoWorkQueue.async { [weak self] in
                let analysis = engine.analyzeForMultiProfile(
                    capture.text,
                    profiles: profilesSnapshot,
                    preferredProfileID: selectedIDSnapshot,
                    onPartialDecrypted: { partialText, matchedProf in
                        DispatchQueue.main.async { [weak self] in
                            guard let self = self else { return }
                            analyzeHudTimer.cancel()
                            analyzeHudShown = false
                            if !pasteboardRestored {
                                pasteboardRestored = true
                                SystemTextBridge.restorePasteboard(capture.savedPasteboard)
                            }
                            let badgeName = (profilesSnapshot.count > 1) ? matchedProf.name : nil
                            self.floatingPanel.updateStreamingDecrypted(
                                partialText,
                                matchedProfileName: badgeName,
                                isFinal: false,
                                above: capture.anchorRect
                            )
                        }
                    }
                )

                DispatchQueue.main.async {
                    guard let self = self else { return }
                    analyzeHudTimer.cancel()

                    switch analysis {
                    case .decrypted(let match):
                        if !pasteboardRestored {
                            pasteboardRestored = true
                            SystemTextBridge.restorePasteboard(capture.savedPasteboard)
                        }
                        let badgeName = (profilesSnapshot.count > 1) ? match.profile.name : nil
                        self.floatingPanel.updateStreamingDecrypted(
                            match.plaintext,
                            matchedProfileName: badgeName,
                            isFinal: true,
                            above: capture.anchorRect
                        )
                        self.isProcessingHotKey = false

                    case .error(let message):
                        if !pasteboardRestored {
                            SystemTextBridge.restorePasteboard(capture.savedPasteboard)
                        }
                        self.floatingPanel.showWarning(message, near: capture.anchorRect)
                        self.isProcessingHotKey = false

                    case .needsEncryption(let plaintext):
                        if analyzeHudShown {
                            self.floatingPanel.dismiss()
                        }
                        let performEncrypt: (PassphraseProfile) -> Void = { [weak self] chosenProfile in
                            guard let self = self else { return }
                            self.settings.selectProfile(chosenProfile.id)
                            self.isProcessingHotKey = true

                            let progressLabel = chosenProfile.encodingStyle.isSpokenStyle
                                ? "正在生成自然口语…"
                                : "正在加密转换…"
                            let encryptHudTimer = DispatchWorkItem { [weak self] in
                                guard let self = self, self.isProcessingHotKey else { return }
                                self.floatingPanel.showProcessing(progressLabel, near: capture.anchorRect)
                            }
                            DispatchQueue.main.asyncAfter(deadline: .now() + 0.06, execute: encryptHudTimer)

                            let styleHasASCIIAlpha = (chosenProfile.encodingStyle == .spokenTech || chosenProfile.encodingStyle == .techToken)
                            let mentionHasASCIIAlpha = plaintext.contains("@") && plaintext.utf8.contains(where: { ($0 >= 65 && $0 <= 90) || ($0 >= 97 && $0 <= 122) })
                            let allowUnicodeKeys = !styleHasASCIIAlpha && !mentionHasASCIIAlpha

                            let replacer = SystemTextBridge.beginStreamingReplacement(
                                existingSnapshot: capture.savedPasteboard,
                                allowUnicodeKeyEvents: allowUnicodeKeys,
                                onFallbackPreview: { [weak self] preview in
                                    guard let self = self, self.isProcessingHotKey else { return }
                                    encryptHudTimer.cancel()
                                    let tail = preview.count > 22 ? "…" + String(preview.suffix(22)) : preview
                                    self.floatingPanel.showProcessing("正在生成：\(tail)", near: capture.anchorRect)
                                }
                            )

                            self.cryptoWorkQueue.async { [weak self] in
                                do {
                                    var canceledHud = false
                                    let disguised = try engine.encrypt(
                                        plaintext,
                                        using: chosenProfile,
                                        onStreamDelta: { delta in
                                            if !canceledHud && allowUnicodeKeys {
                                                canceledHud = true
                                                DispatchQueue.main.async {
                                                    encryptHudTimer.cancel()
                                                }
                                            }
                                            replacer.appendDelta(delta)
                                        }
                                    )
                                    DispatchQueue.main.async {
                                        guard let self = self else { return }
                                        encryptHudTimer.cancel()
                                        replacer.finish(finalText: disguised) { [weak self] in
                                            guard let self = self else { return }
                                            let toastName = (self.settings.profiles.count > 1) ? chosenProfile.name : nil
                                            self.floatingPanel.showEncryptedToast(
                                                profileName: toastName,
                                                near: capture.anchorRect
                                            )
                                            self.isProcessingHotKey = false
                                        }
                                    }
                                } catch {
                                    DispatchQueue.main.async {
                                        guard let self = self else { return }
                                        encryptHudTimer.cancel()
                                        SystemTextBridge.restorePasteboard(capture.savedPasteboard)
                                        self.floatingPanel.showWarning("加密失败：\(error.localizedDescription)", near: capture.anchorRect)
                                        self.isProcessingHotKey = false
                                    }
                                }
                            }
                        }

                        if profilesSnapshot.count <= 1 {
                            performEncrypt(self.settings.selectedProfile)
                        } else {
                            self.isProcessingHotKey = false
                            self.floatingPanel.showProfilePicker(
                                profiles: profilesSnapshot,
                                initialSelectedID: selectedIDSnapshot,
                                above: capture.anchorRect,
                                onSelect: { chosenProfile in
                                    performEncrypt(chosenProfile)
                                },
                                onCancel: {
                                    SystemTextBridge.restorePasteboard(capture.savedPasteboard)
                                }
                            )
                        }
                    }
                }
            }
        }
    }

    // MARK: - Actions

    @objc private func requestAccessibility() {
        SystemTextBridge.resetStaleAccessibilityPermission {
            _ = SystemTextBridge.isAccessibilityTrusted(prompt: true)
            SystemTextBridge.openAccessibilitySettings()
        }
    }

    @objc private func openSettingsMenu() {
        openSettings(tab: 0)
    }

    @objc private func openGroupsMenu() {
        openSettings(tab: 1)
    }

    @objc private func openPlaygroundMenu() {
        openSettings(tab: 2)
    }

    private func openSettings(tab: Int) {
        settings.activeSettingsTab = tab
        if let existing = settingsWindow {
            existing.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let hosting = NSHostingController(rootView: SettingsView())
        let window = NSWindow(contentViewController: hosting)
        window.title = "Whisper"
        window.styleMask = [.titled, .closable, .miniaturizable]
        window.center()
        window.isReleasedWhenClosed = false
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        self.settingsWindow = window
    }

    @objc private func quitApp() {
        NSApp.terminate(nil)
    }

    private func schedulePrewarm(immediate: Bool) {
        prewarmDebounceItem?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self = self else { return }
            self.prewarmDebounceItem = nil
            let currentProfiles = self.settings.profiles
            let engine = self.engine
            self.prewarmQueue.async {
                engine.prewarm(profiles: currentProfiles)
            }
        }
        prewarmDebounceItem = work
        if immediate {
            DispatchQueue.main.async(execute: work)
        } else {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.55, execute: work)
        }
    }
}
