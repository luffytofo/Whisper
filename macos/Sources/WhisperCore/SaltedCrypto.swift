import Foundation
import CryptoKit
import Security
import CArgon2

public enum WhisperCryptoError: Error, LocalizedError, Equatable {
    case emptyInput
    case payloadTooLarge
    case randomGenerationFailed
    case keyDerivationFailed
    case invalidHeader
    case truncatedData
    case authenticationFailed
    case decompressionFailed
    case invalidTextEncoding

    public var errorDescription: String? {
        switch self {
        case .emptyInput: return "输入内容为空"
        case .payloadTooLarge: return "文本过长，超出单条加密上限"
        case .randomGenerationFailed: return "系统随机数生成失败"
        case .keyDerivationFailed: return "密钥派生失败"
        case .invalidHeader: return "非有效转换格式"
        case .truncatedData: return "内容选中不完整，请确认首尾汉字没有漏选"
        case .authenticationFailed: return "口令不匹配，或末尾有漏选字"
        case .decompressionFailed: return "数据解压失败"
        case .invalidTextEncoding: return "解密结果文本解码失败"
        }
    }
}

/// Whisper Protocol v1 packet (`ChaCha20-Poly1305` + `Argon2id` + `HKDF-SHA256`):
/// - `nonce`: 12 bytes (96-bit CSPRNG = 8 Hanzi)
/// - `ciphertextAndTag`: N bytes padded plaintext + 16 bytes Poly1305 AEAD tag (N is a multiple of 8 bytes, >= 8)
/// - Minimum total packet = 36 bytes (288 bits + 1 stop bit = 289 bits -> 25 Hanzi)
public struct SaltedBitStream: Equatable {
    public let nonce: Data             // 12 bytes (96 bits)
    public let ciphertextAndTag: Data  // N bytes ciphertext + 16 bytes Poly1305 tag

    public init(nonce: Data, ciphertextAndTag: Data) {
        self.nonce = nonce
        self.ciphertextAndTag = ciphertextAndTag
    }
}

public final class SaltedCrypto: @unchecked Sendable {
    /// Out-of-the-box public default passphrase for non-sensitive casual obfuscation.
    /// Sensitive conversations MUST use a private high-entropy key or custom passphrase.
    public static let defaultPassphrase = "whisper-public-default-v1"

    public static let nonceLength = 12       // 96 bits (RFC 8439 ChaCha20-Poly1305)
    public static let tagLength = 16         // 128 bits (Poly1305)
    public static let blockAlignment = 8     // 8-byte block alignment hides short-reply lengths
    public static let minimumCiphertextLength = blockAlignment

    public static let argon2Salt = Data("Whisper.Protocol.v1.Argon2id.Salt".utf8)
    public static let argon2Iterations: UInt32 = 3
    public static let argon2MemoryKiB: UInt32 = 65_536 // 64 MiB memory-hard KDF
    public static let argon2Parallelism: UInt32 = 1

    public static let hkdfInfo = Data("Whisper.v1.ChaCha20Poly1305.Key".utf8)
    public static let aeadAAD = Data("Whisper.v1".utf8)
    public static let maskDomain = Data("Whisper.v1.BitMask".utf8)

    private let cacheLock = NSLock()
    private var masterKeyCache: [String: SymmetricKey] = [:]

    public init() {}

    // MARK: - Encrypt / Decrypt

    public func encryptToBitStream(plaintext: String, passphrase: String) throws -> SaltedBitStream {
        let nonce = try Self.randomBytes(count: Self.nonceLength)
        let paddedPayload = try Self.buildPaddedPayload(plaintext, randomPaddingSource: nil)
        return try sealPaddedPayload(paddedPayload, nonce: nonce, passphrase: passphrase)
    }

    /// Deterministic encryption helper intended solely for cross-platform protocol test vector verification.
    public func encryptToBitStreamDeterministic(
        plaintext: String,
        passphrase: String,
        nonce: Data,
        paddingBytes: Data
    ) throws -> SaltedBitStream {
        guard nonce.count == Self.nonceLength else {
            throw WhisperCryptoError.invalidHeader
        }
        let paddedPayload = try Self.buildPaddedPayload(plaintext, randomPaddingSource: paddingBytes)
        return try sealPaddedPayload(paddedPayload, nonce: nonce, passphrase: passphrase)
    }

