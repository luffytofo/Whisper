import Foundation
import AppKit
import ApplicationServices
import Carbon

public struct PasteboardSnapshot {
    let items: [[NSPasteboard.PasteboardType: Data]]
}

public struct SelectionCapture {
    public let text: String
    /// Bounding rect of the selection or chat bubble in Cocoa screen coordinates (origin bottom-left).
    public let anchorRect: NSRect
    public let usedAXBounds: Bool
    public let savedPasteboard: PasteboardSnapshot?
}

/// Bridges Accessibility API and synthetic clipboard operations to seamlessly read & replace
/// selected text across macOS apps, including WeChat's custom chat bubbles.
public final class SystemTextBridge {
    public static var bundleIdentifier: String {
        Bundle.main.bundleIdentifier ?? "com.whisper.macos"
    }

    public static func isAccessibilityTrusted(prompt: Bool = false) -> Bool {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        let options = [key: prompt] as CFDictionary
        return AXIsProcessTrustedWithOptions(options)
    }

    public static func openAccessibilitySettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    /// Automatically removes stale TCC Accessibility entries left over from a previous app version
    /// (preventing the macOS "toggle looks ON in System Settings, yet permission is invalid" ghost state),
    /// then invokes `completion` on the main thread so the fresh binary can prompt cleanly.
    public static func resetStaleAccessibilityPermission(completion: @escaping () -> Void) {
        let currentBundleID = bundleIdentifier
        DispatchQueue.global(qos: .userInitiated).async {
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/tccutil")
            proc.arguments = ["reset", "Accessibility", currentBundleID]
            proc.standardOutput = Pipe()
            proc.standardError = Pipe()
            try? proc.run()
            proc.waitUntilExit()
            // Brief settle time for tccd daemon before re-registering the updated binary
            Thread.sleep(forTimeInterval: 0.15)
            DispatchQueue.main.async {
                completion()
            }
        }
    }

    /// Captures the currently selected text and its on-screen anchor rect asynchronously.
    public static func captureSelection(completion: @escaping (SelectionCapture?) -> Void) {
        let (axText, axSelectionRect) = readAXSelectionAndBounds()
        // If direct text-range bounds aren't exposed (typical for WeChat chat bubbles),
        // hit-test the accessibility element under the mouse cursor to get the exact bubble top edge!
        let bubbleRect = (axSelectionRect == nil) ? readAXElementBoundsUnderMouse() : nil
        let anchorRect = axSelectionRect ?? bubbleRect ?? mouseAnchorRect()
        let usedAX = (axSelectionRect != nil || bubbleRect != nil)

        if let text = axText, !text.isEmpty {
            completion(SelectionCapture(
                text: text,
                anchorRect: anchorRect,
                usedAXBounds: usedAX,
                savedPasteboard: nil
            ))
            return
        }

        let snapshot = snapshotPasteboard()
        let beforeCount = NSPasteboard.general.changeCount

        DispatchQueue.global(qos: .userInteractive).async {
            Self.waitForPhysicalModifiersRelease(maxWait: 0.22)
            Self.postCommandKey(keyCode: CGKeyCode(kVK_ANSI_C))

            let deadline = Date().addingTimeInterval(0.30)
            var copied: String?
            while Date() < deadline {
                Thread.sleep(forTimeInterval: 0.015)
                if NSPasteboard.general.changeCount != beforeCount {
                    copied = NSPasteboard.general.string(forType: .string)
                    break
                }
            }

            DispatchQueue.main.async {
                guard let text = copied, !text.isEmpty else {
                    Self.restorePasteboard(snapshot)
                    completion(nil)
                    return
                }
                completion(SelectionCapture(
                    text: text,
                    anchorRect: anchorRect,
                    usedAXBounds: usedAX,
                    savedPasteboard: snapshot
                ))
            }
        }
    }

