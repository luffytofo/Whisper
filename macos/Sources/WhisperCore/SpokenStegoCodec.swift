import Foundation
import CryptoKit
import CTinyLM

/// Whisper v2 Symmetric Neural Compression + Misuse-Resistant `ChaCha20-SIV` + Zero-KL Range Steganography:
/// 1. Forward pass of frozen `Int8` `TinyChatLM` (`<BOS>, <COMPRESS>`) compresses UTF-8 plaintext near ~2-3 bits/char.
/// 2. `ChaCha20-SIV` (`16-bit salt` + `48-bit HMAC-SHA256 SIV Tag/Synthetic Nonce` + `256-bit ChaCha20`) encrypts
///    with full `64 MiB Argon2id` master-key security, zero nonce-reuse XOR leakage, and only 10 bytes total framing.
/// 3. Reverse settled-bit range steganography (`<BOS>, <P_PERSONA>`) maps the uniform encrypted packet onto natural,
///    persona-conditioned WeChat spoken Chinese sentences ending cleanly at `<EOS>`.
public enum SpokenStegoCodec {
    public static let sivTagLength = 6 // 48-bit SIV MAC/Nonce (1 in 281 trillion forgery resistance)
    public static let minHeaderLength = 3 // salt16 (2B BE) + varint maskedPayloadLen (1B for <=127, 2B for 128..4096)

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