    private func sealPaddedPayload(
        _ paddedPayload: Data,
        nonce: Data,
        passphrase: String
    ) throws -> SaltedBitStream {
        let masterKey = try derivedMasterKey(for: passphrase)
        let messageKey = Self.deriveMessageKey(masterKey: masterKey, nonce: nonce)
        let polyNonce = try ChaChaPoly.Nonce(data: nonce)
        let sealed = try ChaChaPoly.seal(
            paddedPayload,
            using: messageKey,
            nonce: polyNonce,
            authenticating: Self.aeadAAD
        )

        var combined = Data(capacity: sealed.ciphertext.count + sealed.tag.count)
        combined.append(sealed.ciphertext)
        combined.append(sealed.tag)
        return SaltedBitStream(nonce: nonce, ciphertextAndTag: combined)
    }

    public func decryptFromBitStream(_ stream: SaltedBitStream, passphrase: String) throws -> String {
        guard stream.nonce.count == Self.nonceLength else {
            throw WhisperCryptoError.truncatedData
        }
        guard stream.ciphertextAndTag.count >= Self.minimumCiphertextLength + Self.tagLength else {
            throw WhisperCryptoError.truncatedData
        }

        let ctLen = stream.ciphertextAndTag.count - Self.tagLength
        guard ctLen % Self.blockAlignment == 0 else {
            throw WhisperCryptoError.truncatedData
        }

        let base = stream.ciphertextAndTag.startIndex
        let ciphertext = Data(stream.ciphertextAndTag[base..<(base + ctLen)])
        let tag = Data(stream.ciphertextAndTag[(base + ctLen)..<(base + ctLen + Self.tagLength)])

        let masterKey = try derivedMasterKey(for: passphrase)
        let messageKey = Self.deriveMessageKey(masterKey: masterKey, nonce: stream.nonce)
        let polyNonce = try ChaChaPoly.Nonce(data: stream.nonce)
        let box = try ChaChaPoly.SealedBox(nonce: polyNonce, ciphertext: ciphertext, tag: tag)

        let opened: Data
        do {
            opened = try ChaChaPoly.open(box, using: messageKey, authenticating: Self.aeadAAD)
        } catch {
            throw WhisperCryptoError.authenticationFailed
        }

        guard let header = opened.first, (header & 0x80) == 0 else {
            throw WhisperCryptoError.invalidHeader
        }
        let isCompressed = (header & 0x40) != 0
        let padLen = Int(header & 0x3F)
        guard padLen < Self.blockAlignment, 1 + padLen < opened.count else {
            throw WhisperCryptoError.invalidHeader
        }

        let bodyEnd = opened.count - padLen
        let body = Data(opened[1..<bodyEnd])
        return try CompactTextCodec.decode(body, isCompressed: isCompressed)
    }

    private static func buildPaddedPayload(_ plaintext: String, randomPaddingSource: Data?) throws -> Data {
        guard !plaintext.isEmpty else {
            throw WhisperCryptoError.emptyInput
        }
        let (rawBody, isCompressed) = CompactTextCodec.encodeOptimal(plaintext)
        guard !rawBody.isEmpty else {
            throw WhisperCryptoError.emptyInput
        }
        guard rawBody.count <= 65_535 else {
            throw WhisperCryptoError.payloadTooLarge
        }

        let unpaddedLen = 1 + rawBody.count
        let padLen = (blockAlignment - (unpaddedLen % blockAlignment)) % blockAlignment
        let header: UInt8 = (isCompressed ? 0x40 : 0x00) | UInt8(padLen)

        var padded = Data(capacity: unpaddedLen + padLen)
        padded.append(header)
        padded.append(rawBody)
        if padLen > 0 {
            if let fixedPad = randomPaddingSource {
                guard fixedPad.count >= padLen else {
                    throw WhisperCryptoError.invalidHeader
                }
                padded.append(fixedPad.prefix(padLen))
            } else {
                padded.append(try randomBytes(count: padLen))
            }
        }
        return padded
    }

    // MARK: - Bit Packing & Masking (`[96b nonce][masked: 8*(ct+tag) bits + 10* padding]`)

