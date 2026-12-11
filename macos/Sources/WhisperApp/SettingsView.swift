import SwiftUI
import AppKit
import Carbon
import WhisperCore

/// Rounded gradient squircle icon badge matching Apple System Settings.
private struct SettingIconBadge: View {
    let icon: String
    let colors: [Color]

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 7, style: .continuous)
                .fill(LinearGradient(colors: colors, startPoint: .topLeading, endPoint: .bottomTrailing))
                .frame(width: 30, height: 30)
            Image(systemName: icon)
                .font(.system(size: 13.5, weight: .semibold))
                .foregroundStyle(.white)
        }
        .fixedSize()
    }
}

/// Clean numbered step line used in the open two-column workflow guide.
private struct GuideStepRow: View {
    let step: String
    let tint: Color
    let text: String

    var body: some View {
        HStack(alignment: .center, spacing: 7) {
            Text(step)
                .font(.system(size: 10, weight: .bold, design: .rounded))
                .foregroundStyle(tint)
                .frame(width: 16, height: 16)
                .background(tint.opacity(0.14))
                .clipShape(Circle())
                .fixedSize()

            Text(text)
                .font(.system(size: 11.5, weight: .regular))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
        }
    }
}

/// Unified modern macOS card container shared across Settings tabs.
private struct SettingsCard<Content: View>: View {
    private let horizontalPadding: CGFloat
    private let verticalPadding: CGFloat
    private let content: Content

    init(
        horizontalPadding: CGFloat = 14,
        verticalPadding: CGFloat = 11,
        @ViewBuilder content: () -> Content
    ) {
        self.horizontalPadding = horizontalPadding
        self.verticalPadding = verticalPadding
        self.content = content()
    }

    var body: some View {
        content
            .padding(.horizontal, horizontalPadding)
            .padding(.vertical, verticalPadding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(Color.primary.opacity(0.045))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .strokeBorder(Color.primary.opacity(0.09), lineWidth: 1)
            )
    }
}

/// Interactive hotkey recorder control inside Settings.
private struct ShortcutRecorderButton: View {
    @ObservedObject var settings: AppSettings
    @State private var localMonitor: Any?

    var body: some View {
        Button {
            if settings.isRecordingShortcut {
                stopRecording()
            } else {
                startRecording()
            }
        } label: {
            HStack(spacing: 6) {
                Image(systemName: settings.isRecordingShortcut ? "record.circle" : "keyboard")
                    .foregroundStyle(settings.isRecordingShortcut ? .red : .accentColor)
                Text(settings.isRecordingShortcut ? "请按键 (Esc 取消)" : settings.hotKeyDisplayString)
                    .font(.system(size: 12.5, weight: .semibold, design: .rounded))
                    .lineLimit(1)
            }
            .padding(.horizontal, 11)
            .padding(.vertical, 5.5)
            .background(settings.isRecordingShortcut ? Color.red.opacity(0.12) : Color.primary.opacity(0.07))
            .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .strokeBorder(settings.isRecordingShortcut ? Color.red.opacity(0.5) : Color.primary.opacity(0.15), lineWidth: 1)
            )
            .fixedSize()
        }
        .buttonStyle(.plain)
        .onDisappear {
            stopRecording()
        }
    }

    private func startRecording() {
        settings.isRecordingShortcut = true
        localMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            if event.keyCode == UInt16(kVK_Escape) {
                stopRecording()
                return nil
            }
            let modifiers = AppSettings.carbonModifiers(from: event.modifierFlags)
            let requiredMask = UInt32(controlKey | optionKey | cmdKey)
            if (modifiers & requiredMask) != 0 {
                settings.hotKeyCode = UInt32(event.keyCode)
                settings.hotKeyModifiers = modifiers
                stopRecording()
                return nil
            }
            return nil
        }
    }

    private func stopRecording() {
        if let monitor = localMonitor {
            NSEvent.removeMonitor(monitor)
            localMonitor = nil
        }
        if settings.isRecordingShortcut {
            settings.isRecordingShortcut = false
        }
    }
}

/// Custom top navigation segmented capsule that never collides with macOS window titlebars.
private struct TopTabSegmentButton: View {
    let title: String
    let icon: String
    let isSelected: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 5) {
                Image(systemName: icon)
                    .font(.system(size: 11.5, weight: .medium))
                Text(title)
                    .font(.system(size: 12, weight: isSelected ? .semibold : .medium))
                    .lineLimit(1)
            }
            .foregroundStyle(isSelected ? Color.primary : Color.secondary)
            .padding(.horizontal, 11)
            .padding(.vertical, 6)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(isSelected ? Color.primary.opacity(0.12) : Color.clear)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .fixedSize()
    }
}

public struct SettingsView: View {
    @ObservedObject private var settings = AppSettings.shared
    @ObservedObject private var updater = UpdateManager.shared
    private let engine = WhisperEngine()
    private let authPollTimer = Timer.publish(every: 1.0, on: .main, in: .common).autoconnect()

    private let previewTrustedOverride: Bool?

    @State private var isTrusted: Bool

    // Master-detail state for Tab 1 (口令分组)
    @State private var inspectProfileID: UUID?
    @State private var searchQuery: String = ""
    @State private var isPassphraseVisible: Bool = false
    @State private var copiedFeedback: Bool = false

    // Playground state for Tab 2 (试炼场)
    @State private var playgroundInput = "今晚老地方见，别迟到！"
    @State private var playgroundOutput: String
    @State private var playgroundStatus: String
    @State private var showPlaygroundProfilePopover = false
    @State private var showPlaygroundStylePopover = false
    @State private var playgroundStyleOverride: EncodingStyle? = nil
    @State private var playgroundCopied = false
    @State private var isPlaygroundBusy = false
    @State private var playgroundStreamTimer: Timer? = nil

