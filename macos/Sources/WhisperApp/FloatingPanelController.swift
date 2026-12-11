import Foundation
import AppKit
import SwiftUI
import Carbon
import QuartzCore
import WhisperCore

private final class NonActivatingPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

private enum PanelContentMode {
    case decrypted
    case profilePicker
    case encryptedToast(groupName: String?)
    case processing
    case warning(String)
}

private enum PanelPlacement {
    case aboveAnchor(NSRect)
    case bottomCenterOfScreen(near: NSRect?)
}

private final class PickerState: ObservableObject {
    @Published var highlightedIndex: Int

    init(highlightedIndex: Int = 0) {
        self.highlightedIndex = highlightedIndex
    }
}

private final class DecryptedStreamState: ObservableObject {
    @Published var displayedText: String
    @Published var groupName: String?
    @Published var isStreaming: Bool
    @Published var layout: (width: CGFloat, height: CGFloat, needsScroll: Bool)
    var fullLatestText: String

    init(initialText: String, fullText: String, groupName: String?, isStreaming: Bool) {
        self.displayedText = initialText
        self.fullLatestText = fullText
        self.groupName = groupName
        self.isStreaming = isStreaming
        let hasBadge = (groupName?.isEmpty == false)
        self.layout = DecryptedPopoverView.measureTextLayout(
            initialText.isEmpty ? "…" : initialText,
            sizingReference: fullText.isEmpty ? "…" : fullText,
            hasGroupBadge: hasBadge
        )
    }
}

private final class ProcessingToastState: ObservableObject {
    @Published var message: String
    init(message: String) {
        self.message = message
    }
}

private struct DecryptedPopoverView: View {
    @ObservedObject var state: DecryptedStreamState
    let onCopy: () -> Void
    let onClose: () -> Void

    @State private var copied = false

    private var textBody: some View {
        Text(state.displayedText.isEmpty ? " " : state.displayedText)
            .font(.system(size: 14, weight: .regular))
            .lineSpacing(3)
            .foregroundStyle(.primary)
            .textSelection(.enabled)
            .frame(width: state.layout.width, alignment: .leading)
            .fixedSize(horizontal: false, vertical: true)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center, spacing: 6) {
                HStack(spacing: 5) {
                    Text("原文")
                        .font(.system(size: 12, weight: .medium))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .fixedSize()

                    if let groupName = state.groupName, !groupName.isEmpty {
                        Text(groupName)
                            .font(.system(size: 10.5, weight: .medium))
                            .foregroundStyle(.primary.opacity(0.8))
                            .lineLimit(1)
                            .truncationMode(.tail)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 1.5)
                            .background(Color.accentColor.opacity(0.18))
                            .clipShape(Capsule())
                            .frame(maxWidth: 96, alignment: .leading)
                    }

                    if state.isStreaming {
                        Circle()
                            .fill(Color.cyan)
                            .frame(width: 5.5, height: 5.5)
                    }
                }

                Spacer(minLength: 10)