    public static func packToSymbols(_ stream: SaltedBitStream, bitsPerSymbol: Int) -> [UInt64] {
        let nonceBits = nonceLength * 8 // 96 bits
        let unpaddedAfterNonceBits = stream.ciphertextAndTag.count * 8 + 1
        let totalRawBits = nonceBits + unpaddedAfterNonceBits
        let remainder = totalRawBits % bitsPerSymbol
        let padZeros = (remainder == 0) ? 0 : (bitsPerSymbol - remainder)
        let afterNonceBits = unpaddedAfterNonceBits + padZeros

        var bits: [UInt8] = []
        bits.reserveCapacity(nonceBits + afterNonceBits)

        // 1. 96-bit nonce (unmasked, already CSPRNG uniform)
        for byte in stream.nonce {
            for i in stride(from: 7, through: 0, by: -1) {
                bits.append((byte >> i) & 1)
            }
        }

        // 2. Post-nonce bits: [ciphertextAndTag][1][0...0]
        var postBits: [UInt8] = []
        postBits.reserveCapacity(afterNonceBits)
        for byte in stream.ciphertextAndTag {
            for i in stride(from: 7, through: 0, by: -1) {
                postBits.append((byte >> i) & 1)
            }
        }
        postBits.append(1) // '1' end marker of 10* bit padding
        if padZeros > 0 {
            postBits.append(contentsOf: repeatElement(UInt8(0), count: padZeros))
        }

        // Mask postBits with SHA-256(nonce || maskDomain || counter) so trailing bit padding carries zero fingerprint
        let maskBytes = publicMaskStream(nonce: stream.nonce, byteCount: (afterNonceBits + 7) / 8)
        for idx in 0..<postBits.count {
            let maskBit = (maskBytes[idx / 8] >> (7 - (idx % 8))) & 1
            bits.append(postBits[idx] ^ maskBit)
        }

        var symbols: [UInt64] = []
        symbols.reserveCapacity(bits.count / bitsPerSymbol)
        var i = 0
        while i < bits.count {
            var val: UInt64 = 0
            for j in 0..<bitsPerSymbol {
                val = (val << 1) | UInt64(bits[i + j])
            }
            symbols.append(val)
            i += bitsPerSymbol
        }
        return symbols
    }

    public static func unpackFromSymbols(_ symbols: [UInt64], bitsPerSymbol: Int) throws -> SaltedBitStream {
        let nonceBits = nonceLength * 8 // 96 bits
        let totalBits = symbols.count * bitsPerSymbol
        let minRequiredBits = nonceBits + (minimumCiphertextLength + tagLength) * 8 + 1 // 96 + 192 + 1 = 289 bits (25 Hanzi)
        guard totalBits >= minRequiredBits else {
            throw WhisperCryptoError.truncatedData
        }

        var bits: [UInt8] = []
        bits.reserveCapacity(totalBits)
        for sym in symbols {
            for shift in stride(from: bitsPerSymbol - 1, through: 0, by: -1) {
                bits.append(UInt8((sym >> shift) & 1))
            }
        }

        // 1. Read 96-bit nonce
        var nonce = Data(capacity: nonceLength)
        for bIdx in 0..<nonceLength {
            var byte: UInt8 = 0
            for j in 0..<8 {
                byte = (byte << 1) | bits[bIdx * 8 + j]
            }
            nonce.append(byte)
        }

        // 2. Unmask post-nonce bits
        let afterNonceBits = totalBits - nonceBits
        let maskBytes = publicMaskStream(nonce: nonce, byteCount: (afterNonceBits + 7) / 8)
        var postBits = [UInt8](repeating: 0, count: afterNonceBits)
        for idx in 0..<afterNonceBits {
            let maskBit = (maskBytes[idx / 8] >> (7 - (idx % 8))) & 1
            postBits[idx] = bits[nonceBits + idx] ^ maskBit
        }

        // 3. Strip trailing `10*` bit padding (stop bit must lie within the last `bitsPerSymbol` bits)
        var markerIndex: Int?
        let minSearchIdx = max(0, postBits.count - bitsPerSymbol)
        for idx in stride(from: postBits.count - 1, through: minSearchIdx, by: -1) {
            if postBits[idx] == 1 {
                markerIndex = idx
                break
            }
        }
        guard let endIdx = markerIndex, endIdx >= (minimumCiphertextLength + tagLength) * 8 else {
            throw WhisperCryptoError.truncatedData
        }

        guard endIdx % 8 == 0 else {
            throw WhisperCryptoError.truncatedData
        }

        let byteCount = endIdx / 8
        var ciphertextAndTag = Data(capacity: byteCount)
        for bIdx in 0..<byteCount {
            var byte: UInt8 = 0
            let start = bIdx * 8
            for j in 0..<8 {
                byte = (byte << 1) | postBits[start + j]
            }
            ciphertextAndTag.append(byte)
        }

        return SaltedBitStream(nonce: nonce, ciphertextAndTag: ciphertextAndTag)
    }

