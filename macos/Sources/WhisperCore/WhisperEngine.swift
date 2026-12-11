import Foundation

public enum SmartTransformResult: Equatable {
    case encrypted(String)
    case decrypted(String)
    case error(String)
}

public struct MatchedDecryption: Equatable {
    public let plaintext: String
    public let profile: PassphraseProfile

    public init(plaintext: String, profile: PassphraseProfile) {
        self.plaintext = plaintext
        self.profile = profile
    }
}

public enum MultiProfileAnalysis: Equatable {
    case decrypted(MatchedDecryption)
    case needsEncryption(String)
    case error(String)
}

/// High-level facade coordinating Whisper Protocol v1 (`ChaCha20-Poly1305` + `Argon2id` + `HKDF-SHA256`),
/// `·`/stealth 4096-Hanzi obfuscation, and WeChat `@mention` preservation on both send and receive.
public final class WhisperEngine: @unchecked Sendable {
    private let crypto = SaltedCrypto()

    public init() {}

    public func prewarm(profiles: [PassphraseProfile]) {
        SpokenStegoCodec.prewarm()
        let passes = Array(Set(profiles.map { $0.passphrase.isEmpty ? SaltedCrypto.defaultPassphrase : $0.passphrase }))
        crypto.prewarmPassphrases(passes)
    }

    public func encrypt(
        _ plaintext: String,
        using profile: PassphraseProfile,
        onStreamDelta: ((String) -> Void)? = nil
    ) throws -> String {
        try encrypt(
            plaintext,
            passphrase: profile.passphrase,
            style: profile.encodingStyle,
            onStreamDelta: onStreamDelta
        )
    }

    /// Encrypts `plaintext` while keeping any WeChat `@Nickname` mentions untouched in place.
    public func encrypt(
        _ plaintext: String,
        passphrase: String = SaltedCrypto.defaultPassphrase,
        hideDotPrefix: Bool = false
    ) throws -> String {
        try encrypt(
            plaintext,
            passphrase: passphrase,
            style: hideDotPrefix ? .hanziStealth : .hanziDot,
            onStreamDelta: nil
        )
    }

    public func encrypt(
        _ plaintext: String,
        passphrase: String = SaltedCrypto.defaultPassphrase,
        style: EncodingStyle,
        onStreamDelta: ((String) -> Void)? = nil
    ) throws -> String {
        let trimmed = plaintext.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            throw WhisperCryptoError.emptyInput
        }

        let segments = MentionSegmenter.segment(plaintext)
        var out = ""
        var encryptedChunkCount = 0

        for seg in segments {
            switch seg {
            case .mention(let m):
                out += m
                if !m.isEmpty { onStreamDelta?(m) }
            case .newline(let nl):
                out += nl
                if !nl.isEmpty { onStreamDelta?(nl) }
            case .text(let raw):
                let (leadWS, core, trailWS) = Self.splitOuterWhitespace(raw)
                if core.isEmpty {
                    out += raw
                    if !raw.isEmpty { onStreamDelta?(raw) }
                } else if style.isSpokenStyle {
                    if !leadWS.isEmpty { onStreamDelta?(leadWS) }
                    let spoken = try SpokenStegoCodec.encryptSpoken(
                        plaintext: core,
                        passphrase: passphrase,
                        style: style,
                        crypto: crypto,
                        onDelta: onStreamDelta
                    )
                    if !trailWS.isEmpty { onStreamDelta?(trailWS) }
                    out += leadWS + spoken + trailWS
                    encryptedChunkCount += 1
                } else {
                    let stream = try crypto.encryptToBitStream(plaintext: core, passphrase: passphrase)
                    let encoded = DisguiseCodec.encode(stream: stream, style: style)
                    let piece = leadWS + encoded + trailWS
                    out += piece
                    if !piece.isEmpty { onStreamDelta?(piece) }
                    encryptedChunkCount += 1
                }
            }
        }

