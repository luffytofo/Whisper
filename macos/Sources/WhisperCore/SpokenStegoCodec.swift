import Foundation
import CryptoKit
import CTinyLM

/// Whisper v2 Symmetric Neural Compression + Misuse-Resistant `ChaCha20-SIV` + Multi-Core Parallel Spoken Steganography:
/// 1. Long plaintexts (`> 84` UTF-8 bytes) are deterministically partitioned on clean UTF-8 / punctuation boundaries
///    into ~66-byte clauses, processed in parallel across CPU cores, and joined by `'。'` (`U+3002`, reserved exclusively
///    as the inter-chunk delimiter with no trailing `'。'`). Short/medium messages remain a single `'。'`-free spoken block.
/// 2. Forward pass of frozen `Int8` `TinyChatLM` (`<BOS>, <COMPRESS>`) compresses each UTF-8 slice near ~2-3 bits/char.
/// 3. `ChaCha20-SIV` (`16-bit salt` + `48-bit HMAC-SHA256 SIV Tag/Synthetic Nonce` + `256-bit ChaCha20`) seals each slice
///    with full `64 MiB Argon2id` master-key security and 9–10 bytes total framing.
/// 4. Reverse settled-bit range steganography (`<BOS>, <P_PERSONA>`) maps the uniform encrypted packet onto natural
///    WeChat spoken Chinese sentences while streaming incremental deltas in strict order.
public enum SpokenStegoCodec {
    public static let sivTagLength = 6 // 48-bit SIV MAC/Nonce (1 in 281 trillion forgery resistance)
    public static let minHeaderLength = 3 // salt16 (2B BE) + varint maskedPayloadLen (1B for <=127, 2B for 128..4096)

    // Deterministic multi-core UTF-8 chunking constants (identical in C# SpokenStegoCodec.cs)
    public static let singleChunkMaxUTF8Bytes = 84
    public static let targetChunkUTF8Bytes = 66
    public static let minTailUTF8Bytes = 21

    private static let sivMacSalt = Data("Whisper.v2.SpokenSIV.Salt".utf8)
    private static let sivMacInfo = Data("Whisper.v2.SpokenSIV.MacKey".utf8)
    private static let sivEncInfo = Data("Whisper.v2.SpokenSIV.EncKeyNonce".utf8)

    private static let modelLock = NSLock()
    private nonisolated(unsafe) static var cachedModel: OpaquePointer?
    private nonisolated(unsafe) static var loadAttempted = false

    private static let allPersonas: [Int32] = [
        WHISPER_TLM_TOK_P_LIFE,
        WHISPER_TLM_TOK_P_TECH,
        WHISPER_TLM_TOK_P_BRO
    ]

    public static func prewarm() {
        _ = sharedModel()
    }

    public static var isModelAvailable: Bool {
        sharedModel() != nil
    }

    private static func sharedModel() -> OpaquePointer? {
        modelLock.lock()
        defer { modelLock.unlock() }
        if loadAttempted {
            return cachedModel
        }
        loadAttempted = true
        for candidate in candidateModelPaths() {
            if FileManager.default.fileExists(atPath: candidate),
               let ptr = whisper_tinylm_load_file(candidate) {
                cachedModel = ptr
                return ptr
            }
        }
        return nil
    }

    /// Reloads model from an explicit path (useful for tests).
    public static func reloadModel(fromPath path: String) -> Bool {
        modelLock.lock()
        defer { modelLock.unlock() }
        if let old = cachedModel {
            whisper_tinylm_free(old)
            cachedModel = nil
        }
        loadAttempted = true
        if let ptr = whisper_tinylm_load_file(path) {
            cachedModel = ptr
            return true
        }
        return false
    }