    public init(
        previewTrustedOverride: Bool? = nil,
        previewPlaygroundOutput: String = "",
        previewPlaygroundStatus: String = ""
    ) {
        self.previewTrustedOverride = previewTrustedOverride
        _isTrusted = State(initialValue: previewTrustedOverride ?? SystemTextBridge.isAccessibilityTrusted(prompt: false))
        _playgroundOutput = State(initialValue: previewPlaygroundOutput)
        _playgroundStatus = State(initialValue: previewPlaygroundStatus)
    }

    public var body: some View {
        VStack(spacing: 0) {
            topNavigationBar
                .frame(height: 58)

            Divider()
                .opacity(0.45)

            Group {
                switch settings.activeSettingsTab {
                case 0:
                    generalTab
                case 1:
                    groupsMasterDetailTab
                default:
                    playgroundTab
                }
            }
            .frame(width: 580, height: 393, alignment: .top)
            .clipped()
        }
        .frame(width: 580, height: 452)
        .onAppear {
            refreshTrustState()
            if inspectProfileID == nil {
                inspectProfileID = settings.selectedProfileID
            }
        }
        .onReceive(authPollTimer) { _ in
            refreshTrustState()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            refreshTrustState()
        }
    }

    private func refreshTrustState() {
        let current = previewTrustedOverride ?? SystemTextBridge.isAccessibilityTrusted(prompt: false)
        if current != isTrusted {
            withAnimation(.easeInOut(duration: 0.2)) {
                isTrusted = current
            }
        }
    }

    // MARK: - Custom Top Bar

    private var topNavigationBar: some View {
        HStack(spacing: 12) {
            HStack(spacing: 10) {
                Image(nsImage: NSApp.applicationIconImage)
                    .resizable()
                    .interpolation(.high)
                    .frame(width: 34, height: 34)

                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 6) {
                        Text("Whisper")
                            .font(.system(size: 15.5, weight: .bold))
                            .lineLimit(1)
                            .fixedSize()

                        HStack(spacing: 4) {
                            Circle()
                                .fill(isTrusted ? Color.green : Color.orange)
                                .frame(width: 6, height: 6)
                            Text(isTrusted ? "已就绪" : "待授权")
                                .font(.system(size: 10.5, weight: .medium))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.primary.opacity(0.06))
                        .clipShape(Capsule())
                        .fixedSize()
                    }

                    Text("本地多口令文本加解密工具")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .fixedSize()
                }
            }

            Spacer(minLength: 8)