                Button {
                    onCopy()
                    copied = true
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) {
                        copied = false
                    }
                } label: {
                    HStack(spacing: 4) {
                        Image(systemName: copied ? "checkmark" : "doc.on.doc")
                            .font(.system(size: 10.5, weight: .medium))
                        Text(copied ? "已复制" : "复制")
                            .font(.system(size: 11.5, weight: .medium))
                            .lineLimit(1)
                    }
                    .fixedSize()
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3.5)
                    .background(Color.primary.opacity(0.09))
                    .clipShape(Capsule())
                }
                .buttonStyle(.plain)
                .fixedSize()

                Button(action: onClose) {
                    Image(systemName: "xmark")
                        .font(.system(size: 9.5, weight: .bold))
                        .foregroundStyle(.secondary)
                        .frame(width: 20, height: 20)
                        .background(Color.primary.opacity(0.08))
                        .clipShape(Circle())
                }
                .buttonStyle(.plain)
                .fixedSize()
            }

            Divider()
                .opacity(0.4)

            if state.layout.needsScroll {
                ScrollView(.vertical, showsIndicators: true) {
                    textBody
                }
                .frame(width: state.layout.width, height: state.layout.height)
            } else {
                textBody
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .frame(width: state.layout.width + 28)
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.16), lineWidth: 0.75)
        )
    }

    static func measureTextLayout(
        _ displayedText: String,
        sizingReference: String? = nil,
        hasGroupBadge: Bool
    ) -> (width: CGFloat, height: CGFloat, needsScroll: Bool) {
        let font = NSFont.systemFont(ofSize: 14, weight: .regular)
        let paragraph = NSMutableParagraphStyle()
        paragraph.lineSpacing = 3
        paragraph.lineBreakMode = .byWordWrapping
        let attrs: [NSAttributedString.Key: Any] = [
            .font: font,
            .paragraphStyle: paragraph
        ]
        let refText = sizingReference ?? displayedText
        let refAttr = NSAttributedString(string: refText.isEmpty ? " " : refText, attributes: attrs)
        let dispAttr = NSAttributedString(string: displayedText.isEmpty ? " " : displayedText, attributes: attrs)
        let minTextWidth: CGFloat = hasGroupBadge ? 228 : 186
        let maxTextWidth: CGFloat = 320

        let singleProbe = refAttr.boundingRect(
            with: NSSize(width: maxTextWidth, height: 10_000),
            options: [.usesLineFragmentOrigin, .usesFontLeading]
        )
        let clampedWidth = ceil(min(max(singleProbe.width + 6, minTextWidth), maxTextWidth))

        let wrappedProbe = dispAttr.boundingRect(
            with: NSSize(width: clampedWidth, height: 10_000),
            options: [.usesLineFragmentOrigin, .usesFontLeading]
        )
        let exactHeight = ceil(wrappedProbe.height + 4)
        let maxScrollHeight: CGFloat = 210

        if exactHeight > maxScrollHeight {
            return (clampedWidth, maxScrollHeight, true)
        } else {
            return (clampedWidth, max(exactHeight, 20), false)
        }
    }
}

private struct ProfilePickerView: View {
    let profiles: [PassphraseProfile]
    @ObservedObject var state: PickerState
    let onSelect: (Int) -> Void

    private var listContent: some View {
        VStack(spacing: 3) {
            ForEach(Array(profiles.enumerated()), id: \.element.id) { index, profile in
                let isHighlighted = (index == state.highlightedIndex)
                Button {
                    onSelect(index)
                } label: {
                    HStack(spacing: 8) {
                        if index < 9 {
                            Text("\(index + 1)")
                                .font(.system(size: 10.5, weight: .bold, design: .monospaced))
                                .frame(width: 18, height: 18)
                                .background(isHighlighted ? Color.white.opacity(0.22) : Color.primary.opacity(0.08))
                                .clipShape(RoundedRectangle(cornerRadius: 4.5, style: .continuous))
                        }

                        Text(profile.name.isEmpty ? "未命名分组" : profile.name)
                            .font(.system(size: 13, weight: isHighlighted ? .semibold : .regular))
                            .lineLimit(1)
                            .truncationMode(.tail)

                        Spacer(minLength: 8)

                        if profile.encodingStyle != .hanziDot {
                            Text(profile.encodingStyle.shortBadge)
                                .font(.system(size: 9.5, weight: .medium))
                                .foregroundStyle(isHighlighted ? Color.white.opacity(0.92) : Color.secondary)
                                .padding(.horizontal, 5)
                                .padding(.vertical, 1)
                                .background(isHighlighted ? Color.white.opacity(0.2) : Color.primary.opacity(0.07))
                                .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
                                .fixedSize()
                        }

                        if isHighlighted {
                            Image(systemName: "return")
                                .font(.system(size: 10, weight: .semibold))
                                .opacity(0.85)
                        }
                    }
                    .foregroundStyle(isHighlighted ? Color.white : Color.primary)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 6)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(
                        RoundedRectangle(cornerRadius: 7, style: .continuous)
                            .fill(isHighlighted ? Color.accentColor : Color.clear)
                    )
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .id(index)
                .onHover { hovering in
                    if hovering && state.highlightedIndex != index {
                        state.highlightedIndex = index
                    }
                }
            }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Text("选择加密分组")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .fixedSize()
                Spacer()
                Text("1-9 / ↩")
                    .font(.system(size: 10.5, weight: .medium, design: .monospaced))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
                    .fixedSize()
            }
            .padding(.horizontal, 4)

            Divider()
                .opacity(0.35)

            if profiles.count > 7 {
                ScrollViewReader { proxy in
                    ScrollView(.vertical, showsIndicators: true) {
                        listContent
                    }
                    .frame(height: 224)
                    .onAppear {
                        proxy.scrollTo(state.highlightedIndex, anchor: .center)
                    }
                    .onChange(of: state.highlightedIndex) { newIdx in
                        withAnimation(.easeOut(duration: 0.12)) {
                            proxy.scrollTo(newIdx, anchor: .center)
                        }
                    }
                }
            } else {
                listContent
            }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 10)
        .frame(width: 248)
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.16), lineWidth: 0.75)
        )
    }
}