    private static func candidateModelPaths() -> [String] {
        var paths: [String] = []
        if let envPath = ProcessInfo.processInfo.environment["WHISPER_TALK_MODEL_PATH"], !envPath.isEmpty {
            paths.append(envPath)
        }
        if let bundled = Bundle.main.path(forResource: "whisper_talk_v1", ofType: "bin") {
            paths.append(bundled)
        }
        let execDir = URL(fileURLWithPath: CommandLine.arguments.first ?? ".").deletingLastPathComponent()
        paths.append(execDir.appendingPathComponent("../Resources/whisper_talk_v1.bin").standardized.path)
        paths.append(execDir.appendingPathComponent("whisper_talk_v1.bin").standardized.path)

        let cwd = URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
        paths.append(cwd.appendingPathComponent("spec/whisper_talk_v1.bin").standardized.path)
        paths.append(cwd.appendingPathComponent("../spec/whisper_talk_v1.bin").standardized.path)

        let srcRoot = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        paths.append(srcRoot.appendingPathComponent("spec/whisper_talk_v1.bin").standardized.path)
        return paths
    }

    // MARK: - Deterministic Cross-Platform UTF-8 Chunker & Per-Chunk Seed Derivation

    public static func splitPlaintextUTF8Chunks(_ utf8: [UInt8]) -> [[UInt8]] {
        let n = utf8.count
        if n <= singleChunkMaxUTF8Bytes {
            return [utf8]
        }

        var chunks: [[UInt8]] = []
        var offset = 0
        while n - offset > singleChunkMaxUTF8Bytes {
            var cut = offset + targetChunkUTF8Bytes
            while cut > offset && (utf8[cut] & 0xC0) == 0x80 {
                cut -= 1
            }

            let minScan = offset + 42
            var bestCut = -1
            var p = cut
            while p >= minScan {
                let b1 = utf8[p - 1]
                if b1 == 0x20 || b1 == 0x0A || b1 == 0x2C || b1 == 0x2E || b1 == 0x3B {
                    bestCut = p
                    break
                }
                if p - 3 >= offset {
                    let c0 = utf8[p - 3]
                    let c1 = utf8[p - 2]
                    let c2 = utf8[p - 1]
                    let isCjkBreak =
                        (c0 == 0xEF && c1 == 0xBC && (c2 == 0x8C || c2 == 0x81 || c2 == 0x9F || c2 == 0x9B)) ||
                        (c0 == 0xE3 && c1 == 0x80 && (c2 == 0x82 || c2 == 0x81))
                    if isCjkBreak {
                        bestCut = p
                        break
                    }
                }
                p -= 1
                while p > minScan && (utf8[p] & 0xC0) == 0x80 {
                    p -= 1
                }
            }

            if bestCut > offset {
                cut = bestCut
            }

            if n - cut < minTailUTF8Bytes {
                chunks.append(Array(utf8[offset..<n]))
                offset = n
                break
            }
            chunks.append(Array(utf8[offset..<cut]))
            offset = cut
        }

        if offset < n {
            chunks.append(Array(utf8[offset..<n]))
        }
        return chunks
    }

    private static func deriveChunkSaltAndSeed(
        baseSalt16: UInt16,
        baseTailSeed16: Data,
        chunkIndex: Int
    ) -> (salt16: UInt16, tailSeed16: Data) {
        if chunkIndex == 0 {
            return (baseSalt16, baseTailSeed16)
        }
        var buf = Data(capacity: 22)
        buf.append(UInt8((baseSalt16 >> 8) & 0xFF))
        buf.append(UInt8(baseSalt16 & 0xFF))
        buf.append(baseTailSeed16)
        let idx = UInt32(truncatingIfNeeded: chunkIndex)
        buf.append(UInt8(idx & 0xFF))
        buf.append(UInt8((idx >> 8) & 0xFF))
        buf.append(UInt8((idx >> 16) & 0xFF))
        buf.append(UInt8((idx >> 24) & 0xFF))

        let digest = Array(SHA256.hash(data: buf))
        let derivedSalt = (UInt16(digest[0]) << 8) | UInt16(digest[1])
        let derivedSeed = Data(digest[2..<18])
        return (derivedSalt, derivedSeed)
    }

    // MARK: - C Callback Bridge

    private final class StreamDeltaBox {
        let handler: (String) -> Void
        init(_ handler: @escaping (String) -> Void) {
            self.handler = handler
        }
    }