            HStack(spacing: 3) {
                TopTabSegmentButton(
                    title: "通用",
                    icon: "slider.horizontal.3",
                    isSelected: settings.activeSettingsTab == 0
                ) {
                    settings.activeSettingsTab = 0
                }
                TopTabSegmentButton(
                    title: "口令分组",
                    icon: "key.fill",
                    isSelected: settings.activeSettingsTab == 1
                ) {
                    settings.activeSettingsTab = 1
                }
                TopTabSegmentButton(
                    title: "试炼场",
                    icon: "wand.and.stars",
                    isSelected: settings.activeSettingsTab == 2
                ) {
                    settings.activeSettingsTab = 2
                }
            }
            .padding(3)
            .background(Color.primary.opacity(0.06))
            .clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
            .fixedSize()
        }
        .padding(.horizontal, 20)
    }

    // MARK: - Tab 0: General (Inset-Grouped Apple Settings + Dual Workflow Cards)

    private var generalTab: some View {
        let activeName = settings.selectedProfile.name.isEmpty ? "未命名分组" : settings.selectedProfile.name

        return VStack(alignment: .leading, spacing: 12) {
            // Section 1: Inset-Grouped Settings Rows
            SettingsCard(horizontalPadding: 14, verticalPadding: 0) {
                VStack(spacing: 0) {
                    // Row 1: Accessibility Permission
                    HStack(spacing: 12) {
                        SettingIconBadge(
                            icon: isTrusted ? "checkmark.shield.fill" : "hand.raised.fill",
                            colors: isTrusted ? [.green, .teal] : [.orange, .red]
                        )

                        VStack(alignment: .leading, spacing: 2) {
                            Text("辅助功能权限")
                                .font(.system(size: 13, weight: .semibold))
                                .lineLimit(1)
                            Text(isTrusted
                                 ? "可读取选中文字、定位微信气泡并自动替换或弹出原文"
                                 : "已清理旧版残留权限，打开开关后此处实时变绿")
                                .font(.system(size: 11.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                                .truncationMode(.tail)
                        }
                        .layoutPriority(1)

                        Spacer(minLength: 8)

                        if isTrusted {
                            HStack(spacing: 5) {
                                Circle()
                                    .fill(Color.green)
                                    .frame(width: 6, height: 6)
                                Text("已开启")
                                    .font(.system(size: 11.5, weight: .medium))
                                    .foregroundStyle(.green)
                            }
                            .padding(.horizontal, 9)
                            .padding(.vertical, 4)
                            .background(Color.green.opacity(0.12))
                            .clipShape(Capsule())
                            .fixedSize()
                        } else {
                            Button("重置并开启") {
                                SystemTextBridge.resetStaleAccessibilityPermission {
                                    _ = SystemTextBridge.isAccessibilityTrusted(prompt: true)
                                    SystemTextBridge.openAccessibilitySettings()
                                }
                            }
                            .buttonStyle(.borderedProminent)
                            .controlSize(.small)
                            .fixedSize()
                        }
                    }
                    .padding(.vertical, 11)

                    Divider()
                        .opacity(0.35)
                        .padding(.leading, 42)

                    // Row 2: Passphrase Profiles Summary
                    HStack(spacing: 12) {
                        SettingIconBadge(icon: "key.fill", colors: [.blue, .cyan])

                        VStack(alignment: .leading, spacing: 2) {
                            Text("口令分组管理")
                                .font(.system(size: 13, weight: .semibold))
                                .lineLimit(1)
                            Text("已配置 \(settings.profiles.count) 个分组 · 默认首选「\(activeName)」")
                                .font(.system(size: 11.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                                .truncationMode(.middle)
                        }
                        .layoutPriority(1)

                        Spacer(minLength: 8)

                        Button("管理分组 →") {
                            settings.activeSettingsTab = 1
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .fixedSize()
                    }
                    .padding(.vertical, 11)

                    Divider()
                        .opacity(0.35)
                        .padding(.leading, 42)

                    // Row 3: Global Hotkey
                    HStack(spacing: 12) {
                        SettingIconBadge(icon: "keyboard.fill", colors: [.indigo, .purple])

                        VStack(alignment: .leading, spacing: 2) {
                            Text("全局触发快捷键")
                                .font(.system(size: 13, weight: .semibold))
                                .lineLimit(1)
                            Text("选中明文原地加密替换，选中密文在气泡上方弹出原文")
                                .font(.system(size: 11.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                                .truncationMode(.tail)
                        }
                        .layoutPriority(1)

                        Spacer(minLength: 8)

                        HStack(spacing: 6) {
                            ShortcutRecorderButton(settings: settings)
                            Button("重置") {
                                settings.resetHotKeyToDefault()
                            }
                            .controlSize(.small)
                            .fixedSize()
                        }
                    }
                    .padding(.vertical, 11)
                }
            }

            Spacer(minLength: 8)

            // Section 2: Open, Borderless Two-Column Workflow Guide
            HStack(alignment: .top, spacing: 0) {
                VStack(alignment: .leading, spacing: 10) {
                    HStack(spacing: 7) {
                        Image(systemName: "paperplane.fill")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(.blue)
                            .frame(width: 20, height: 20)
                            .background(Color.blue.opacity(0.14))
                            .clipShape(RoundedRectangle(cornerRadius: 5.5, style: .continuous))
                        Text("发送加密")
                            .font(.system(size: 12.5, weight: .semibold))
                            .foregroundStyle(.primary)
                            .lineLimit(1)
                        Text(settings.hotKeyDisplayString)
                            .font(.system(size: 10, weight: .semibold, design: .rounded))
                            .foregroundStyle(.blue)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 1.5)
                            .background(Color.blue.opacity(0.12))
                            .clipShape(Capsule())
                            .fixedSize()
                    }

                    VStack(alignment: .leading, spacing: 7) {
                        GuideStepRow(step: "1", tint: .blue, text: "输入框打好文字，拖选或 ⌘A 全选")
                        GuideStepRow(step: "2", tint: .blue, text: "按下快捷键，原地替换为所选风格密文")
                        GuideStepRow(step: "3", tint: .blue, text: "含 @某人 时自动保留群提醒不丢失")
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)

                Rectangle()
                    .fill(Color.primary.opacity(0.08))
                    .frame(width: 1, height: 88)
                    .padding(.horizontal, 16)

                VStack(alignment: .leading, spacing: 10) {
                    HStack(spacing: 7) {
                        Image(systemName: "text.bubble.fill")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(.teal)
                            .frame(width: 20, height: 20)
                            .background(Color.teal.opacity(0.14))
                            .clipShape(RoundedRectangle(cornerRadius: 5.5, style: .continuous))
                        Text("接收还原")
                            .font(.system(size: 12.5, weight: .semibold))
                            .foregroundStyle(.primary)
                            .lineLimit(1)
                        Text("自动匹配")
                            .font(.system(size: 10, weight: .medium))
                            .foregroundStyle(.teal)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 1.5)
                            .background(Color.teal.opacity(0.12))
                            .clipShape(Capsule())
                            .fixedSize()
                    }

                    VStack(alignment: .leading, spacing: 7) {
                        GuideStepRow(step: "1", tint: .teal, text: "双击或拖选对方发来的加密文本")
                        GuideStepRow(step: "2", tint: .teal, text: "按下快捷键，气泡正上方弹出原文")
                        GuideStepRow(step: "3", tint: .teal, text: "自动匹配口令与风格（口语/汉字/乱码/表情）")
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .padding(.horizontal, 10)

            Spacer(minLength: 8)

            Divider()
                .opacity(0.22)

            // Bottom Subtle Security & Version Update Footer
            HStack(spacing: 8) {
                Label("ChaCha20-Poly1305 / SIV · Argon2id (64 MiB)", systemImage: "lock.shield.fill")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
                Spacer(minLength: 6)
                footerUpdateControl
            }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 14)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }

    @ViewBuilder
    private var footerUpdateControl: some View {
        switch updater.status {
        case .idle:
            HStack(spacing: 6) {
                Text("v\(updater.currentVersion)")
                    .font(.system(size: 10.5, design: .monospaced))
                    .foregroundStyle(.tertiary)
                Button("检查更新") {
                    updater.checkForUpdates(silent: false)
                }
                .buttonStyle(.plain)
                .font(.system(size: 10.5, weight: .medium))
                .foregroundStyle(.secondary)
            }
            .fixedSize()
        case .checking:
            HStack(spacing: 5) {
                ProgressView()
                    .controlSize(.mini)
                    .scaleEffect(0.75)
                Text("检查更新中...")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
            }
            .fixedSize()
        case .upToDate:
            HStack(spacing: 4) {
                Image(systemName: "checkmark.circle.fill")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.green)
                Text("已是最新 v\(updater.currentVersion)")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
            }
            .fixedSize()
        case .available(let release):
            Button {
                updater.downloadAndInstall(release)
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "arrow.down.circle.fill")
                        .font(.system(size: 10.5))
                    Text("发现 v\(release.version) · 自动更新")
                        .font(.system(size: 10.5, weight: .semibold))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 8)
                .padding(.vertical, 3)
                .background(Color.accentColor)
                .clipShape(Capsule())
            }
            .buttonStyle(.plain)
            .fixedSize()
        case .downloading(let ver, let progress):
            HStack(spacing: 5) {
                ProgressView()
                    .controlSize(.mini)
                    .scaleEffect(0.75)
                Text("正在下载 v\(ver) (\(Int(progress * 100))%)")
                    .font(.system(size: 10.5, design: .monospaced))
                    .foregroundStyle(Color.accentColor)
            }
            .fixedSize()
        case .installing(let ver):
            HStack(spacing: 5) {
                ProgressView()
                    .controlSize(.mini)
                    .scaleEffect(0.75)
                Text("正在校验并安装 v\(ver)...")
                    .font(.system(size: 10.5))
                    .foregroundStyle(Color.accentColor)
            }
            .fixedSize()
        case .error(let msg):
            HStack(spacing: 6) {
                Text(msg)
                    .font(.system(size: 10.5))
                    .foregroundStyle(.orange)
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(maxWidth: 180, alignment: .trailing)
                Button("重试") {
                    updater.checkForUpdates(silent: false)
                }
                .buttonStyle(.plain)
                .font(.system(size: 10.5, weight: .medium))
                .foregroundStyle(Color.accentColor)
            }
            .fixedSize()
        }
    }

    // MARK: - Tab 1: Passphrase Groups (Master-Detail Sidebar + Inspector)

    private var effectiveInspectID: UUID {
        if let id = inspectProfileID, settings.profiles.contains(where: { $0.id == id }) {
            return id
        }
        return settings.selectedProfileID
    }

    private var filteredIndexedProfiles: [(index: Int, profile: PassphraseProfile)] {
        let query = searchQuery.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let all = Array(settings.profiles.enumerated()).map { (index: $0.offset, profile: $0.element) }
        guard !query.isEmpty else { return all }
        return all.filter { entry in
            let title = entry.profile.name.isEmpty ? "未命名分组" : entry.profile.name
            return title.lowercased().contains(query)
        }
    }

    private var groupsMasterDetailTab: some View {
        let currentInspectID = effectiveInspectID
        let inspectedIndex = settings.profiles.firstIndex(where: { $0.id == currentInspectID }) ?? 0

        return HStack(spacing: 0) {
            // Left Searchable Sidebar
            VStack(spacing: 0) {
                HStack(spacing: 6) {
                    HStack(spacing: 5) {
                        Image(systemName: "magnifyingglass")
                            .font(.system(size: 11.5))
                            .foregroundStyle(.secondary)
                        TextField("搜索分组…", text: $searchQuery)
                            .textFieldStyle(.plain)
                            .font(.system(size: 12.5))
                        if !searchQuery.isEmpty {
                            Button {
                                searchQuery = ""
                            } label: {
                                Image(systemName: "xmark.circle.fill")
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.horizontal, 8)
                    .padding(.vertical, 5)
                    .background(
                        RoundedRectangle(cornerRadius: 7, style: .continuous)
                            .fill(Color(nsColor: .textBackgroundColor))
                    )
                    .overlay(
                        RoundedRectangle(cornerRadius: 7, style: .continuous)
                            .strokeBorder(Color.primary.opacity(0.12), lineWidth: 1)
                    )

                    Button {
                        let created = settings.addProfile()
                        searchQuery = ""
                        inspectProfileID = created.id
                        isPassphraseVisible = true
                        copiedFeedback = false
                    } label: {
                        Image(systemName: "plus")
                            .font(.system(size: 12, weight: .semibold))
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                    .help("新建口令分组")
                }
                .padding(10)

                ScrollView {
                    let rows = filteredIndexedProfiles
                    if rows.isEmpty {
                        Text("无匹配分组")
                            .font(.system(size: 12))
                            .foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity)
                            .padding(.top, 40)
                    } else {
                        LazyVStack(spacing: 3) {
                            ForEach(rows, id: \.profile.id) { entry in
                                sidebarProfileRow(
                                    trueIndex: entry.index,
                                    profile: entry.profile,
                                    isInspecting: entry.profile.id == currentInspectID,
                                    isDefault: entry.profile.id == settings.selectedProfileID
                                )
                            }
                        }
                        .padding(.horizontal, 8)
                        .padding(.bottom, 8)
                    }
                }

                Divider()
                    .opacity(0.35)

                HStack {
                    Text("共 \(settings.profiles.count) 个分组")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                    Spacer()
                    Button("+ 新建") {
                        let created = settings.addProfile()
                        searchQuery = ""
                        inspectProfileID = created.id
                        isPassphraseVisible = true
                        copiedFeedback = false
                    }
                    .buttonStyle(.plain)
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(Color.accentColor)
                    .fixedSize()
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
            }
            .frame(width: 196)
            .background(Color.primary.opacity(0.03))

            Divider()
                .opacity(0.45)

            // Right Detail Inspector
            groupDetailInspector(inspectedIndex: inspectedIndex)
        }
    }

    @ViewBuilder
    private func sidebarProfileRow(
        trueIndex: Int,
        profile: PassphraseProfile,
        isInspecting: Bool,
        isDefault: Bool
    ) -> some View {
        Button {
            inspectProfileID = profile.id
            copiedFeedback = false
        } label: {
            HStack(spacing: 7) {
                if trueIndex < 9 {
                    Text("\(trueIndex + 1)")
                        .font(.system(size: 10, weight: .bold, design: .monospaced))
                        .frame(width: 17, height: 17)
                        .background(isInspecting ? Color.white.opacity(0.22) : Color.primary.opacity(0.08))
                        .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
                }

                Text(profile.name.isEmpty ? "未命名分组" : profile.name)
                    .font(.system(size: 13, weight: isInspecting ? .semibold : .regular))
                    .lineLimit(1)
                    .truncationMode(.tail)

                Spacer(minLength: 4)

                if isDefault {
                    Image(systemName: "star.fill")
                        .font(.system(size: 10))
                        .foregroundStyle(isInspecting ? Color.white : Color.orange)
                }
            }
            .foregroundStyle(isInspecting ? Color.white : Color.primary)
            .padding(.horizontal, 8)
            .padding(.vertical, 6.5)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(isInspecting ? Color.accentColor : Color.clear)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    @ViewBuilder
    private func groupDetailInspector(inspectedIndex: Int) -> some View {
        let profile = settings.profiles[inspectedIndex]
        let isDefault = (profile.id == settings.selectedProfileID)
        let displayTitle = profile.name.isEmpty ? "未命名分组" : profile.name
        let securityBadge: (text: String, color: Color) = {
            if profile.isPublicDefault {
                return ("公开默认 · 仅防肩窥", .orange)
            } else if profile.hasHighEntropyKeyFormat {
                return ("140-bit 高强密钥", .green)
            } else {
                return ("Argon2id 内存硬化", .blue)
            }
        }()

        VStack(alignment: .leading, spacing: 10) {
            // Inspector Header
            HStack(spacing: 12) {
                ZStack {
                    RoundedRectangle(cornerRadius: 9, style: .continuous)
                        .fill(LinearGradient(colors: [.blue, .indigo], startPoint: .topLeading, endPoint: .bottomTrailing))
                        .frame(width: 34, height: 34)
                    Image(systemName: "key.fill")
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(.white)
                }

                VStack(alignment: .leading, spacing: 2) {
                    Text(displayTitle)
                        .font(.system(size: 15.5, weight: .bold))
                        .lineLimit(1)
                        .truncationMode(.tail)
                    Text(inspectedIndex < 9 ? "发送选单数字快捷键：\(inspectedIndex + 1)" : "发送选单中可用方向键选择")
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }

                Spacer(minLength: 8)

                if isDefault {
                    Label("默认首选", systemImage: "star.fill")
                        .font(.system(size: 11.5, weight: .medium))
                        .foregroundStyle(.orange)
                        .lineLimit(1)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 4)
                        .background(Color.orange.opacity(0.14))
                        .clipShape(Capsule())
                        .fixedSize()
                } else {
                    Button {
                        settings.selectProfile(profile.id)
                    } label: {
                        Label("设为默认", systemImage: "star")
                            .lineLimit(1)
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                    .fixedSize()
                }
            }

            Divider()
                .opacity(0.4)

            // Group Name Field
            VStack(alignment: .leading, spacing: 5) {
                Text("分组名称（人群 / 聊天备注）")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)

                TextField("例如：老友群、合伙人、客户A", text: $settings.profiles[inspectedIndex].name)
                    .textFieldStyle(.roundedBorder)
                    .font(.system(size: 13.5))
            }

            // Passphrase Field + Security Badge + Actions
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Text("专属口令")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .fixedSize()

                    Text(securityBadge.text)
                        .font(.system(size: 10.5, weight: .medium))
                        .foregroundStyle(securityBadge.color)
                        .lineLimit(1)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .background(securityBadge.color.opacity(0.14))
                        .clipShape(Capsule())
                        .fixedSize()

                    Spacer(minLength: 6)

                    Button {
                        isPassphraseVisible.toggle()
                    } label: {
                        Label(isPassphraseVisible ? "隐藏" : "显示", systemImage: isPassphraseVisible ? "eye.slash" : "eye")
                            .font(.system(size: 11.5))
                            .lineLimit(1)
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(.secondary)
                    .fixedSize()
                }

                Group {
                    if isPassphraseVisible {
                        TextField("输入双方约定的口令", text: $settings.profiles[inspectedIndex].passphrase)
                    } else {
                        SecureField("输入双方约定的口令", text: $settings.profiles[inspectedIndex].passphrase)
                    }
                }
                .textFieldStyle(.roundedBorder)
                .font(.system(size: 13, design: .monospaced))

                HStack(spacing: 10) {
                    Button {
                        SystemTextBridge.copySensitiveText(profile.passphrase)
                        copiedFeedback = true
                        DispatchQueue.main.asyncAfter(deadline: .now() + 1.3) {
                            copiedFeedback = false
                        }
                    } label: {
                        Label(copiedFeedback ? "已复制" : "复制口令", systemImage: copiedFeedback ? "checkmark" : "doc.on.doc")
                            .lineLimit(1)
                    }
                    .buttonStyle(.borderedProminent)
                    .fixedSize()

                    Button {
                        settings.profiles[inspectedIndex].passphrase = PassphraseProfile.generateHighEntropyKey()
                        isPassphraseVisible = true
                        copiedFeedback = false
                    } label: {
                        Label("随机生成高强密钥", systemImage: "dice")
                            .lineLimit(1)
                    }
                    .buttonStyle(.bordered)
                    .fixedSize()
                }
                .padding(.top, 1)

                Text("口令与分组名已绑定本机硬件加密落盘，复制后 30 秒自动清空剪贴板。")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
            }

            // Outer Disguise Style Picker (Unified SettingsCard)
            SettingsCard(horizontalPadding: 12, verticalPadding: 9) {
                HStack(spacing: 10) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("密文编码风格")
                            .font(.system(size: 12, weight: .semibold))
                            .lineLimit(1)
                        Text(profile.encodingStyle.subtitle)
                            .font(.system(size: 10.5))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .truncationMode(.tail)
                    }
                    .layoutPriority(1)

                    Spacer(minLength: 6)

                    Picker("", selection: $settings.profiles[inspectedIndex].encodingStyle) {
                        ForEach(EncodingStyle.allCases, id: \.self) { style in
                            Text(style.displayName).tag(style)
                        }
                    }
                    .labelsHidden()
                    .pickerStyle(.menu)
                    .frame(width: 180)
                    .fixedSize()
                }
            }

            Spacer(minLength: 4)

            // Bottom Footer Row
            HStack {
                Text("接收消息时自动匹配全部分组")
                    .font(.system(size: 11))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
                Spacer()
                Button(role: .destructive) {
                    let deletingID = profile.id
                    settings.deleteProfile(id: deletingID)
                    inspectProfileID = settings.selectedProfileID
                    copiedFeedback = false
                } label: {
                    Label("删除分组", systemImage: "trash")
                        .lineLimit(1)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(settings.profiles.count <= 1)
                .fixedSize()
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .padding(16)
    }

    // MARK: - Tab 2: Playground (Single-Layer Split Workbench, Zero Box-in-Box, Zero Dead Space)

    private var playgroundTab: some View {
        let activeProfileName = settings.selectedProfile.name.isEmpty ? "未命名分组" : settings.selectedProfile.name

        return VStack(alignment: .leading, spacing: 10) {
            // Top Workbench Panel: Input
            VStack(spacing: 0) {
                HStack(spacing: 8) {
                    Image(systemName: "square.and.pencil")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(.secondary)
                    Text("输入文本")
                        .font(.system(size: 12, weight: .semibold))
                        .lineLimit(1)
                    Text("原文或加密文本")
                        .font(.system(size: 11))
                        .foregroundStyle(.tertiary)
                        .lineLimit(1)

                    Spacer(minLength: 8)

                    if !playgroundInput.isEmpty {
                        Button("清空") {
                            playgroundInput = ""
                        }
                        .buttonStyle(.plain)
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .fixedSize()
                    }

                    Button {
                        showPlaygroundStylePopover.toggle()
                    } label: {
                        let activeBadge = playgroundStyleOverride?.shortBadge ?? "跟随·\(settings.selectedProfile.encodingStyle.shortBadge)"
                        HStack(spacing: 4) {
                            Image(systemName: "theatermasks.fill")
                                .font(.system(size: 9.5))
                                .foregroundStyle(.teal)
                            Text(activeBadge)
                                .font(.system(size: 11, weight: .medium))
                                .foregroundStyle(.primary)
                                .lineLimit(1)
                            Image(systemName: "chevron.down")
                                .font(.system(size: 8.5, weight: .bold))
                                .foregroundStyle(.secondary)
                        }
                        .padding(.horizontal, 8)
                        .padding(.vertical, 3.5)
                        .background(Color.primary.opacity(0.08))
                        .clipShape(Capsule())
                        .overlay(
                            Capsule()
                                .strokeBorder(Color.primary.opacity(0.12), lineWidth: 0.75)
                        )
                    }
                    .buttonStyle(.plain)
                    .fixedSize()
                    .popover(isPresented: $showPlaygroundStylePopover, arrowEdge: .bottom) {
                        VStack(alignment: .leading, spacing: 2) {
                            Button {
                                playgroundStyleOverride = nil
                                showPlaygroundStylePopover = false
                            } label: {
                                HStack(spacing: 6) {
                                    Image(systemName: playgroundStyleOverride == nil ? "checkmark" : "arrow.triangle.branch")
                                        .font(.system(size: 10.5, weight: playgroundStyleOverride == nil ? .bold : .regular))
                                        .foregroundStyle(playgroundStyleOverride == nil ? Color.accentColor : Color.secondary)
                                        .frame(width: 14)
                                    Text("跟随当前分组（\(settings.selectedProfile.encodingStyle.shortBadge)）")
                                        .font(.system(size: 12, weight: playgroundStyleOverride == nil ? .semibold : .regular))
                                        .lineLimit(1)
                                    Spacer()
                                }
                                .padding(.horizontal, 8)
                                .padding(.vertical, 5)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .background(
                                    RoundedRectangle(cornerRadius: 6, style: .continuous)
                                        .fill(playgroundStyleOverride == nil ? Color.accentColor.opacity(0.14) : Color.clear)
                                )
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)

                            Divider()
                                .opacity(0.3)
                                .padding(.vertical, 2)

                            ForEach(EncodingStyle.allCases, id: \.self) { style in
                                let isCurrent = (playgroundStyleOverride == style)
                                Button {
                                    playgroundStyleOverride = style
                                    showPlaygroundStylePopover = false
                                } label: {
                                    HStack(spacing: 6) {
                                        Image(systemName: isCurrent ? "checkmark" : "sparkles")
                                            .font(.system(size: 10.5, weight: isCurrent ? .bold : .regular))
                                            .foregroundStyle(isCurrent ? Color.accentColor : Color.secondary)
                                            .frame(width: 14)
                                        Text(style.displayName)
                                            .font(.system(size: 12, weight: isCurrent ? .semibold : .regular))
                                            .lineLimit(1)
                                        Spacer()
                                    }
                                    .padding(.horizontal, 8)
                                    .padding(.vertical, 5)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .background(
                                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                                            .fill(isCurrent ? Color.accentColor.opacity(0.14) : Color.clear)
                                    )
                                    .contentShape(Rectangle())
                                }
                                .buttonStyle(.plain)
                            }
                        }
                        .padding(6)
                        .frame(width: 214)
                    }

                    Button {
                        showPlaygroundProfilePopover.toggle()
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "key.fill")
                                .font(.system(size: 9.5))
                                .foregroundStyle(Color.accentColor)
                            Text(activeProfileName)
                                .font(.system(size: 11.5, weight: .medium))
                                .foregroundStyle(.primary)
                                .lineLimit(1)
                                .truncationMode(.tail)
                            if settings.selectedProfile.encodingStyle != .hanziDot {
                                Text(settings.selectedProfile.encodingStyle.shortBadge)
                                    .font(.system(size: 9.5, weight: .semibold))
                                    .foregroundStyle(.orange)
                            }
                            Image(systemName: "chevron.down")
                                .font(.system(size: 8.5, weight: .bold))
                                .foregroundStyle(.secondary)
                        }
                        .padding(.horizontal, 9)
                        .padding(.vertical, 3.5)
                        .background(Color.primary.opacity(0.08))
                        .clipShape(Capsule())
                        .overlay(
                            Capsule()
                                .strokeBorder(Color.primary.opacity(0.12), lineWidth: 0.75)
                        )
                    }
                    .buttonStyle(.plain)
                    .fixedSize()
                    .popover(isPresented: $showPlaygroundProfilePopover, arrowEdge: .bottom) {
                        VStack(alignment: .leading, spacing: 2) {
                            ForEach(settings.profiles) { p in
                                let title = p.name.isEmpty ? "未命名分组" : p.name
                                let isCurrent = (p.id == settings.selectedProfileID)
                                Button {
                                    settings.selectProfile(p.id)
                                    showPlaygroundProfilePopover = false
                                } label: {
                                    HStack(spacing: 6) {
                                        Image(systemName: isCurrent ? "checkmark" : "key.fill")
                                            .font(.system(size: 10.5, weight: isCurrent ? .bold : .regular))
                                            .foregroundStyle(isCurrent ? Color.accentColor : Color.secondary)
                                            .frame(width: 14)
                                        Text(title)
                                            .font(.system(size: 12, weight: isCurrent ? .semibold : .regular))
                                            .lineLimit(1)
                                        Spacer()
                                        if p.encodingStyle != .hanziDot {
                                            Text(p.encodingStyle.shortBadge)
                                                .font(.system(size: 9.5, weight: .medium))
                                                .foregroundStyle(.orange)
                                        }
                                    }
                                    .padding(.horizontal, 8)
                                    .padding(.vertical, 5)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .background(
                                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                                            .fill(isCurrent ? Color.accentColor.opacity(0.14) : Color.clear)
                                    )
                                    .contentShape(Rectangle())
                                }
                                .buttonStyle(.plain)
                            }
                        }
                        .padding(6)
                        .frame(width: 196)
                    }
                }
                .padding(.horizontal, 12)
                .frame(height: 34)
                .background(Color.primary.opacity(0.035))

                Divider()
                    .opacity(0.35)

                TextEditor(text: $playgroundInput)
                    .font(.system(size: 13.5))
                    .lineSpacing(3)
                    .scrollContentBackground(.hidden)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 7)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(Color(nsColor: .textBackgroundColor).opacity(0.75))
            )
            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .strokeBorder(Color.primary.opacity(0.11), lineWidth: 1)
            )

            // Center Action Bar
            HStack(spacing: 8) {
                Button {
                    guard !isPlaygroundBusy else { return }
                    var chosen = settings.selectedProfile
                    if let overrideStyle = playgroundStyleOverride {
                        chosen.encodingStyle = overrideStyle
                    }
                    let inputSnapshot = playgroundInput
                    let eng = engine
                    playgroundStreamTimer?.invalidate()
                    playgroundStreamTimer = nil
                    playgroundOutput = ""
                    isPlaygroundBusy = true
                    playgroundStatus = chosen.encodingStyle.isSpokenStyle ? "正在流式生成自然口语…" : "正在加密转换…"

                    var streamedAccum = ""
                    DispatchQueue.global(qos: .userInitiated).async {
                        let t0 = CFAbsoluteTimeGetCurrent()
                        let result = Result {
                            try eng.encrypt(
                                inputSnapshot,
                                using: chosen,
                                onStreamDelta: { delta in
                                    streamedAccum += delta
                                    let snap = streamedAccum
                                    DispatchQueue.main.async {
                                        if isPlaygroundBusy {
                                            playgroundOutput = snap
                                        }
                                    }
                                }
                            )
                        }
                        let elapsedMs = max(1, Int(((CFAbsoluteTimeGetCurrent() - t0) * 1000.0).rounded()))
                        DispatchQueue.main.async {
                            switch result {
                            case .success(let res):
                                playgroundStatus = "已用「\(chosen.name) · \(chosen.encodingStyle.shortBadge)」加密 · \(res.count) 字符 · \(elapsedMs) ms"
                                startSmoothPlaygroundReveal(from: playgroundOutput, to: res)
                            case .failure(let error):
                                isPlaygroundBusy = false
                                playgroundStatus = "转换失败：\(error.localizedDescription)"
                            }
                        }
                    }
                } label: {
                    Label("转换加密", systemImage: "sparkles")
                        .lineLimit(1)
                }
                .buttonStyle(.borderedProminent)
                .disabled(isPlaygroundBusy)
                .fixedSize()

                Button {
                    guard !isPlaygroundBusy else { return }
                    let inputSnapshot = playgroundInput
                    let profilesSnapshot = settings.profiles
                    let selectedIDSnapshot = settings.selectedProfileID
                    var chosen = settings.selectedProfile
                    if let overrideStyle = playgroundStyleOverride {
                        chosen.encodingStyle = overrideStyle
                    }
                    let eng = engine
                    playgroundStreamTimer?.invalidate()
                    playgroundStreamTimer = nil
                    playgroundOutput = ""
                    isPlaygroundBusy = true
                    playgroundStatus = "正在智能识别…"

                    DispatchQueue.global(qos: .userInitiated).async {
                        let t0 = CFAbsoluteTimeGetCurrent()
                        let analysis = eng.analyzeForMultiProfile(
                            inputSnapshot,
                            profiles: profilesSnapshot,
                            preferredProfileID: selectedIDSnapshot,
                            onPartialDecrypted: { partialPlain, _ in
                                DispatchQueue.main.async {
                                    if isPlaygroundBusy {
                                        playgroundOutput = partialPlain
                                    }
                                }
                            }
                        )
                        switch analysis {
                        case .decrypted(let match):
                            let elapsedMs = max(1, Int(((CFAbsoluteTimeGetCurrent() - t0) * 1000.0).rounded()))
                            DispatchQueue.main.async {
                                playgroundStatus = "已匹配「\(match.profile.name)」还原成功 · \(elapsedMs) ms"
                                startSmoothPlaygroundReveal(from: playgroundOutput, to: match.plaintext)
                            }
                        case .needsEncryption(let text):
                            var streamedAccum = ""
                            let encResult = Result {
                                try eng.encrypt(
                                    text,
                                    using: chosen,
                                    onStreamDelta: { delta in
                                        streamedAccum += delta
                                        let snap = streamedAccum
                                        DispatchQueue.main.async {
                                            if isPlaygroundBusy {
                                                playgroundOutput = snap
                                            }
                                        }
                                    }
                                )
                            }
                            let elapsedMs = max(1, Int(((CFAbsoluteTimeGetCurrent() - t0) * 1000.0).rounded()))
                            DispatchQueue.main.async {
                                switch encResult {
                                case .success(let c):
                                    playgroundStatus = "识别为原文 · 已用「\(chosen.name) · \(chosen.encodingStyle.shortBadge)」加密（\(c.count) 字符 · \(elapsedMs) ms）"
                                    startSmoothPlaygroundReveal(from: playgroundOutput, to: c)
                                case .failure(let error):
                                    isPlaygroundBusy = false
                                    playgroundStatus = "转换失败：\(error.localizedDescription)"
                                }
                            }
                        case .error(let msg):
                            DispatchQueue.main.async {
                                isPlaygroundBusy = false
                                playgroundStatus = "提示：\(msg)"
                            }
                        }
                    }
                } label: {
                    Label("智能识别（同 \(settings.hotKeyDisplayString)）", systemImage: "wand.and.stars")
                        .lineLimit(1)
                }
                .buttonStyle(.bordered)
                .disabled(isPlaygroundBusy)
                .fixedSize()

                if isPlaygroundBusy {
                    ProgressView()
                        .controlSize(.small)
                        .fixedSize()
                }

                Spacer(minLength: 8)

                Button {
                    if !playgroundOutput.isEmpty {
                        playgroundInput = playgroundOutput
                        playgroundStatus = "已填入输入区，可点击「智能识别」验证还原"
                    }
                } label: {
                    Label("填入输入区 ↑", systemImage: "arrow.up.doc")
                        .lineLimit(1)
                }
                .buttonStyle(.bordered)
                .disabled(playgroundOutput.isEmpty)
                .fixedSize()
            }

            // Bottom Workbench Panel: Result
            VStack(spacing: 0) {
                HStack(spacing: 8) {
                    Image(systemName: "sparkles")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(.secondary)
                    Text("转换 / 还原结果")
                        .font(.system(size: 12, weight: .semibold))
                        .lineLimit(1)
                        .fixedSize()

                    Text(playgroundStatus.isEmpty ? "支持 ⌘A / ⌘C / ⌘V" : playgroundStatus)
                        .font(.system(size: 11))
                        .foregroundStyle(playgroundStatus.isEmpty ? Color.secondary.opacity(0.65) : Color.accentColor)
                        .lineLimit(1)
                        .truncationMode(.tail)

                    Spacer(minLength: 6)

                    Button {
                        SystemTextBridge.copySensitiveText(playgroundOutput)
                        playgroundStatus = "已隐私复制（30 秒后自动清空）"
                        playgroundCopied = true
                        DispatchQueue.main.asyncAfter(deadline: .now() + 1.3) {
                            playgroundCopied = false
                        }
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: playgroundCopied ? "checkmark" : "doc.on.doc")
                                .font(.system(size: 10.5, weight: .medium))
                            Text(playgroundCopied ? "已复制" : "复制")
                                .font(.system(size: 11, weight: .medium))
                                .lineLimit(1)
                        }
                        .padding(.horizontal, 9)
                        .padding(.vertical, 3.5)
                        .background(Color.primary.opacity(0.08))
                        .clipShape(Capsule())
                    }
                    .buttonStyle(.plain)
                    .disabled(playgroundOutput.isEmpty)
                    .opacity(playgroundOutput.isEmpty ? 0.42 : 1.0)
                    .fixedSize()
                }
                .padding(.horizontal, 12)
                .frame(height: 34)
                .background(Color.primary.opacity(0.035))

                Divider()
                    .opacity(0.35)

                ScrollView {
                    Text(playgroundOutput.isEmpty ? "点击上方按钮查看加密或还原结果…" : playgroundOutput)
                        .font(.system(size: 13.5))
                        .lineSpacing(3)
                        .foregroundStyle(playgroundOutput.isEmpty ? .tertiary : .primary)
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 9)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(Color(nsColor: .textBackgroundColor).opacity(0.75))
            )
            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .strokeBorder(Color.primary.opacity(0.11), lineWidth: 1)
            )
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 16)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }

    private func startSmoothPlaygroundReveal(from currentShown: String, to fullTarget: String) {
        playgroundStreamTimer?.invalidate()
        let chars = Array(fullTarget)
        if chars.isEmpty {
            playgroundOutput = ""
            isPlaygroundBusy = false
            return
        }
        // If engine completed faster than 2 frames, start a crisp 60fps progressive reveal from initial slice
        var idx = currentShown == fullTarget ? min(chars.count, max(2, min(6, (chars.count + 5) / 6))) : min(currentShown.count, chars.count)
        if idx >= chars.count {
            playgroundOutput = fullTarget
            isPlaygroundBusy = false
            return
        }
        playgroundOutput = String(chars.prefix(idx))
        playgroundStreamTimer = Timer.scheduledTimer(withTimeInterval: 0.016, repeats: true) { timer in
            let rem = chars.count - idx
            if rem <= 0 {
                timer.invalidate()
                playgroundStreamTimer = nil
                playgroundOutput = fullTarget
                isPlaygroundBusy = false
                return
            }
            let step = max(4, (rem + 4) / 5)
            idx = min(chars.count, idx + step)
            playgroundOutput = String(chars.prefix(idx))
            if idx >= chars.count {
                timer.invalidate()
                playgroundStreamTimer = nil
                isPlaygroundBusy = false
            }
        }
    }
}