private struct ProcessingToastView: View {
    @ObservedObject var state: ProcessingToastState

    var body: some View {
        HStack(spacing: 8) {
            ProgressView()
                .controlSize(.small)
                .fixedSize()
            Text(state.message)
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(.primary)
                .lineLimit(1)
                .truncationMode(.head)
                .frame(maxWidth: 360, alignment: .leading)
                .fixedSize(horizontal: true, vertical: false)
        }
        .padding(.horizontal, 15)
        .padding(.vertical, 9)
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.cyan.opacity(0.35), lineWidth: 0.8)
        )
    }
}

private struct StatusToastView: View {
    let icon: String
    let tint: Color
    let message: String
    let wrapsMultiLine: Bool

    var body: some View {
        HStack(spacing: 7) {
            Image(systemName: icon)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(tint)
                .fixedSize()
            if wrapsMultiLine {
                Text(message)
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(.primary)
                    .frame(width: 360, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                Text(message)
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(.primary)
                    .lineLimit(1)
                    .fixedSize()
            }
        }
        .padding(.horizontal, 15)
        .padding(.vertical, 9)
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(tint.opacity(0.35), lineWidth: 0.8)
        )
    }

    static func shouldWrapMultiLine(_ message: String) -> Bool {
        let font = NSFont.systemFont(ofSize: 13, weight: .medium)
        let attrStr = NSAttributedString(string: message, attributes: [.font: font])
        return attrStr.size().width > 360
    }
}

/// Manages the compact, hug-to-content decrypted popover, the quick group picker above the selection,
/// and the fixed bottom-center HUD pill for status / warning toasts.
public final class FloatingPanelController {
    private var panel: NonActivatingPanel?
    private var activeHostingView: NSView?
    private var activeEffectView: NSVisualEffectView?
    private var activePlacement: PanelPlacement?
    private var dismissTimer: Timer?
    private var streamRevealTimer: Timer?
    private var globalMouseMonitor: Any?
    private var globalKeyMonitor: Any?
    private var localKeyMonitor: Any?

    // Streaming Decrypted Popover state
    private var decryptedState: DecryptedStreamState?
    private var streamTargetChars: [Character] = []
    private var streamRevealedCount: Int = 0
    private var streamProducerDone: Bool = false
    private var streamAnchorRect: NSRect = .zero

    // Processing HUD live preview state
    private var processingState: ProcessingToastState?

    // Quick Group Picker state & active CGEventTap
    private var pickerProfiles: [PassphraseProfile] = []
    private var pickerState: PickerState?
    private var pickerSelectHandler: ((PassphraseProfile) -> Void)?
    private var pickerCancelHandler: (() -> Void)?
    private var keyEventTap: CFMachPort?
    private var keyEventRunLoopSource: CFRunLoopSource?

    public init() {}

    deinit {
        dismiss()
    }

    public func showDecrypted(_ plaintext: String, matchedProfileName: String? = nil, above anchorRect: NSRect) {
        updateStreamingDecrypted(
            plaintext,
            matchedProfileName: matchedProfileName,
            isFinal: true,
            above: anchorRect
        )
    }