    private static let cStreamBridge: whisper_tinylm_stream_cb = { ptr, len, userData in
        guard let ptr = ptr, len > 0, let userData = userData else { return }
        let box = Unmanaged<StreamDeltaBox>.fromOpaque(userData).takeUnretainedValue()
        let data = Data(bytes: ptr, count: len)
        if let str = String(data: data, encoding: .utf8), !str.isEmpty {
            box.handler(str)
        }
    }

    // MARK: - Encrypt (Multi-Core Parallel + Live Ordered Streaming)

    public static func encryptSpoken(
        plaintext: String,
        passphrase: String,
        style: EncodingStyle,
        crypto: SaltedCrypto,
        onDelta: ((String) -> Void)? = nil
    ) throws -> String {
        let saltBytes = try SaltedCrypto.randomBytes(count: 2)
        let salt16 = (UInt16(saltBytes[0]) << 8) | UInt16(saltBytes[1])
        let tailSeed16 = try SaltedCrypto.randomBytes(count: 16)
        return try encryptSpokenDeterministic(
            plaintext: plaintext,
            passphrase: passphrase,
            style: style,
            salt16: salt16,
            tailSeed16: tailSeed16,
            crypto: crypto,
            onDelta: onDelta
        )
    }

    public static func encryptSpokenDeterministic(
        plaintext: String,
        passphrase: String,
        style: EncodingStyle,
        salt16: UInt16,
        tailSeed16: Data,
        crypto: SaltedCrypto,
        onDelta: ((String) -> Void)? = nil
    ) throws -> String {
        guard !plaintext.isEmpty else {
            throw WhisperCryptoError.emptyInput
        }
        guard tailSeed16.count == 16 else {
            throw WhisperCryptoError.invalidHeader
        }
        guard let model = sharedModel() else {
            throw WhisperCryptoError.invalidTextEncoding
        }

        let persona = style.personaTokenId > 0 ? style.personaTokenId : WHISPER_TLM_TOK_P_LIFE
        let masterKey = try crypto.derivedMasterKey(for: passphrase)
        let macKey = deriveSivMacKey(masterKey: masterKey)

        let utf8Bytes = Array(plaintext.utf8)
        let chunks = splitPlaintextUTF8Chunks(utf8Bytes)

        if chunks.count == 1 {
            return try encodeSingleChunk(
                model: model,
                chunkUTF8: chunks[0],
                persona: persona,
                masterKey: masterKey,
                macKey: macKey,
                salt16: salt16,
                tailSeed16: tailSeed16,
                onDelta: onDelta
            )
        }

        let count = chunks.count
        let stateLock = NSLock()
        var results = [String?](repeating: nil, count: count)
        var firstError: Error?
        var chunk0StreamFinished = (onDelta == nil)
        var nextToEmit = 1

        DispatchQueue.concurrentPerform(iterations: count) { idx in
            stateLock.lock()
            let failed = (firstError != nil)
            stateLock.unlock()
            if failed { return }

            let (cSalt, cSeed) = deriveChunkSaltAndSeed(
                baseSalt16: salt16,
                baseTailSeed16: tailSeed16,
                chunkIndex: idx
            )

            do {
                let chunkStreamCb: ((String) -> Void)? = (idx == 0 && onDelta != nil) ? { delta in
                    stateLock.lock()
                    onDelta?(delta)
                    stateLock.unlock()
                } : nil

                let spokenChunk = try encodeSingleChunk(
                    model: model,
                    chunkUTF8: chunks[idx],
                    persona: persona,
                    masterKey: masterKey,
                    macKey: macKey,
                    salt16: cSalt,
                    tailSeed16: cSeed,
                    onDelta: chunkStreamCb
                )

                stateLock.lock()
                results[idx] = spokenChunk
                if idx == 0 {
                    chunk0StreamFinished = true
                }
                if let cb = onDelta, chunk0StreamFinished, firstError == nil {
                    while nextToEmit < count, let readyStr = results[nextToEmit] {
                        cb("。" + readyStr)
                        nextToEmit += 1
                    }
                }
                stateLock.unlock()
            } catch {
                stateLock.lock()
                if firstError == nil {
                    firstError = error
                }
                stateLock.unlock()
            }
        }

        if let err = firstError {
            throw err
        }

        var unwrapped: [String] = []
        unwrapped.reserveCapacity(count)
        for item in results {
            guard let s = item, !s.isEmpty else {
                throw WhisperCryptoError.payloadTooLarge
            }
            unwrapped.append(s)
        }
        return unwrapped.joined(separator: "。")
    }

