import Foundation
import Carbon

/// Registers a system-wide global hotkey via Carbon `RegisterEventHotKey`.
/// This works globally across all apps (including WeChat) without requiring Input Monitoring permission.
public final class HotKeyManager {
    private var hotKeyRef: EventHotKeyRef?
    private var eventHandlerRef: EventHandlerRef?
    private let hotKeyID = EventHotKeyID(signature: OSType(0x57485350), id: 1) // 'WHSP'
    private var onTrigger: (() -> Void)?

    public init() {}

    deinit {
        unregister()
        if let handler = eventHandlerRef {
            RemoveEventHandler(handler)
        }
    }

    @discardableResult
    public func register(keyCode: UInt32, modifiers: UInt32, handler: @escaping () -> Void) -> Bool {
        unregister()
        self.onTrigger = handler

        if eventHandlerRef == nil {
            var eventSpec = EventTypeSpec(
                eventClass: OSType(kEventClassKeyboard),
                eventKind: UInt32(kEventHotKeyPressed)
            )
            let userData = Unmanaged.passUnretained(self).toOpaque()
            let installStatus = InstallEventHandler(
                GetApplicationEventTarget(),
                { _, eventRef, userData in
                    guard let userData = userData, let eventRef = eventRef else {
                        return OSStatus(eventNotHandledErr)
                    }
                    var hkID = EventHotKeyID()
                    let err = GetEventParameter(
                        eventRef,
                        EventParamName(kEventParamDirectObject),
                        EventParamType(typeEventHotKeyID),
                        nil,
                        MemoryLayout<EventHotKeyID>.size,
                        nil,
                        &hkID
                    )
                    guard err == noErr else { return err }
                    let manager = Unmanaged<HotKeyManager>.fromOpaque(userData).takeUnretainedValue()
                    if hkID.signature == manager.hotKeyID.signature && hkID.id == manager.hotKeyID.id {
                        DispatchQueue.main.async {
                            manager.onTrigger?()
                        }
                        return noErr
                    }
                    return OSStatus(eventNotHandledErr)
                },
                1,
                &eventSpec,
                userData,
                &eventHandlerRef
            )
            if installStatus != noErr {
                return false
            }
        }

        let regStatus = RegisterEventHotKey(
            keyCode,
            modifiers,
            hotKeyID,
            GetApplicationEventTarget(),
            0,
            &hotKeyRef
        )
        return regStatus == noErr
    }

    public func unregister() {
        if let ref = hotKeyRef {
            UnregisterEventHotKey(ref)
            hotKeyRef = nil
        }
    }
}