    public func updateStreamingDecrypted(
        _ partialOrFinalText: String,
        matchedProfileName: String? = nil,
        isFinal: Bool,
        above anchorRect: NSRect
    ) {
        let newChars = Array(partialOrFinalText)
        if let state = decryptedState, panel != nil {
            state.fullLatestText = partialOrFinalText
            if let name = matchedProfileName {
                state.groupName = name
            }
            streamTargetChars = newChars
            streamProducerDone = isFinal
            streamAnchorRect = anchorRect
            if streamRevealTimer == nil && (streamRevealedCount < streamTargetChars.count || !isFinal) {
                startStreamRevealTimer()
            } else if isFinal && streamRevealedCount >= streamTargetChars.count {
                state.isStreaming = false
                refreshDecryptedPanelGeometry()
            }
            return
        }

        // First frame: start with an immediate crisp initial slice and smoothly stream the rest at 60fps
        let initCount = min(newChars.count, max(2, min(6, (newChars.count + 5) / 6)))
        let initSlice = String(newChars.prefix(initCount))
        let doneImmediately = isFinal && (initCount >= newChars.count)

        let state = DecryptedStreamState(
            initialText: initSlice,
            fullText: partialOrFinalText,
            groupName: matchedProfileName,
            isStreaming: !doneImmediately
        )
        self.streamTargetChars = newChars
        self.streamRevealedCount = initCount
        self.streamProducerDone = isFinal
        self.streamAnchorRect = anchorRect

        present(
            mode: .decrypted,
            placement: .aboveAnchor(anchorRect),
            autoHideAfter: nil,
            preparedDecryptedState: state
        )

        if !doneImmediately {
            startStreamRevealTimer()
        }
    }

    private func startStreamRevealTimer() {
        streamRevealTimer?.invalidate()
        streamRevealTimer = Timer.scheduledTimer(withTimeInterval: 0.016, repeats: true) { [weak self] _ in
            self?.tickStreamReveal()
        }
    }

    private func tickStreamReveal() {
        guard let state = decryptedState, panel != nil else {
            streamRevealTimer?.invalidate()
            streamRevealTimer = nil
            return
        }

        let total = streamTargetChars.count
        if streamRevealedCount < total {
            let rem = total - streamRevealedCount
            let step = max(3, (rem + 4) / 5)
            streamRevealedCount = min(total, streamRevealedCount + step)
            state.displayedText = String(streamTargetChars.prefix(streamRevealedCount))
            refreshDecryptedPanelGeometry()
        }

        if streamProducerDone && streamRevealedCount >= total {
            state.isStreaming = false
            streamRevealTimer?.invalidate()
            streamRevealTimer = nil
        }
    }

    private func refreshDecryptedPanelGeometry() {
        guard let state = decryptedState,
              let currentPanel = panel,
              let hosting = activeHostingView,
              let effect = activeEffectView else { return }

        let hasBadge = (state.groupName?.isEmpty == false)
        let newLayout = DecryptedPopoverView.measureTextLayout(
            state.displayedText,
            sizingReference: state.fullLatestText,
            hasGroupBadge: hasBadge
        )
        let layoutChanged = (newLayout.width != state.layout.width ||
                             newLayout.height != state.layout.height ||
                             newLayout.needsScroll != state.layout.needsScroll)
        if layoutChanged {
            state.layout = newLayout
            hosting.layoutSubtreeIfNeeded()
            let newSize = hosting.fittingSize
            effect.frame = NSRect(origin: .zero, size: newSize)
            hosting.frame = effect.bounds
            let newOrigin = calculatePanelOrigin(panelSize: newSize, above: streamAnchorRect)
            currentPanel.setFrame(NSRect(origin: newOrigin, size: newSize), display: true)
            currentPanel.invalidateShadow()
        }
    }

    public func showProfilePicker(
        profiles: [PassphraseProfile],
        initialSelectedID: UUID,
        above anchorRect: NSRect,
        onSelect: @escaping (PassphraseProfile) -> Void,
        onCancel: @escaping () -> Void
    ) {
        dismiss()
        guard !profiles.isEmpty else {
            onCancel()
            return
        }

        let initialIdx = profiles.firstIndex(where: { $0.id == initialSelectedID }) ?? 0
        self.pickerProfiles = profiles
        self.pickerState = PickerState(highlightedIndex: initialIdx)
        self.pickerSelectHandler = onSelect
        self.pickerCancelHandler = onCancel

        present(
            mode: .profilePicker,
            placement: .aboveAnchor(anchorRect),
            autoHideAfter: nil
        )
        installPickerKeyTap()
    }

