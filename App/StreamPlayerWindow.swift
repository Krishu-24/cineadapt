import AppKit
import Carbon.HIToolbox

@MainActor final class StreamPlayerWindow: NSWindow {
    weak var playback: StreamPlayback?
    weak var presentation: StreamPresentation?

    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, isKeyWindow, attachedSheet == nil,
           presentation?.showsAdvanced != true, (firstResponder as? NSTextView)?.isEditable != true,
           let playback, let shortcut = Shortcut(keyCode: Int(event.keyCode), modifiers: event.modifierFlags) {
            switch shortcut {
            case .fullScreen where presentation?.transitioning != true:
                if !event.isARepeat { toggleFullScreen(nil) }
                return
            case .toggle where playback.canControl:
                if !event.isARepeat { playback.toggle() }
                return
            case .seek(let seconds) where playback.canSeek:
                playback.seek(by: seconds)
                return
            default:
                break
            }
        }
        super.sendEvent(event)
    }

    private enum Shortcut: Equatable {
        case toggle
        case fullScreen
        case seek(TimeInterval)

        init?(keyCode: Int, modifiers: NSEvent.ModifierFlags) {
            let commandModifiers = modifiers.intersection([.command, .control, .option, .shift])
            if keyCode == kVK_ANSI_F && commandModifiers == [.control, .command] { self = .fullScreen; return }
            guard commandModifiers.subtracting(.shift).isEmpty else { return nil }
            let backward = modifiers.contains(.shift)
            let seconds: TimeInterval
            switch keyCode {
            case kVK_Space where !backward: self = .toggle; return
            case kVK_LeftArrow where !backward: self = .seek(-10); return
            case kVK_RightArrow where !backward: self = .seek(10); return
            case kVK_ANSI_1, kVK_ANSI_Keypad1: seconds = 3
            case kVK_ANSI_2, kVK_ANSI_Keypad2: seconds = 10
            case kVK_ANSI_3, kVK_ANSI_Keypad3: seconds = 60
            case kVK_ANSI_4, kVK_ANSI_Keypad4: seconds = 300
            default: return nil
            }
            self = .seek(backward ? -seconds : seconds)
        }
    }

    static func checkShortcuts() -> Bool {
        let digits = [(kVK_ANSI_1, kVK_ANSI_Keypad1, 3.0), (kVK_ANSI_2, kVK_ANSI_Keypad2, 10.0),
                      (kVK_ANSI_3, kVK_ANSI_Keypad3, 60.0), (kVK_ANSI_4, kVK_ANSI_Keypad4, 300.0)]
        return Shortcut(keyCode: kVK_Space, modifiers: []) == .toggle
            && Shortcut(keyCode: kVK_ANSI_F, modifiers: [.control, .command]) == .fullScreen
            && Shortcut(keyCode: kVK_LeftArrow, modifiers: [.function, .numericPad]) == .seek(-10)
            && Shortcut(keyCode: kVK_RightArrow, modifiers: [.function, .numericPad]) == .seek(10)
            && Shortcut(keyCode: kVK_ANSI_1, modifiers: [.command]) == nil
            && Shortcut(keyCode: kVK_ANSI_1, modifiers: [.control]) == nil
            && Shortcut(keyCode: kVK_ANSI_1, modifiers: [.option]) == nil
            && digits.allSatisfy { key, keypadKey, seconds in
                Shortcut(keyCode: key, modifiers: []) == .seek(seconds)
                    && Shortcut(keyCode: key, modifiers: [.shift]) == .seek(-seconds)
                    && Shortcut(keyCode: keypadKey, modifiers: [.numericPad]) == .seek(seconds)
            }
    }
}