    private static func encodeSingleChunk(
        model: OpaquePointer,
        chunkUTF8: [UInt8],
        persona: Int32,
        masterKey: SymmetricKey,
        macKey: SymmetricKey,
        salt16: UInt16,
        tailSeed16: Data,
        onDelta: ((String) -> Void)?
    ) throws -> String {
        let compCap = max(chunkUTF8.count * 2 + 64, 256)
        var compBuf = Data(count: compCap)
        let compLen: Int32 = chunkUTF8.withUnsafeBufferPointer { inBuf in
            compBuf.withUnsafeMutableBytes { outPtr in
                whisper_tinylm_compress(
                    model,
                    inBuf.baseAddress,
                    chunkUTF8.count,
                    outPtr.bindMemory(to: UInt8.self).baseAddress,
                    compCap
                )
            }
        }
        guard compLen > 0 && Int(compLen) <= 4090 else {
            throw WhisperCryptoError.payloadTooLarge
        }
        let compressed = Data(compBuf.prefix(Int(compLen)))

        let saltData = Data([UInt8((salt16 >> 8) & 0xFF), UInt8(salt16 & 0xFF)])
        let sivTag = computeSivTag48(
            macKey: macKey,
            personaToken: persona,
            saltData: saltData,
            compressedPlaintext: compressed
        )
        let ciphertext = try chaCha20Xor(
            masterKey: masterKey,
            saltData: saltData,
            sivTag48: sivTag,
            input: compressed
        )

        let rawPayloadLen = UInt16(Self.sivTagLength + ciphertext.count)
        let mask16 = whisper_tinylm_length_mask16(salt16)
        let maskHi = UInt8((mask16 >> 8) & 0xFF)
        let maskLo = UInt8(mask16 & 0xFF)

        let hdrLen = rawPayloadLen <= 127 ? 3 : 4
        var packet = Data(capacity: hdrLen + Int(rawPayloadLen))
        packet.append(saltData)
        if rawPayloadLen <= 127 {
            packet.append(UInt8(rawPayloadLen & 0x7F) ^ maskHi)
        } else {
            let hi = UInt8(0x80 | ((rawPayloadLen >> 8) & 0x7F))
            let lo = UInt8(rawPayloadLen & 0xFF)
            packet.append(hi ^ maskHi)
            packet.append(lo ^ maskLo)
        }
        packet.append(sivTag)
        packet.append(ciphertext)

        let outCap = max(packet.count * 24 + 512, 2048)
        var outUTF8 = Data(count: outCap)
        let deltaBox = onDelta.map { StreamDeltaBox($0) }

        let spokenLen: Int32 = packet.withUnsafeBytes { pktPtr in
            tailSeed16.withUnsafeBytes { seedPtr in
                outUTF8.withUnsafeMutableBytes { outPtr in
                    if let box = deltaBox {
                        return withExtendedLifetime(box) {
                            let rawCtx = Unmanaged.passUnretained(box).toOpaque()
                            return whisper_tinylm_encode_spoken_stream(
                                model,
                                persona,
                                pktPtr.bindMemory(to: UInt8.self).baseAddress,
                                packet.count,
                                rawPayloadLen,
                                seedPtr.bindMemory(to: UInt8.self).baseAddress,
                                outPtr.bindMemory(to: UInt8.self).baseAddress,
                                outCap,
                                cStreamBridge,
                                rawCtx
                            )
                        }
                    } else {
                        return whisper_tinylm_encode_spoken(
                            model,
                            persona,
                            pktPtr.bindMemory(to: UInt8.self).baseAddress,
                            packet.count,
                            rawPayloadLen,
                            seedPtr.bindMemory(to: UInt8.self).baseAddress,
                            outPtr.bindMemory(to: UInt8.self).baseAddress,
                            outCap
                        )
                    }
                }
            }
        }
        guard spokenLen > 0,
              let spoken = String(data: outUTF8.prefix(Int(spokenLen)), encoding: .utf8) else {
            throw WhisperCryptoError.payloadTooLarge
        }
        return spoken
    }