    public func showEncryptedToast(profileName: String? = nil, near anchorRect: NSRect? = nil) {
        present(
            mode: .encryptedToast(groupName: profileName),
            placement: .bottomCenterOfScreen(near: anchorRect),
            autoHideAfter: 1.15
        )
    }

    public func showProcessing(_ message: String, near anchorRect: NSRect? = nil) {
        if let procState = processingState, let currentPanel = panel,
           let hosting = activeHostingView, let effect = activeEffectView {
            procState.message = message
            hosting.layoutSubtreeIfNeeded()
            let newSize = hosting.fittingSize
            effect.frame = NSRect(origin: .zero, size: newSize)
            hosting.frame = effect.bounds
            let origin = calculateBottomCenterOrigin(panelSize: newSize, near: anchorRect)
            currentPanel.setFrame(NSRect(origin: origin, size: newSize), display: true)
            return
        }
        let state = ProcessingToastState(message: message)
        present(
            mode: .processing,
            placement: .bottomCenterOfScreen(near: anchorRect),
            autoHideAfter: nil,
            preparedProcessingState: state
        )
    }

    public func showWarning(_ message: String, near anchorRect: NSRect? = nil) {
        present(
            mode: .warning(message),
            placement: .bottomCenterOfScreen(near: anchorRect),
            autoHideAfter: 3.2
        )
    }

    public func dismiss() {
        dismissTimer?.invalidate()
        dismissTimer = nil
        streamRevealTimer?.invalidate()
        streamRevealTimer = nil

        removePickerKeyTap()

        if let monitor = globalMouseMonitor {
            NSEvent.removeMonitor(monitor)
            globalMouseMonitor = nil
        }
        if let monitor = globalKeyMonitor {
            NSEvent.removeMonitor(monitor)
            globalKeyMonitor = nil
        }
        if let monitor = localKeyMonitor {
            NSEvent.removeMonitor(monitor)
            localKeyMonitor = nil
        }

        panel?.orderOut(nil)
        panel = nil
        activeHostingView = nil
        activeEffectView = nil
        activePlacement = nil
        decryptedState = nil
        processingState = nil
        streamTargetChars = []
        streamRevealedCount = 0
        streamProducerDone = false

        let pendingCancel = pickerCancelHandler
        pickerCancelHandler = nil
        pickerSelectHandler = nil
        pickerProfiles = []
        pickerState = nil
        pendingCancel?()
    }

    private func confirmPickerSelection(at index: Int) {
        guard index >= 0, index < pickerProfiles.count else { return }
        let chosen = pickerProfiles[index]
        let selectHandler = pickerSelectHandler

        // Clear cancel handler BEFORE calling dismiss() so onCancel does not fire on confirmation
        pickerCancelHandler = nil
        pickerSelectHandler = nil
        dismiss()
        selectHandler?(chosen)
    }