    /// Replaces the currently selected text by pasting `replacement` via Cmd+V,
    /// then restores the user's previous pasteboard contents after the target app consumes it.
    public static func replaceSelection(with replacement: String, existingSnapshot: PasteboardSnapshot?, completion: @escaping () -> Void) {
        let snapshot = existingSnapshot ?? snapshotPasteboard()

        let pb = NSPasteboard.general
        pb.clearContents()
        let transientItem = NSPasteboardItem()
        transientItem.setString(replacement, forType: .string)
        transientItem.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.TransientType"))
        transientItem.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.AutoGeneratedType"))
        pb.writeObjects([transientItem])
        let pastedChangeCount = pb.changeCount

        DispatchQueue.global(qos: .userInteractive).async {
            Self.waitForPhysicalModifiersRelease(maxWait: 0.22)
            Self.postCommandKey(keyCode: CGKeyCode(kVK_ANSI_V))

            Thread.sleep(forTimeInterval: 0.32)

            DispatchQueue.main.async {
                if NSPasteboard.general.changeCount == pastedChangeCount {
                    Self.restorePasteboard(snapshot)
                }
                completion()
            }
        }
    }

    public static func restorePasteboard(_ snapshot: PasteboardSnapshot?) {
        guard let snapshot = snapshot else { return }
        let pb = NSPasteboard.general
        pb.clearContents()
        guard !snapshot.items.isEmpty else { return }

        var pbItems: [NSPasteboardItem] = []
        for itemDict in snapshot.items {
            let item = NSPasteboardItem()
            for (type, data) in itemDict {
                item.setData(data, forType: type)
            }
            pbItems.append(item)
        }
        pb.writeObjects(pbItems)
    }

    /// Writes sensitive plaintext or passphrases to the pasteboard marked as concealed & transient
    /// (preventing third-party clipboard history managers from logging them) and clears automatically.
    public static func copySensitiveText(_ text: String, autoClearAfter seconds: TimeInterval = 30) {
        let pb = NSPasteboard.general
        pb.clearContents()
        let item = NSPasteboardItem()
        item.setString(text, forType: .string)
        item.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType"))
        item.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.TransientType"))
        item.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.AutoGeneratedType"))
        pb.writeObjects([item])

        let expectedChangeCount = pb.changeCount
        if seconds > 0 {
            DispatchQueue.main.asyncAfter(deadline: .now() + seconds) {
                if NSPasteboard.general.changeCount == expectedChangeCount {
                    NSPasteboard.general.clearContents()
                }
            }
        }
    }

    // MARK: - Private Helpers

    private static func waitForPhysicalModifiersRelease(maxWait: TimeInterval) {
        let interferingFlags: CGEventFlags = [.maskControl, .maskShift, .maskAlternate]
        let deadline = Date().addingTimeInterval(maxWait)
        while Date() < deadline {
            let current = CGEventSource.flagsState(.combinedSessionState)
            if current.intersection(interferingFlags).isEmpty {
                break
            }
            Thread.sleep(forTimeInterval: 0.012)
        }
        Thread.sleep(forTimeInterval: 0.015)
    }

    private static func snapshotPasteboard() -> PasteboardSnapshot {
        let pb = NSPasteboard.general
        var captured: [[NSPasteboard.PasteboardType: Data]] = []
        if let items = pb.pasteboardItems {
            for item in items {
                var dict: [NSPasteboard.PasteboardType: Data] = [:]
                for type in item.types {
                    if let data = item.data(forType: type) {
                        dict[type] = data
                    }
                }
                if !dict.isEmpty {
                    captured.append(dict)
                }
            }
        }
        return PasteboardSnapshot(items: captured)
    }