        // Walk up from #filePath (`.../macos/Sources/WhisperCore/SpokenStegoCodec.swift` -> `.../spec/whisper_talk_v1.bin`)
        let srcRoot = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        paths.append(srcRoot.appendingPathComponent("spec/whisper_talk_v1.bin").standardized.path)
        return paths
    }

    // MARK: - Encrypt (Plaintext -> Neural Compress -> ChaCha20-SIV -> Spoken WeChat Text)

    public static func encryptSpoken(
        plaintext: String,
        passphrase: String,
        style: EncodingStyle,
        crypto: SaltedCrypto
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
            crypto: crypto
        )
    }

    public static func encryptSpokenDeterministic(
        plaintext: String,
        passphrase: String,
        style: EncodingStyle,
        salt16: UInt16,
        tailSeed16: Data,
        crypto: SaltedCrypto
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

        // 1. Forward Neural Arithmetic Compression
        let plainUTF8 = Data(plaintext.utf8)
        let compCap = max(plainUTF8.count * 2 + 64, 256)
        var compBuf = Data(count: compCap)
        let compLen: Int32 = plainUTF8.withUnsafeBytes { inPtr in
            compBuf.withUnsafeMutableBytes { outPtr in
                whisper_tinylm_compress(
                    model,
                    inPtr.bindMemory(to: UInt8.self).baseAddress,
                    plainUTF8.count,
                    outPtr.bindMemory(to: UInt8.self).baseAddress,
                    compCap
                )
            }
        }
        guard compLen > 0 && Int(compLen) <= 4090 else {
            throw WhisperCryptoError.payloadTooLarge
        }
        let compressed = compBuf.prefix(Int(compLen))

        // 2. ChaCha20-SIV Seal
        let masterKey = try crypto.derivedMasterKey(for: passphrase)
        let saltData = Data([UInt8((salt16 >> 8) & 0xFF), UInt8(salt16 & 0xFF)])
        let sivTag = computeSivTag48(
            masterKey: masterKey,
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

        // 3. Settled-Bit Persona Spoken Generation
        let outCap = max(packet.count * 24 + 512, 2048)
        var outUTF8 = Data(count: outCap)
        let spokenLen: Int32 = packet.withUnsafeBytes { pktPtr in
            tailSeed16.withUnsafeBytes { seedPtr in
                outUTF8.withUnsafeMutableBytes { outPtr in
                    whisper_tinylm_encode_spoken(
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
        guard spokenLen > 0 else {
            throw WhisperCryptoError.payloadTooLarge
        }
        guard let spoken = String(data: outUTF8.prefix(Int(spokenLen)), encoding: .utf8) else {
            throw WhisperCryptoError.invalidTextEncoding
        }
        return spoken
    }

    // MARK: - Extract & Decrypt (Spoken WeChat Text -> Candidate SIV Packets -> Verify 48-bit SIV -> Decompress)

    public struct CandidatePacket {
        public let personaToken: Int32
        public let packet: Data
    }

    /// Runs fast O(N) structural check first; if plausible, tests the 3 personas to extract any valid SIV packet.
    /// Does NOT depend on passphrases, so multi-profile verification never repeats neural forward passes!
    public static func extractCandidatePackets(
        _ spokenText: String,
        preferredPersona: Int32 = 0
    ) -> [CandidatePacket] {
        guard let model = sharedModel() else {
            return []
        }
        let utf8 = Data(spokenText.utf8)
        guard utf8.count >= 12 else {
            return []
        }

        let plausible: Int32 = utf8.withUnsafeBytes { ptr in
            whisper_tinylm_is_plausible_spoken(
                model,
                ptr.bindMemory(to: UInt8.self).baseAddress,
                utf8.count
            )
        }
        guard plausible == 1 else {
            return []
        }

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
                results.append(CandidatePacket(
                    personaToken: persona,
                    packet: Data(pktBuf.prefix(Int(extractedLen)))
                ))
            }
        }
        return results
    }

    public static func decryptPacket(
        _ candidate: CandidatePacket,
        passphrase: String,
        crypto: SaltedCrypto
    ) throws -> String {
        let pkt = candidate.packet
        guard pkt.count >= Self.minHeaderLength + Self.sivTagLength + 1 else {
            throw WhisperCryptoError.truncatedData
        }
        guard let model = sharedModel() else {
            throw WhisperCryptoError.invalidTextEncoding
        }

        let base = pkt.startIndex
        let salt16 = (UInt16(pkt[base]) << 8) | UInt16(pkt[base + 1])
        let mask16 = whisper_tinylm_length_mask16(salt16)
        let b2 = pkt[base + 2] ^ UInt8((mask16 >> 8) & 0xFF)
        let hdrLen = ((b2 & 0x80) == 0) ? 3 : 4
        guard pkt.count >= hdrLen + Self.sivTagLength + 1 else {
            throw WhisperCryptoError.truncatedData
        }

        let saltData = Data(pkt[base..<(base + 2)])
        let sivTag = Data(pkt[(base + hdrLen)..<(base + hdrLen + Self.sivTagLength)])
        let ciphertext = Data(pkt[(base + hdrLen + Self.sivTagLength)..<pkt.endIndex])

        let masterKey = try crypto.derivedMasterKey(for: passphrase)
        let candidateCompressed = try chaCha20Xor(
            masterKey: masterKey,
            saltData: saltData,
            sivTag48: sivTag,
            input: ciphertext
        )
        let expectedTag = computeSivTag48(
            masterKey: masterKey,
            personaToken: candidate.personaToken,
            saltData: saltData,
            compressedPlaintext: candidateCompressed
        )

        // Constant-time 48-bit SIV MAC verification BEFORE running neural decompression
        var diff: UInt8 = 0
        for i in 0..<Self.sivTagLength {
            diff |= expectedTag[expectedTag.startIndex + i] ^ sivTag[sivTag.startIndex + i]
        }
        guard diff == 0 else {
            throw WhisperCryptoError.authenticationFailed
        }

        let outCap = max(candidateCompressed.count * 12 + 256, 4096)
        var outUTF8 = Data(count: outCap)
        let plainLen: Int32 = candidateCompressed.withUnsafeBytes { compPtr in
            outUTF8.withUnsafeMutableBytes { outPtr in
                whisper_tinylm_decompress(
                    model,
                    compPtr.bindMemory(to: UInt8.self).baseAddress,
                    candidateCompressed.count,
                    outPtr.bindMemory(to: UInt8.self).baseAddress,
                    outCap
                )
            }
        }
        guard plainLen > 0,
              let plaintext = String(data: outUTF8.prefix(Int(plainLen)), encoding: .utf8) else {
            throw WhisperCryptoError.decompressionFailed
        }
        return plaintext
    }

    // MARK: - Cryptographic Primitives (HKDF-SHA256 + HMAC-SHA256-48 + RFC 8439 ChaCha20)

    private static func computeSivTag48(
        masterKey: SymmetricKey,
        personaToken: Int32,
        saltData: Data,
        compressedPlaintext: Data
    ) -> Data {
        let macKey = HKDF<SHA256>.deriveKey(
            inputKeyMaterial: masterKey,
            salt: sivMacSalt,
            info: sivMacInfo,
            outputByteCount: 32
        )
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

        // RFC 8439 ChaCha20-Poly1305 seal encrypts `input` with ChaCha20 starting at block counter = 1.
        // Because ChaCha20 is XOR-symmetric, sealing again with the identical (key, nonce) decrypts cleanly.
        let sealed = try ChaChaPoly.seal(input, using: encKey, nonce: nonce, authenticating: Data())
        return sealed.ciphertext
    }
}