    private func present(
        mode: PanelContentMode,
        placement: PanelPlacement,
        autoHideAfter: TimeInterval?,
        preparedDecryptedState: DecryptedStreamState? = nil,
        preparedProcessingState: ProcessingToastState? = nil
    ) {
        // Clear any non-picker leftovers if present() is invoked directly
        if case .profilePicker = mode {
            // showProfilePicker already dismissed and prepared picker state
        } else {
            dismiss()
        }

        self.decryptedState = preparedDecryptedState
        self.processingState = preparedProcessingState

        let rootView: AnyView
        let ignoreMouse: Bool
        let cornerRadius: CGFloat
        let allowDrag: Bool

        switch mode {
        case .decrypted:
            guard let state = self.decryptedState else { return }
            rootView = AnyView(DecryptedPopoverView(
                state: state,
                onCopy: { [weak self, weak state] in
                    guard let state = state else { return }
                    let full = state.fullLatestText
                    SystemTextBridge.copySensitiveText(full)
                    state.displayedText = full
                    state.isStreaming = false
                    self?.streamRevealedCount = self?.streamTargetChars.count ?? 0
                    self?.streamRevealTimer?.invalidate()
                    self?.streamRevealTimer = nil
                    self?.refreshDecryptedPanelGeometry()
                },
                onClose: { [weak self] in
                    self?.dismiss()
                }
            ))
            ignoreMouse = false
            cornerRadius = 12
            allowDrag = true

        case .profilePicker:
            guard let state = self.pickerState else { return }
            rootView = AnyView(ProfilePickerView(
                profiles: pickerProfiles,
                state: state,
                onSelect: { [weak self] idx in
                    self?.confirmPickerSelection(at: idx)
                }
            ))
            ignoreMouse = false
            cornerRadius = 12
            allowDrag = false

        case .encryptedToast(let groupName):
            let msg = (groupName?.isEmpty == false) ? "已转换 · \(groupName!)" : "已转换"
            rootView = AnyView(StatusToastView(
                icon: "sparkles",
                tint: .cyan,
                message: msg,
                wrapsMultiLine: StatusToastView.shouldWrapMultiLine(msg)
            ))
            ignoreMouse = true
            cornerRadius = 14
            allowDrag = false

        case .processing:
            guard let procState = self.processingState else { return }
            rootView = AnyView(ProcessingToastView(state: procState))
            ignoreMouse = true
            cornerRadius = 14
            allowDrag = false

        case .warning(let msg):
            rootView = AnyView(StatusToastView(
                icon: "exclamationmark.circle.fill",
                tint: .orange,
                message: msg,
                wrapsMultiLine: StatusToastView.shouldWrapMultiLine(msg)
            ))
            ignoreMouse = false
            cornerRadius = 14
            allowDrag = false
        }

        let hostingView = NSHostingView(rootView: rootView)
        hostingView.sizingOptions = [.intrinsicContentSize]
        hostingView.layoutSubtreeIfNeeded()
        let contentSize = hostingView.fittingSize

        let effectView = makeEffectContainer(size: contentSize, cornerRadius: cornerRadius)
        hostingView.frame = effectView.bounds
        hostingView.autoresizingMask = [.width, .height]
        effectView.addSubview(hostingView)
        self.activeHostingView = hostingView
        self.activeEffectView = effectView

        let newPanel = NonActivatingPanel(
            contentRect: NSRect(origin: .zero, size: contentSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        newPanel.level = .floating
        newPanel.isOpaque = false
        newPanel.backgroundColor = .clear
        newPanel.hasShadow = true
        newPanel.hidesOnDeactivate = false
        newPanel.ignoresMouseEvents = ignoreMouse
        newPanel.isMovableByWindowBackground = allowDrag
        newPanel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        newPanel.contentView = effectView
        newPanel.setContentSize(contentSize)
        newPanel.invalidateShadow()

        let origin: NSPoint
        switch placement {
        case .aboveAnchor(let anchorRect):
            origin = calculatePanelOrigin(panelSize: contentSize, above: anchorRect)
            newPanel.setFrameOrigin(origin)
            newPanel.alphaValue = 0.0
            newPanel.orderFrontRegardless()
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.14
                newPanel.animator().alphaValue = 1.0
            }

        case .bottomCenterOfScreen(let nearRect):
            origin = calculateBottomCenterOrigin(panelSize: contentSize, near: nearRect)
            newPanel.setFrameOrigin(NSPoint(x: origin.x, y: origin.y - 8))
            newPanel.alphaValue = 0.0
            newPanel.orderFrontRegardless()
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.18
                ctx.timingFunction = CAMediaTimingFunction(name: .easeOut)
                newPanel.animator().setFrameOrigin(origin)
                newPanel.animator().alphaValue = 1.0
            }
        }

        self.panel = newPanel
        self.activePlacement = placement

        globalMouseMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in
            guard let self = self, let currentPanel = self.panel else { return }
            let loc = NSEvent.mouseLocation
            if !currentPanel.frame.contains(loc) {
                DispatchQueue.main.async {
                    self.dismiss()
                }
            }
        }