        guard encryptedChunkCount > 0 else {
            throw WhisperCryptoError.emptyInput
        }
        return out
    }

    /// Decrypts a disguised message (accepting all 5 `EncodingStyle` formats seamlessly).
    public func decrypt(
        _ disguisedText: String,
        passphrase: String = SaltedCrypto.defaultPassphrase
    ) throws -> String {
        switch smartAnalyzeAndTransform(
            disguisedText,
            passphrase: passphrase,
            style: .hanziDot,
            allowEncryptPlaintext: false
        ) {
        case .decrypted(let plaintext):
            return plaintext
        case .error:
            let segments = MentionSegmenter.segment(disguisedText)
            for seg in segments {
                if case .text(let raw) = seg {
                    let (_, core, _) = Self.splitOuterWhitespace(raw)
                    guard !core.isEmpty else { continue }
                    switch DisguiseCodec.analyze(core) {
                    case .explicitCiphertext(let stream), .implicitCandidate(let stream):
                        _ = try crypto.decryptFromBitStream(stream, passphrase: passphrase)
                    case .explicitInvalid:
                        throw WhisperCryptoError.truncatedData
                    case .notCiphertext:
                        let singleProfile = PassphraseProfile(name: "Decrypt", passphrase: passphrase, encodingStyle: .spokenLife)
                        if SpokenStegoCodec.tryDecryptSpokenMultiCore(core, orderedProfiles: [singleProfile], crypto: crypto) != nil {
                            break
                        }
                        throw WhisperCryptoError.authenticationFailed
                    }
                }
            }
            throw WhisperCryptoError.invalidHeader
        case .encrypted:
            throw WhisperCryptoError.invalidHeader
        }
    }

    public func smartTransform(
        _ selectedText: String,
        passphrase: String = SaltedCrypto.defaultPassphrase,
        hideDotPrefix: Bool = false
    ) -> SmartTransformResult {
        smartAnalyzeAndTransform(
            selectedText,
            passphrase: passphrase,
            style: hideDotPrefix ? .hanziStealth : .hanziDot,
            allowEncryptPlaintext: true
        )
    }

    public func smartTransform(
        _ selectedText: String,
        passphrase: String = SaltedCrypto.defaultPassphrase,
        style: EncodingStyle,
        onStreamText: ((String) -> Void)? = nil
    ) -> SmartTransformResult {
        smartAnalyzeAndTransform(
            selectedText,
            passphrase: passphrase,
            style: style,
            allowEncryptPlaintext: true,
            onStreamText: onStreamText
        )
    }

    /// Multi-profile smart analyzer with optional progressive streaming callback `onPartialDecrypted`:
    /// - Automatically attempts decryption across all `profiles` (starting with `preferredProfileID` if provided).
    /// - Uses Single-Persona Early-Stop & Multi-Core Parallel chunk decoding on spoken messages.
    /// - Invokes `onPartialDecrypted(partialPlaintextSoFar, matchedProfile)` incrementally as chunks/tokens decode.
    public func analyzeForMultiProfile(
        _ selectedText: String,
        profiles: [PassphraseProfile],
        preferredProfileID: UUID? = nil,
        onPartialDecrypted: ((String, PassphraseProfile) -> Void)? = nil
    ) -> MultiProfileAnalysis {
        let trimmed = selectedText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            return .error("请先选中一段文字，再按快捷键")
        }

        let activeProfiles = profiles.isEmpty ? [PassphraseProfile.makeDefault()] : profiles
        let orderedProfiles: [PassphraseProfile]
        if let prefID = preferredProfileID,
           let prefIdx = activeProfiles.firstIndex(where: { $0.id == prefID }) {
            var list = [activeProfiles[prefIdx]]
            for (idx, p) in activeProfiles.enumerated() where idx != prefIdx {
                list.append(p)
            }
            orderedProfiles = list
        } else {
            orderedProfiles = activeProfiles
        }

        let segments = MentionSegmenter.segment(selectedText)
        var evaluated: [EvaluatedToken] = []
        evaluated.reserveCapacity(segments.count)

        var decryptedCount = 0
        var plaintextCount = 0
        var mentionCount = 0
        var firstMatchedProfile: PassphraseProfile?

        for seg in segments {
            switch seg {
            case .mention(let m):
                mentionCount += 1
                evaluated.append(.mention(m))
            case .newline(let nl):
                evaluated.append(.newline(nl))
            case .text(let raw):
                let (leadWS, core, trailWS) = Self.splitOuterWhitespace(raw)
                if core.isEmpty {
                    evaluated.append(.whitespace(raw))
                    continue
                }

                switch DisguiseCodec.analyze(core) {
                case .explicitCiphertext(let stream):
                    var matchedPlain: String?
                    var matchedProfile: PassphraseProfile?
                    for profile in orderedProfiles {
                        if let plain = try? crypto.decryptFromBitStream(stream, passphrase: profile.passphrase) {
                            matchedPlain = plain
                            matchedProfile = profile
                            break
                        }
                    }

                    if let plain = matchedPlain, let profile = matchedProfile {
                        firstMatchedProfile = firstMatchedProfile ?? profile
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: plain, trailWS: trailWS))
                        if let cb = onPartialDecrypted {
                            cb(Self.assembleDecryptedDisplay(tokens: evaluated), firstMatchedProfile ?? profile)
                        }
                    } else {
                        return .error("所有已保存的口令均不匹配，或末尾有漏选字")
                    }

                case .explicitInvalid(let reason):
                    return .error(reason)

                case .implicitCandidate(let stream):
                    var matchedPlain: String?
                    var matchedProfile: PassphraseProfile?
                    for profile in orderedProfiles {
                        if let plain = try? crypto.decryptFromBitStream(stream, passphrase: profile.passphrase) {
                            matchedPlain = plain
                            matchedProfile = profile
                            break
                        }
                    }
                    if let plain = matchedPlain, let profile = matchedProfile {
                        firstMatchedProfile = firstMatchedProfile ?? profile
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: plain, trailWS: trailWS))
                        if let cb = onPartialDecrypted {
                            cb(Self.assembleDecryptedDisplay(tokens: evaluated), firstMatchedProfile ?? profile)
                        }
                    } else if let spokenHit = tryDecryptSpokenMulti(
                        core,
                        orderedProfiles: orderedProfiles,
                        priorTokens: evaluated,
                        leadWS: leadWS,
                        onPartialDecrypted: onPartialDecrypted
                    ) {
                        firstMatchedProfile = firstMatchedProfile ?? spokenHit.profile
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: spokenHit.plaintext, trailWS: trailWS))
                    } else {
                        plaintextCount += 1
                        evaluated.append(.plaintext(leadWS: leadWS, core: core, trailWS: trailWS))
                    }

                case .notCiphertext:
                    if let spokenHit = tryDecryptSpokenMulti(
                        core,
                        orderedProfiles: orderedProfiles,
                        priorTokens: evaluated,
                        leadWS: leadWS,
                        onPartialDecrypted: onPartialDecrypted
                    ) {
                        firstMatchedProfile = firstMatchedProfile ?? spokenHit.profile
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: spokenHit.plaintext, trailWS: trailWS))
                    } else {
                        plaintextCount += 1
                        evaluated.append(.plaintext(leadWS: leadWS, core: core, trailWS: trailWS))
                    }
                }
            }
        }

        if decryptedCount == 0 && plaintextCount == 0 {
            if mentionCount > 0 {
                return .error("仅选中了 @提及对象，请同时选中需要加解密的文字")
            }
            return .error("请先选中一段文字，再按快捷键")
        }

        if decryptedCount > 0 {
            let formatted = Self.assembleDecryptedDisplay(tokens: evaluated)
            return .decrypted(MatchedDecryption(
                plaintext: formatted,
                profile: firstMatchedProfile ?? orderedProfiles[0]
            ))
        }

        return .needsEncryption(selectedText)
    }

    // MARK: - Internal Segment Analyzer

    private enum EvaluatedToken {
        case mention(String)
        case newline(String)
        case whitespace(String)
        case decrypted(leadWS: String, plaintext: String, trailWS: String)
        case plaintext(leadWS: String, core: String, trailWS: String)
    }

    private func smartAnalyzeAndTransform(
        _ selectedText: String,
        passphrase: String,
        style: EncodingStyle,
        allowEncryptPlaintext: Bool,
        onStreamText: ((String) -> Void)? = nil
    ) -> SmartTransformResult {
        let trimmed = selectedText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            return .error("请先选中一段文字，再按快捷键")
        }

        let segments = MentionSegmenter.segment(selectedText)
        var evaluated: [EvaluatedToken] = []
        evaluated.reserveCapacity(segments.count)

        var decryptedCount = 0
        var plaintextCount = 0
        var mentionCount = 0

        for seg in segments {
            switch seg {
            case .mention(let m):
                mentionCount += 1
                evaluated.append(.mention(m))
            case .newline(let nl):
                evaluated.append(.newline(nl))
            case .text(let raw):
                let (leadWS, core, trailWS) = Self.splitOuterWhitespace(raw)
                if core.isEmpty {
                    evaluated.append(.whitespace(raw))
                    continue
                }

                switch DisguiseCodec.analyze(core) {
                case .explicitCiphertext(let stream):
                    do {
                        let plain = try crypto.decryptFromBitStream(stream, passphrase: passphrase)
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: plain, trailWS: trailWS))
                    } catch let err as WhisperCryptoError {
                        return .error(err.localizedDescription)
                    } catch {
                        return .error("解密失败：\(error.localizedDescription)")
                    }

                case .explicitInvalid(let reason):
                    return .error(reason)

                case .implicitCandidate(let stream):
                    if let plain = try? crypto.decryptFromBitStream(stream, passphrase: passphrase) {
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: plain, trailWS: trailWS))
                        if let cb = onStreamText {
                            cb(Self.assembleDecryptedDisplay(tokens: evaluated))
                        }
                    } else if let plain = tryDecryptSpokenSingle(
                        core,
                        passphrase: passphrase,
                        preferredStyle: style,
                        priorTokens: evaluated,
                        leadWS: leadWS,
                        onStreamText: onStreamText
                    ) {
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: plain, trailWS: trailWS))
                    } else {
                        plaintextCount += 1
                        evaluated.append(.plaintext(leadWS: leadWS, core: core, trailWS: trailWS))
                    }

                case .notCiphertext:
                    if let plain = tryDecryptSpokenSingle(
                        core,
                        passphrase: passphrase,
                        preferredStyle: style,
                        priorTokens: evaluated,
                        leadWS: leadWS,
                        onStreamText: onStreamText
                    ) {
                        decryptedCount += 1
                        evaluated.append(.decrypted(leadWS: leadWS, plaintext: plain, trailWS: trailWS))
                    } else {
                        plaintextCount += 1
                        evaluated.append(.plaintext(leadWS: leadWS, core: core, trailWS: trailWS))
                    }
                }
            }
        }

        if decryptedCount == 0 && plaintextCount == 0 {
            if mentionCount > 0 {
                return .error("仅选中了 @提及对象，请同时选中需要加解密的文字")
            }
            return .error("请先选中一段文字，再按快捷键")
        }

        if decryptedCount > 0 {
            let formatted = Self.assembleDecryptedDisplay(tokens: evaluated)
            return .decrypted(formatted)
        }

        guard allowEncryptPlaintext else {
            return .error(WhisperCryptoError.invalidHeader.localizedDescription)
        }

        do {
            var out = ""
            for tok in evaluated {
                switch tok {
                case .mention(let m):
                    out += m
                    if let cb = onStreamText { cb(out) }
                case .newline(let nl):
                    out += nl
                    if let cb = onStreamText { cb(out) }
                case .whitespace(let ws):
                    out += ws
                    if let cb = onStreamText { cb(out) }
                case .plaintext(let leadWS, let core, let trailWS):
                    if style.isSpokenStyle {
                        out += leadWS
                        if !leadWS.isEmpty, let cb = onStreamText { cb(out) }
                        var runningBase = out
                        let spoken = try SpokenStegoCodec.encryptSpoken(
                            plaintext: core,
                            passphrase: passphrase,
                            style: style,
                            crypto: crypto,
                            onDelta: onStreamText != nil ? { delta in
                                runningBase += delta
                                onStreamText?(runningBase)
                            } : nil
                        )
                        out += spoken + trailWS
                        if !trailWS.isEmpty, let cb = onStreamText { cb(out) }
                    } else {
                        let stream = try crypto.encryptToBitStream(plaintext: core, passphrase: passphrase)
                        out += leadWS + DisguiseCodec.encode(stream: stream, style: style) + trailWS
                        if let cb = onStreamText { cb(out) }
                    }
                case .decrypted:
                    break
                }
            }
            return .encrypted(out)
        } catch let err as WhisperCryptoError {
            return .error(err.localizedDescription)
        } catch {
            return .error("加密失败：\(error.localizedDescription)")
        }
    }

    private static func assembleDecryptedDisplay(tokens: [EvaluatedToken]) -> String {
        func isContentToken(_ tok: EvaluatedToken) -> Bool {
            switch tok {
            case .decrypted, .plaintext: return true
            case .mention, .newline, .whitespace: return false
            }
        }

        guard let firstIdx = tokens.firstIndex(where: isContentToken),
              let lastIdx = tokens.lastIndex(where: isContentToken) else {
            return ""
        }

        var result = ""
        for idx in firstIdx...lastIdx {
            let isFirst = (idx == firstIdx)
            let isLast = (idx == lastIdx)

            switch tokens[idx] {
            case .mention(let m):
                result += MentionSegmenter.displayString(forMention: m)
            case .newline(let nl):
                result += nl
            case .whitespace(let ws):
                result += ws
            case .decrypted(let leadWS, let plain, let trailWS):
                if !isFirst { result += leadWS }
                result += plain
                if !isLast { result += trailWS }
            case .plaintext(let leadWS, let core, let trailWS):
                if !isFirst { result += leadWS }
                result += core
                if !isLast { result += trailWS }
            }
        }
        return result
    }

    private func tryDecryptSpokenMulti(
        _ core: String,
        orderedProfiles: [PassphraseProfile],
        priorTokens: [EvaluatedToken],
        leadWS: String,
        onPartialDecrypted: ((String, PassphraseProfile) -> Void)?
    ) -> MatchedDecryption? {
        var accumSeg = ""
        let streamCb: ((String, PassphraseProfile) -> Void)? = onPartialDecrypted.map { cb in
            { delta, prof in
                accumSeg += delta
                var tempTokens = priorTokens
                tempTokens.append(.decrypted(leadWS: leadWS, plaintext: accumSeg, trailWS: ""))
                cb(Self.assembleDecryptedDisplay(tokens: tempTokens), prof)
            }
        }
        guard let hit = SpokenStegoCodec.tryDecryptSpokenMultiCore(
            core,
            orderedProfiles: orderedProfiles,
            crypto: crypto,
            onDelta: streamCb
        ) else {
            return nil
        }
        return MatchedDecryption(plaintext: hit.plaintext, profile: hit.profile)
    }

    private func tryDecryptSpokenSingle(
        _ core: String,
        passphrase: String,
        preferredStyle: EncodingStyle,
        priorTokens: [EvaluatedToken],
        leadWS: String,
        onStreamText: ((String) -> Void)?
    ) -> String? {
        let tempProfile = PassphraseProfile(name: "Single", passphrase: passphrase, encodingStyle: preferredStyle)
        var accumSeg = ""
        let streamCb: ((String, PassphraseProfile) -> Void)? = onStreamText.map { cb in
            { delta, _ in
                accumSeg += delta
                var tempTokens = priorTokens
                tempTokens.append(.decrypted(leadWS: leadWS, plaintext: accumSeg, trailWS: ""))
                cb(Self.assembleDecryptedDisplay(tokens: tempTokens))
            }
        }
        return SpokenStegoCodec.tryDecryptSpokenMultiCore(
            core,
            orderedProfiles: [tempProfile],
            crypto: crypto,
            onDelta: streamCb
        )?.plaintext
    }

    private static func splitOuterWhitespace(_ s: String) -> (lead: String, core: String, trail: String) {
        let chars = Array(s)
        var start = 0
        while start < chars.count && (chars[start].isWhitespace || chars[start].isNewline) {
            start += 1
        }
        if start == chars.count {
            return (s, "", "")
        }
        var end = chars.count - 1
        while end >= start && (chars[end].isWhitespace || chars[end].isNewline) {
            end -= 1
        }
        let lead = String(chars[0..<start])
        let core = String(chars[start...end])
        let trail = String(chars[(end + 1)..<chars.count])
        return (lead, core, trail)
    }
}