    private static func postCommandKey(keyCode: CGKeyCode) {
        guard let source = CGEventSource(stateID: .privateState),
              let keyDown = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: true),
              let keyUp = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: false) else {
            return
        }
        keyDown.flags = .maskCommand
        keyUp.flags = .maskCommand
        keyDown.post(tap: .cgSessionEventTap)
        usleep(14_000)
        keyUp.post(tap: .cgSessionEventTap)
    }

    /// Fallback rect around the mouse cursor with generous upward clearance so the popover sits cleanly above the text line.
    private static func mouseAnchorRect() -> NSRect {
        let pt = NSEvent.mouseLocation
        return NSRect(x: pt.x - 16, y: pt.y - 14, width: 32, height: 40)
    }

    private static func readAXSelectionAndBounds() -> (String?, NSRect?) {
        let systemWide = AXUIElementCreateSystemWide()
        var focusedObj: CFTypeRef?
        let focusErr = AXUIElementCopyAttributeValue(
            systemWide,
            kAXFocusedUIElementAttribute as CFString,
            &focusedObj
        )
        guard focusErr == .success, let focusedElement = focusedObj else {
            return (nil, nil)
        }
        let element = focusedElement as! AXUIElement

        var selectedText: String?
        var textObj: CFTypeRef?
        if AXUIElementCopyAttributeValue(element, kAXSelectedTextAttribute as CFString, &textObj) == .success,
           let str = textObj as? String, !str.isEmpty {
            selectedText = str
        }

        var cocoaRect: NSRect?
        var rangeObj: CFTypeRef?
        if AXUIElementCopyAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, &rangeObj) == .success,
           let rangeVal = rangeObj {
            var boundsObj: CFTypeRef?
            if AXUIElementCopyParameterizedAttributeValue(
                element,
                kAXBoundsForRangeParameterizedAttribute as CFString,
                rangeVal,
                &boundsObj
            ) == .success,
               let boundsVal = boundsObj,
               CFGetTypeID(boundsVal) == AXValueGetTypeID() {
                var axRect = CGRect.zero
                if AXValueGetValue(boundsVal as! AXValue, .cgRect, &axRect),
                   axRect.width > 0,
                   axRect.height > 0,
                   axRect.height <= 240 {
                    cocoaRect = convertAXRectToCocoa(axRect)
                }
            }
        }

        return (selectedText, cocoaRect)
    }

    /// Queries the UI element directly under the mouse cursor (e.g. a WeChat message bubble)
    /// so we can anchor the floating popover cleanly right above the bubble's top edge instead of covering it.
    private static func readAXElementBoundsUnderMouse() -> NSRect? {
        guard let primaryScreen = NSScreen.screens.first else { return nil }
        let mouse = NSEvent.mouseLocation
        let axMouseX = Float(mouse.x)
        let axMouseY = Float(primaryScreen.frame.height - mouse.y)

        let systemWide = AXUIElementCreateSystemWide()
        var hitObj: AXUIElement?
        guard AXUIElementCopyElementAtPosition(systemWide, axMouseX, axMouseY, &hitObj) == .success,
              var current = hitObj else {
            return nil
        }

        // Inspect `current` and up to 2 parent nodes to find a bubble-sized element (not the entire chat scroll pane)
        for _ in 0..<3 {
            if let axRect = readElementAXFrame(current),
               axRect.width >= 18, axRect.width <= 560,
               axRect.height >= 14, axRect.height <= 300,
               let cocoa = convertAXRectToCocoa(axRect) {
                return cocoa
            }
            var parentObj: CFTypeRef?
            if AXUIElementCopyAttributeValue(current, kAXParentAttribute as CFString, &parentObj) == .success,
               let parent = parentObj {
                current = (parent as! AXUIElement)
            } else {
                break
            }
        }
        return nil
    }

    private static func readElementAXFrame(_ element: AXUIElement) -> CGRect? {
        var posObj: CFTypeRef?
        var sizeObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXPositionAttribute as CFString, &posObj) == .success,
              AXUIElementCopyAttributeValue(element, kAXSizeAttribute as CFString, &sizeObj) == .success,
              let posVal = posObj, let sizeVal = sizeObj,
              CFGetTypeID(posVal) == AXValueGetTypeID(),
              CFGetTypeID(sizeVal) == AXValueGetTypeID() else {
            return nil
        }
        var pt = CGPoint.zero
        var sz = CGSize.zero
        guard AXValueGetValue(posVal as! AXValue, .cgPoint, &pt),
              AXValueGetValue(sizeVal as! AXValue, .cgSize, &sz) else {
            return nil
        }
        return CGRect(origin: pt, size: sz)
    }

    private static func convertAXRectToCocoa(_ axRect: CGRect) -> NSRect? {
        guard let primaryScreen = NSScreen.screens.first else { return nil }
        let primaryHeight = primaryScreen.frame.height
        let cocoaY = primaryHeight - axRect.origin.y - axRect.size.height
        let rect = NSRect(x: axRect.origin.x, y: cocoaY, width: max(axRect.size.width, 8), height: axRect.size.height)

        let visible = NSScreen.screens.contains { $0.frame.intersects(rect.insetBy(dx: -40, dy: -40)) }
        return visible ? rect : nil
    }
}