        // For non-picker panels, allow quick Escape dismissal via passive monitors
        if case .profilePicker = mode {
            // Active CGEventTap handles all keys (1-9, arrows, Return, Esc) cleanly and swallows them
        } else {
            globalKeyMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
                if event.keyCode == UInt16(kVK_Escape) {
                    DispatchQueue.main.async {
                        self?.dismiss()
                    }
                }
            }
            localKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                if event.keyCode == UInt16(kVK_Escape), self?.panel != nil {
                    self?.dismiss()
                    return nil
                }
                return event
            }
        }

        if let delay = autoHideAfter {
            dismissTimer = Timer.scheduledTimer(withTimeInterval: delay, repeats: false) { [weak self, weak newPanel] _ in
                self?.fadeOutAndDismiss(targetPanel: newPanel)
            }
        }
    }

    // MARK: - Active CGEventTap for Quick Group Picker

    private func installPickerKeyTap() {
        removePickerKeyTap()

        let mask = CGEventMask(1 << CGEventType.keyDown.rawValue)
        let userInfo = Unmanaged.passUnretained(self).toOpaque()

        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .defaultTap,
            eventsOfInterest: mask,
            callback: { _, type, event, userInfo in
                guard let userInfo = userInfo else {
                    return Unmanaged.passUnretained(event)
                }
                let controller = Unmanaged<FloatingPanelController>.fromOpaque(userInfo).takeUnretainedValue()
                return controller.handlePickerKeyEvent(type: type, event: event)
            },
            userInfo: userInfo
        ) else {
            return
        }

        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)

        self.keyEventTap = tap
        self.keyEventRunLoopSource = source
    }

    private func removePickerKeyTap() {
        if let tap = keyEventTap {
            CGEvent.tapEnable(tap: tap, enable: false)
            if let source = keyEventRunLoopSource {
                CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes)
            }
            CFMachPortInvalidate(tap)
        }
        keyEventTap = nil
        keyEventRunLoopSource = nil
    }

    private func handlePickerKeyEvent(type: CGEventType, event: CGEvent) -> Unmanaged<CGEvent>? {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let tap = keyEventTap {
                CGEvent.tapEnable(tap: tap, enable: true)
            }
            return Unmanaged.passUnretained(event)
        }

        guard type == .keyDown, panel != nil, let state = pickerState, !pickerProfiles.isEmpty else {
            return Unmanaged.passUnretained(event)
        }

        // If user holds Command (e.g. Cmd+Tab), cancel picker and let system shortcut pass through
        if event.flags.contains(.maskCommand) {
            DispatchQueue.main.async { [weak self] in
                self?.dismiss()
            }
            return Unmanaged.passUnretained(event)
        }

        let keyCode = Int(event.getIntegerValueField(.keyboardEventKeycode))
        let count = pickerProfiles.count

        // Digits 1..9 (main keyboard + numeric keypad — non-sequential Carbon keycodes!)
        if let digitIdx = Self.digitIndex(for: keyCode) {
            if digitIdx < count {
                DispatchQueue.main.async { [weak self] in
                    self?.confirmPickerSelection(at: digitIdx)
                }
            }
            return nil // Swallow digit so WeChat's selected text isn't overwritten
        }

        switch keyCode {
        case kVK_UpArrow:
            DispatchQueue.main.async {
                state.highlightedIndex = (state.highlightedIndex - 1 + count) % count
            }
            return nil

        case kVK_DownArrow, kVK_Tab:
            DispatchQueue.main.async {
                state.highlightedIndex = (state.highlightedIndex + 1) % count
            }
            return nil

        case kVK_Return, kVK_ANSI_KeypadEnter, kVK_Space:
            let idx = state.highlightedIndex
            DispatchQueue.main.async { [weak self] in
                self?.confirmPickerSelection(at: idx)
            }
            return nil

        case kVK_Escape:
            DispatchQueue.main.async { [weak self] in
                self?.dismiss()
            }
            return nil

        default:
            // Swallow other keystrokes while picker is visible to protect selected text in WeChat
            return nil
        }
    }

    private static func digitIndex(for keyCode: Int) -> Int? {
        switch keyCode {
        case kVK_ANSI_1, kVK_ANSI_Keypad1: return 0
        case kVK_ANSI_2, kVK_ANSI_Keypad2: return 1
        case kVK_ANSI_3, kVK_ANSI_Keypad3: return 2
        case kVK_ANSI_4, kVK_ANSI_Keypad4: return 3
        case kVK_ANSI_5, kVK_ANSI_Keypad5: return 4
        case kVK_ANSI_6, kVK_ANSI_Keypad6: return 5
        case kVK_ANSI_7, kVK_ANSI_Keypad7: return 6
        case kVK_ANSI_8, kVK_ANSI_Keypad8: return 7
        case kVK_ANSI_9, kVK_ANSI_Keypad9: return 8
        default: return nil
        }
    }

    // MARK: - Native Visual Effect Container & Masking

    private func makeEffectContainer(size: NSSize, cornerRadius: CGFloat) -> NSVisualEffectView {
        let view = NSVisualEffectView(frame: NSRect(origin: .zero, size: size))
        view.material = .popover
        view.blendingMode = .behindWindow
        view.state = .active
        view.wantsLayer = true
        view.layer?.cornerRadius = cornerRadius
        view.layer?.cornerCurve = .continuous
        view.layer?.masksToBounds = true
        view.maskImage = Self.makeRoundedMaskImage(cornerRadius: cornerRadius)
        return view
    }

    private static func makeRoundedMaskImage(cornerRadius: CGFloat) -> NSImage {
        let edge = cornerRadius * 2 + 2
        let size = NSSize(width: edge, height: edge)
        let image = NSImage(size: size, flipped: false) { rect in
            NSColor.black.setFill()
            NSBezierPath(roundedRect: rect, xRadius: cornerRadius, yRadius: cornerRadius).fill()
            return true
        }
        image.capInsets = NSEdgeInsets(
            top: cornerRadius,
            left: cornerRadius,
            bottom: cornerRadius,
            right: cornerRadius
        )
        image.resizingMode = .stretch
        return image
    }

    private func fadeOutAndDismiss(targetPanel: NonActivatingPanel?) {
        guard let target = targetPanel, self.panel === target else { return }
        let isBottomCenter: Bool
        if case .bottomCenterOfScreen = activePlacement {
            isBottomCenter = true
        } else {
            isBottomCenter = false
        }

        NSAnimationContext.runAnimationGroup({ ctx in
            ctx.duration = 0.18
            target.animator().alphaValue = 0.0
            if isBottomCenter {
                let cur = target.frame.origin
                target.animator().setFrameOrigin(NSPoint(x: cur.x, y: cur.y - 6))
            }
        }, completionHandler: { [weak self, weak target] in
            guard let self = self, let target = target, self.panel === target else { return }
            self.dismiss()
        })
    }

    private func calculateBottomCenterOrigin(panelSize: NSSize, near anchorRect: NSRect?) -> NSPoint {
        let screen: NSScreen?
        if let rect = anchorRect {
            screen = NSScreen.screens.first(where: { $0.frame.contains(NSPoint(x: rect.midX, y: rect.midY)) })
                ?? NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) })
                ?? NSScreen.main
                ?? NSScreen.screens.first
        } else {
            screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) })
                ?? NSScreen.main
                ?? NSScreen.screens.first
        }

        let visibleFrame = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let minX = visibleFrame.minX + 8
        let maxX = max(minX, visibleFrame.maxX - panelSize.width - 8)
        let x = min(max(visibleFrame.midX - panelSize.width / 2, minX), maxX)
        let y = visibleFrame.minY + 36

        return NSPoint(x: round(x), y: round(y))
    }

    private func calculatePanelOrigin(panelSize: NSSize, above anchorRect: NSRect) -> NSPoint {
        let screen = NSScreen.screens.first(where: { $0.frame.contains(NSPoint(x: anchorRect.midX, y: anchorRect.midY)) })
            ?? NSScreen.main
            ?? NSScreen.screens.first

        let visibleFrame = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let shadowInset: CGFloat = 0
        let gap: CGFloat = 8

        var x = anchorRect.midX - panelSize.width / 2
        var y = anchorRect.maxY + gap - shadowInset

        if y + panelSize.height - shadowInset > visibleFrame.maxY {
            let belowY = anchorRect.minY - panelSize.height - gap + shadowInset
            if belowY + shadowInset >= visibleFrame.minY {
                y = belowY
            } else {
                y = visibleFrame.maxY - panelSize.height - 4
            }
        }

        let minX = visibleFrame.minX + 4
        let maxX = max(minX, visibleFrame.maxX - panelSize.width - 4)
        x = min(max(x, minX), maxX)

        let minY = visibleFrame.minY + 4
        let maxY = max(minY, visibleFrame.maxY - panelSize.height - 4)
        y = min(max(y, minY), maxY)

        return NSPoint(x: round(x), y: round(y))
    }
}