    // MARK: - Single-Persona Early-Stop & Multi-Core Parallel Decryption

    public struct CandidatePacket {
        public let personaToken: Int32
        public let packet: Data
    }

    /// Splits a spoken text on `'。'`, rejects leading/trailing/empty `'。'` segments in O(1),
    /// verifies the first chunk with Single-Persona Early-Stop across `orderedProfiles` (checking 48-bit SIV
    /// BEFORE running neural decompression and BEFORE testing non-matching personas), then decodes & decompresses
    /// any remaining chunks in parallel across all CPU cores while streaming deltas in order.
    public static func tryDecryptSpokenMultiCore(
        _ spokenText: String,
        orderedProfiles: [PassphraseProfile],
        crypto: SaltedCrypto,
        onDelta: ((String, PassphraseProfile) -> Void)? = nil
    ) -> (plaintext: String, profile: PassphraseProfile)? {
        guard let model = sharedModel(), !orderedProfiles.isEmpty else {
            return nil
        }

        // Fast reject: spoken stego never starts or ends with '。' or has empty '。' parts
        let rawParts = spokenText.split(separator: "。", omittingEmptySubsequences: false)
        guard !rawParts.isEmpty else { return nil }

        var partsUTF8: [Data] = []
        partsUTF8.reserveCapacity(rawParts.count)
        for sub in rawParts {
            if sub.isEmpty { return nil }
            let d = Data(sub.utf8)
            if d.count < 12 { return nil }
            let ok: Int32 = d.withUnsafeBytes { ptr in
                whisper_tinylm_is_plausible_spoken(
                    model,
                    ptr.bindMemory(to: UInt8.self).baseAddress,
                    d.count
                )
            }
            if ok != 1 { return nil }
            partsUTF8.append(d)
        }

        // Pre-fetch cached master keys & SIV MAC keys once
        var preparedKeys: [(profile: PassphraseProfile, masterKey: SymmetricKey, macKey: SymmetricKey)] = []
        preparedKeys.reserveCapacity(orderedProfiles.count)
        for p in orderedProfiles {
            if let mk = try? crypto.derivedMasterKey(for: p.passphrase) {
                preparedKeys.append((p, mk, deriveSivMacKey(masterKey: mk)))
            }
        }
        guard !preparedKeys.isEmpty else { return nil }

        let prefPersona = orderedProfiles.first?.encodingStyle.personaTokenId ?? 0
        var orderedPersonas: [Int32] = []
        if prefPersona >= WHISPER_TLM_TOK_P_LIFE && prefPersona <= WHISPER_TLM_TOK_P_BRO {
            orderedPersonas.append(prefPersona)
        }
        for p in allPersonas where !orderedPersonas.contains(p) {
            orderedPersonas.append(p)
        }

        // Early-stop probe on chunk 0: decode one persona at a time and immediately verify 48-bit SIV!
        let part0 = partsUTF8[0]
        let pktCap0 = min(max(part0.count + 64, 512), 4160)
        var pktBuf0 = Data(count: pktCap0)

        var lockedPersona: Int32 = 0
        var lockedProfile: PassphraseProfile?
        var lockedMasterKey: SymmetricKey?
        var lockedMacKey: SymmetricKey?
        var comp0Data: Data?

        outerProbe: for persona in orderedPersonas {
            let extLen: Int32 = part0.withUnsafeBytes { inPtr in
                pktBuf0.withUnsafeMutableBytes { outPtr in
                    whisper_tinylm_decode_spoken(
                        model,
                        persona,
                        inPtr.bindMemory(to: UInt8.self).baseAddress,
                        part0.count,
                        outPtr.bindMemory(to: UInt8.self).baseAddress,
                        pktCap0
                    )
                }
            }
            guard extLen >= Int32(Self.minHeaderLength + Self.sivTagLength + 1) else {
                continue
            }
            let pkt0 = Data(pktBuf0.prefix(Int(extLen)))

            for entry in preparedKeys {
                if let verifiedComp = verifySivAndOpenCompressed(
                    packet: pkt0,
                    personaToken: persona,
                    masterKey: entry.masterKey,
                    macKey: entry.macKey
                ) {
                    lockedPersona = persona
                    lockedProfile = entry.profile
                    lockedMasterKey = entry.masterKey
                    lockedMacKey = entry.macKey
                    comp0Data = verifiedComp
                    break outerProbe
                }
            }
        }

        guard let matchedProfile = lockedProfile,
              let masterKey = lockedMasterKey,
              let macKey = lockedMacKey,
              let firstCompressed = comp0Data else {
            return nil
        }

        if partsUTF8.count == 1 {
            guard let plain0 = decompressCompressedSlice(
                model: model,
                compressed: firstCompressed,
                onDelta: onDelta.map { cb in { delta in cb(delta, matchedProfile) } }
            ) else {
                return nil
            }
            return (plain0, matchedProfile)
        }

        // Multi-chunk parallel decode + SIV verify + decompress across CPU cores!
        let count = partsUTF8.count
        let stateLock = NSLock()
        var plainChunks = [String?](repeating: nil, count: count)
        var failed = false
        var chunk0Done = (onDelta == nil)
        var nextToEmit = 1

        DispatchQueue.concurrentPerform(iterations: count) { idx in
            stateLock.lock()
            let abort = failed
            stateLock.unlock()
            if abort { return }

            if idx == 0 {
                let cb0: ((String) -> Void)? = (onDelta != nil) ? { delta in
                    stateLock.lock()
                    if !failed {
                        onDelta?(delta, matchedProfile)
                    }
                    stateLock.unlock()
                } : nil

                guard let p0 = decompressCompressedSlice(model: model, compressed: firstCompressed, onDelta: cb0) else {
                    stateLock.lock()
                    failed = true
                    stateLock.unlock()
                    return
                }

                stateLock.lock()
                plainChunks[0] = p0
                chunk0Done = true
                if let cb = onDelta, !failed {
                    while nextToEmit < count, let ready = plainChunks[nextToEmit] {
                        cb(ready, matchedProfile)
                        nextToEmit += 1
                    }
                }
                stateLock.unlock()
                return
            }

            let part = partsUTF8[idx]
            let cap = min(max(part.count + 64, 512), 4160)
            var pBuf = Data(count: cap)
            let extLen: Int32 = part.withUnsafeBytes { inPtr in
                pBuf.withUnsafeMutableBytes { outPtr in
                    whisper_tinylm_decode_spoken(
                        model,
                        lockedPersona,
                        inPtr.bindMemory(to: UInt8.self).baseAddress,
                        part.count,
                        outPtr.bindMemory(to: UInt8.self).baseAddress,
                        cap
                    )
                }
            }
            guard extLen >= Int32(Self.minHeaderLength + Self.sivTagLength + 1),
                  let compSlice = verifySivAndOpenCompressed(
                      packet: Data(pBuf.prefix(Int(extLen))),
                      personaToken: lockedPersona,
                      masterKey: masterKey,
                      macKey: macKey
                  ),
                  let plainSlice = decompressCompressedSlice(model: model, compressed: compSlice, onDelta: nil) else {
                stateLock.lock()
                failed = true
                stateLock.unlock()
                return
            }

            stateLock.lock()
            plainChunks[idx] = plainSlice
            if let cb = onDelta, chunk0Done, !failed {
                while nextToEmit < count, let ready = plainChunks[nextToEmit] {
                    cb(ready, matchedProfile)
                    nextToEmit += 1
                }
            }
            stateLock.unlock()
        }

        if failed { return nil }

        var fullPlain = ""
        for item in plainChunks {
            guard let s = item else { return nil }
            fullPlain += s
        }
        return (fullPlain, matchedProfile)
    }