    // MARK: - Key Derivation (Argon2id + HKDF-SHA256)

    public func prewarmPassphrases(_ passphrases: [String]) {
        for pass in passphrases {
            _ = try? derivedMasterKey(for: pass)
        }
    }

    public func derivedMasterKey(for passphrase: String) throws -> SymmetricKey {
        let effectivePass = passphrase.isEmpty ? Self.defaultPassphrase : passphrase

        cacheLock.lock()
        if let key = masterKeyCache[effectivePass] {
            cacheLock.unlock()
            return key
        }
        cacheLock.unlock()

        let derived = try Self.argon2idRaw(
            password: Data(effectivePass.utf8),
            salt: Self.argon2Salt,
            secret: Data(),
            associatedData: Data(),
            iterations: Self.argon2Iterations,
            memoryKiB: Self.argon2MemoryKiB,
            parallelism: Self.argon2Parallelism,
            outputLength: 32
        )

        let key = SymmetricKey(data: derived)
        cacheLock.lock()
        if masterKeyCache.count >= 64 {
            masterKeyCache.removeAll()
        }
        masterKeyCache[effectivePass] = key
        cacheLock.unlock()
        return key
    }

    public static func deriveMessageKey(masterKey: SymmetricKey, nonce: Data) -> SymmetricKey {
        HKDF<SHA256>.deriveKey(
            inputKeyMaterial: masterKey,
            salt: nonce,
            info: hkdfInfo,
            outputByteCount: 32
        )
    }

    public static func argon2idRaw(
        password: Data,
        salt: Data,
        secret: Data = Data(),
        associatedData: Data = Data(),
        iterations: UInt32,
        memoryKiB: UInt32,
        parallelism: UInt32,
        outputLength: Int
    ) throws -> Data {
        var out = Data(count: outputLength)
        let rc: Int32 = out.withUnsafeMutableBytes { outBuf in
            password.withUnsafeBytes { pwdBuf in
                salt.withUnsafeBytes { saltBuf in
                    secret.withUnsafeBytes { secBuf in
                        associatedData.withUnsafeBytes { adBuf in
                            whisper_argon2id_hash(
                                pwdBuf.bindMemory(to: UInt8.self).baseAddress, password.count,
                                saltBuf.bindMemory(to: UInt8.self).baseAddress, salt.count,
                                secBuf.bindMemory(to: UInt8.self).baseAddress, secret.count,
                                adBuf.bindMemory(to: UInt8.self).baseAddress, associatedData.count,
                                iterations,
                                memoryKiB,
                                parallelism,
                                outBuf.bindMemory(to: UInt8.self).baseAddress, outputLength
                            )
                        }
                    }
                }
            }
        }
        guard rc == 0 else {
            throw WhisperCryptoError.keyDerivationFailed
        }
        return out
    }

    public static func publicMaskStream(nonce: Data, byteCount: Int) -> [UInt8] {
        var out: [UInt8] = []
        out.reserveCapacity(byteCount + 32)
        var counter: UInt32 = 0
        while out.count < byteCount {
            var blockInput = Data(capacity: nonce.count + maskDomain.count + 4)
            blockInput.append(nonce)
            blockInput.append(maskDomain)
            var be = counter.bigEndian
            withUnsafeBytes(of: &be) { blockInput.append(contentsOf: $0) }
            let digest = SHA256.hash(data: blockInput)
            out.append(contentsOf: digest)
            counter &+= 1
        }
        return out
    }

    public static func randomBytes(count: Int) throws -> Data {
        var bytes = Data(count: count)
        let result = bytes.withUnsafeMutableBytes { buf in
            SecRandomCopyBytes(kSecRandomDefault, count, buf.baseAddress!)
        }
        guard result == errSecSuccess else {
            throw WhisperCryptoError.randomGenerationFailed
        }
        return bytes
    }
}
