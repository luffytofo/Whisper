import Foundation

public enum MessageSegment: Equatable {
    /// A WeChat `@mention` token (including its trailing `\u{2005}` or single space separator, if present).
    case mention(String)
    /// Line break (`\n` or `\r\n` or `\r`).
    case newline(String)
    /// Non-mention content on a single line (plaintext, spaces, or `·` Hanzi ciphertext).
    case text(String)
}

/// Tokenizes WeChat text into `@mention` tokens, line breaks, and regular text segments:
/// - Preserves native WeChat `@Nickname\u{2005}` tokens verbatim (even when the nickname itself contains spaces, emojis, brackets, or `·`).
/// - Supports manually typed `@Nickname ` or `@Nickname` tokens (front, middle, or end).
/// - Distinguishes email addresses (e.g. `name@example.com`) so emails inside messages are encrypted normally rather than leaked as `@mentions`.
public enum MentionSegmenter {
    /// WeChat's official Four-Per-Em Space (`U+2005`) appended after `@Nickname`.
    public static let wechatMentionSpace: Character = "\u{2005}"

    private static let dotPrefixes: Set<Character> = ["·", "・", "•", "∙", "⋅"]
    private static let manualStopPunctuation: Set<Character> = [
        "，", "。", "！", "？", "、", "：", "；", "“", "”", "‘", "’",
        ",", "!", "?", ":", ";", "\"", "'"
    ]

    public static func segment(_ input: String) -> [MessageSegment] {
        guard !input.isEmpty else { return [] }
        let chars = Array(input)
        let n = chars.count
        var result: [MessageSegment] = []
        var textBuffer = ""
        var i = 0

        func flushText() {
            if !textBuffer.isEmpty {
                result.append(.text(textBuffer))
                textBuffer = ""
            }
        }

        while i < n {
            let ch = chars[i]

            // Handle line breaks (`\r\n`, `\n`, `\r`) as structural tokens
            if ch == "\r" || ch == "\n" {
                flushText()
                if ch == "\r", i + 1 < n, chars[i + 1] == "\n" {
                    result.append(.newline("\r\n"))
                    i += 2
                } else {
                    result.append(.newline(String(ch)))
                    i += 1
                }
                continue
            }

            if ch == "@" {
                // Tier 1: Native WeChat mention terminated by `\u{2005}` on the same line before any next `@`
                if let wechatEnd = matchWeChatNativeMention(chars: chars, from: i) {
                    if !isLikelyEmailAt(chars: chars, atIndex: i, mentionEndExclusive: wechatEnd - 1) {
                        flushText()
                        result.append(.mention(String(chars[i..<wechatEnd])))
                        i = wechatEnd
                        continue
                    }
                }

                // Tier 2: Manually typed `@Nickname` (not preceded by ASCII email local-part)
                if let manualEnd = matchManualMention(chars: chars, from: i) {
                    flushText()
                    result.append(.mention(String(chars[i..<manualEnd])))
                    i = manualEnd
                    continue
                }
            }

            textBuffer.append(ch)
            i += 1
        }

        flushText()
        return result
    }

    /// Normalizes a `.mention` token for human-readable decrypted display (replacing `\u{2005}` with a regular space).
    public static func displayString(forMention rawMention: String) -> String {
        rawMention.replacingOccurrences(of: String(wechatMentionSpace), with: " ")
    }

    // MARK: - Private Matchers

    private static func matchWeChatNativeMention(chars: [Character], from atIdx: Int) -> Int? {
        let maxEnd = min(chars.count, atIdx + 66)
        var j = atIdx + 1
        while j < maxEnd {
            let ch = chars[j]
            if ch == wechatMentionSpace {
                return (j > atIdx + 1) ? (j + 1) : nil
            }
            if ch == "@" || ch == "\n" || ch == "\r" {
                return nil
            }
            j += 1
        }
        return nil
    }

    private static func matchManualMention(chars: [Character], from atIdx: Int) -> Int? {
        if atIdx > 0 && isASCIIEmailLocalChar(chars[atIdx - 1]) {
            return nil
        }
        guard atIdx + 1 < chars.count, isValidManualNicknameStart(chars[atIdx + 1]) else {
            return nil
        }

        let maxEnd = min(chars.count, atIdx + 34)
        var j = atIdx + 1
        while j < maxEnd {
            let ch = chars[j]
            if ch.isWhitespace || ch.isNewline || ch == "@" || manualStopPunctuation.contains(ch) {
                break
            }
            if dotPrefixes.contains(ch) && hasAtLeastFiveCipherHanzi(chars: chars, afterDotAt: j) {
                break
            }
            if ch == "锘" && j + 1 < chars.count && chars[j + 1] == "\u{FFFD}" {
                break
            }
            if DisguiseCodec.isEmojiTableCharacter(ch) && hasAtLeastThirtySixCipherEmojis(chars: chars, startingAt: j) {
                break
            }
            j += 1
        }

        guard j > atIdx + 1 else { return nil }

        if j < chars.count {
            let next = chars[j]
            if next == " " || next == "\u{00A0}" || next == wechatMentionSpace {
                j += 1
            }
        }
        return j
    }

    private static func isValidManualNicknameStart(_ ch: Character) -> Bool {
        if ch.isLetter || ch.isNumber || ch == "_" {
            return true
        }
        if let scalar = ch.unicodeScalars.first, scalar.properties.isEmojiPresentation {
            return true
        }
        return false
    }

    private static func hasAtLeastFiveCipherHanzi(chars: [Character], afterDotAt dotIdx: Int) -> Bool {
        let needed = HanziCodec.minimumHanziCount
        guard dotIdx + needed < chars.count else { return false }
        for k in 1...needed {
            let c = chars[dotIdx + k]
            guard c.unicodeScalars.count == 1,
                  let v = c.unicodeScalars.first?.value,
                  (0x4E00...0x9FA5).contains(v) else {
                return false
            }
        }
        return true
    }

    private static func hasAtLeastThirtySixCipherEmojis(chars: [Character], startingAt idx: Int) -> Bool {
        let needed = 36
        guard idx + needed <= chars.count else { return false }
        for k in 0..<needed {
            if !DisguiseCodec.isEmojiTableCharacter(chars[idx + k]) {
                return false
            }
        }
        return true
    }

    private static func isASCIIEmailLocalChar(_ ch: Character) -> Bool {
        guard ch.unicodeScalars.count == 1, let v = ch.unicodeScalars.first?.value else { return false }
        return (v >= 0x30 && v <= 0x39)
            || (v >= 0x41 && v <= 0x5A)
            || (v >= 0x61 && v <= 0x7A)
            || ch == "." || ch == "_" || ch == "%" || ch == "+" || ch == "-"
    }

    private static func isLikelyEmailAt(chars: [Character], atIndex: Int, mentionEndExclusive: Int) -> Bool {
        guard atIndex > 0, isASCIIEmailLocalChar(chars[atIndex - 1]) else { return false }
        let domainSlice = chars[(atIndex + 1)..<mentionEndExclusive]
        guard domainSlice.contains(".") else { return false }
        return domainSlice.allSatisfy { isASCIIEmailLocalChar($0) }
    }
}