    /// Legacy single-chunk packet extractor preserved for diagnostic callers.
    public static func extractCandidatePackets(
        _ spokenText: String,
        preferredPersona: Int32 = 0
    ) -> [CandidatePacket] {
        guard let model = sharedModel() else { return [] }
        let firstPart = spokenText.split(separator: "。", omittingEmptySubsequences: false).first.map(String.init) ?? spokenText
        let utf8 = Data(firstPart.utf8)
        guard utf8.count >= 12 else { return [] }

        let plausible: Int32 = utf8.withUnsafeBytes { ptr in
            whisper_tinylm_is_plausible_spoken(model, ptr.bindMemory(to: UInt8.self).baseAddress, utf8.count)
        }
        guard plausible == 1 else { return [] }

        var orderedPersonas: [Int32] = []
        if preferredPersona >= WHISPER_TLM_TOK_P_LIFE && preferredPersona <= WHISPER_TLM_TOK_P_BRO {
            orderedPersonas.append(preferredPersona)
        }
        for p in allPersonas where !orderedPersonas.contains(p) {
            orderedPersonas.append(p)
        }

        var results: [CandidatePacket] = []
        let pktCap = min(max(utf8.count + 64, 512), 4160)
        var pktBuf = Data(count: pktCap)
        for persona in orderedPersonas {
            let extractedLen: Int32 = utf8.withUnsafeBytes { inPtr in
                pktBuf.withUnsafeMutableBytes { outPtr in
                    whisper_tinylm_decode_spoken(
                        model,
                        persona,
                        inPtr.bindMemory(to: UInt8.self).baseAddress,
                        utf8.count,
                        outPtr.bindMemory(to: UInt8.self).baseAddress,
                        pktCap
                    )
                }
            }
            if extractedLen >= Int32(Self.minHeaderLength + Self.sivTagLength + 1) {
                results.append(CandidatePacket(personaToken: persona, packet: Data(pktBuf.prefix(Int(extractedLen)))))
            }
        }
        return results
    }

    public static func decryptPacket(
        _ candidate: CandidatePacket,
        passphrase: String,
        crypto: SaltedCrypto
    ) throws -> String {
        guard let model = sharedModel() else {
            throw WhisperCryptoError.invalidTextEncoding
        }
        let masterKey = try crypto.derivedMasterKey(for: passphrase)
        let macKey = deriveSivMacKey(masterKey: masterKey)
        guard let comp = verifySivAndOpenCompressed(
            packet: candidate.packet,
            personaToken: candidate.personaToken,
            masterKey: masterKey,
            macKey: macKey
        ) else {
            throw WhisperCryptoError.authenticationFailed
        }
        guard let plain = decompressCompressedSlice(model: model, compressed: comp, onDelta: nil) else {
            throw WhisperCryptoError.decompressionFailed
        }
        return plain
    }

    private static func verifySivAndOpenCompressed(
        packet pkt: Data,
        personaToken: Int32,
        masterKey: SymmetricKey,
        macKey: SymmetricKey
    ) -> Data? {
        guard pkt.count >= Self.minHeaderLength + Self.sivTagLength + 1 else {
            return nil
        }
        let base = pkt.startIndex
        let salt16 = (UInt16(pkt[base]) << 8) | UInt16(pkt[base + 1])
        let mask16 = whisper_tinylm_length_mask16(salt16)
        let b2 = pkt[base + 2] ^ UInt8((mask16 >> 8) & 0xFF)
        let hdrLen = ((b2 & 0x80) == 0) ? 3 : 4
        guard pkt.count >= hdrLen + Self.sivTagLength + 1 else {
            return nil
        }

        let saltData = Data(pkt[base..<(base + 2)])
        let sivTag = Data(pkt[(base + hdrLen)..<(base + hdrLen + Self.sivTagLength)])
        let ciphertext = Data(pkt[(base + hdrLen + Self.sivTagLength)..<pkt.endIndex])

        guard let candidateCompressed = try? chaCha20Xor(
            masterKey: masterKey,
            saltData: saltData,
            sivTag48: sivTag,
            input: ciphertext
        ) else {
            return nil
        }

        let expectedTag = computeSivTag48(
            macKey: macKey,
            personaToken: personaToken,
            saltData: saltData,
            compressedPlaintext: candidateCompressed
        )

        var diff: UInt8 = 0
        for i in 0..<Self.sivTagLength {
            diff |= expectedTag[expectedTag.startIndex + i] ^ sivTag[sivTag.startIndex + i]
        }
        return diff == 0 ? candidateCompressed : nil
    }

    private static func decompressCompressedSlice(
        model: OpaquePointer,
        compressed: Data,
        onDelta: ((String) -> Void)?
    ) -> String? {
        let outCap = max(compressed.count * 12 + 256, 4096)
        var outUTF8 = Data(count: outCap)
        let deltaBox = onDelta.map { StreamDeltaBox($0) }

        let plainLen: Int32 = compressed.withUnsafeBytes { compPtr in
            outUTF8.withUnsafeMutableBytes { outPtr in
                if let box = deltaBox {
                    return withExtendedLifetime(box) {
                        let rawCtx = Unmanaged.passUnretained(box).toOpaque()
                        return whisper_tinylm_decompress_stream(
                            model,
                            compPtr.bindMemory(to: UInt8.self).baseAddress,
                            compressed.count,
                            outPtr.bindMemory(to: UInt8.self).baseAddress,
                            outCap,
                            cStreamBridge,
                            rawCtx
                        )
                    }
                } else {
                    return whisper_tinylm_decompress(
                        model,
                        compPtr.bindMemory(to: UInt8.self).baseAddress,
                        compressed.count,
                        outPtr.bindMemory(to: UInt8.self).baseAddress,
                        outCap
                    )
                }
            }
        }
        guard plainLen > 0 else { return nil }
        return String(data: outUTF8.prefix(Int(plainLen)), encoding: .utf8)
    }

    // MARK: - Cryptographic Primitives (HKDF-SHA256 + HMAC-SHA256-48 + RFC 8439 ChaCha20)

    private static func deriveSivMacKey(masterKey: SymmetricKey) -> SymmetricKey {
        HKDF<SHA256>.deriveKey(
            inputKeyMaterial: masterKey,
            salt: sivMacSalt,
            info: sivMacInfo,
            outputByteCount: 32
        )
    }

    private static func computeSivTag48(
        macKey: SymmetricKey,
        personaToken: Int32,
        saltData: Data,
        compressedPlaintext: Data
    ) -> Data {
        var mac = HMAC<SHA256>(key: macKey)
        mac.update(data: Data([UInt8(personaToken & 0xFF)]))
        mac.update(data: saltData)
        mac.update(data: compressedPlaintext)
        let full = Data(mac.finalize())
        return Data(full.prefix(sivTagLength))
    }

    private static func chaCha20Xor(
        masterKey: SymmetricKey,
        saltData: Data,
        sivTag48: Data,
        input: Data
    ) throws -> Data {
        var hkdfSalt = Data(capacity: 8)
        hkdfSalt.append(saltData)
        hkdfSalt.append(sivTag48)

        let derived = HKDF<SHA256>.deriveKey(
            inputKeyMaterial: masterKey,
            salt: hkdfSalt,
            info: sivEncInfo,
            outputByteCount: 44
        )
        let derivedBytes = derived.withUnsafeBytes { Data($0) }
        let encKey = SymmetricKey(data: derivedBytes[0..<32])
        let nonce = try ChaChaPoly.Nonce(data: derivedBytes[32..<44])

        let sealed = try ChaChaPoly.seal(input, using: encKey, nonce: nonce, authenticating: Data())
        return sealed.ciphertext
    }
}
