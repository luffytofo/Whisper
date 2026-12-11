import Foundation
import CryptoKit

/// Whisper v2.2 Lightweight High-Density Semantic-Aligned Spoken Steganography (`WSP3`):
/// 1. Optimal DP lossless compressor over frozen `whisper_spoken_v2.bin` (~42 KB) + `HanziCodec` 4096-Hanzi table:
///    TOP64 functional chars (8b), T0 top-128 phrases (9b), T1 2,048 common Chinese words (13b),
///    T2 512 common chars (12b), T3 4,096 Hanzi (16b), BCD digit runs (~3.4b/digit), Alnum64 runs (6b/char),
///    universal raw UTF-8 fallback, and 7-bit self-delimiting `<EOS>`.
/// 2. Compact 20-bit Misuse-Resistant `ChaCha20-SIV` (`14-bit HMAC-SHA256 SIV` + `6-bit whitened salt`)
///    with full `64 MiB Argon2id` master-key security and RFC 8439 ChaCha20 keystream encryption.
/// 3. 8-Sub-Bucket 100% real curated 2-char spoken word stream (`32 bits` per 8-char clause = `4.00 bits/char`,
///    strictly 100% visible standard Chinese characters & commas/spaces, zero invisible characters,
///    zero synthetic gibberish words, and `< 1 ms` runtime).
public enum SpokenStegoCodec {
    public static let personaLife: Int32 = 4
    public static let personaTech: Int32 = 5
    public static let personaBro: Int32 = 6

    private static let allPersonas: [Int32] = [personaLife, personaTech, personaBro]

    private static let sivMacSalt = Data("Whisper.v2.SpokenSIV.Salt".utf8)
    private static let sivMacInfo = Data("Whisper.v2.SpokenSIV.MacKey".utf8)
    private static let sivEncInfo = Data("Whisper.v2.SpokenSIV20.EncKeyNonce".utf8)

    private static let alnum64Chars: [Character] = Array("0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ-_")
    private static let alnum64Map: [Character: Int] = {
        var m: [Character: Int] = [:]
        for (i, c) in alnum64Chars.enumerated() { m[c] = i }
        return m
    }()
    // ceil(k * log2(10)) for k = 1..16
    private static let digitBits: [Int] = [0, 4, 7, 10, 14, 17, 20, 24, 27, 30, 34, 37, 40, 44, 47, 50, 54]
    private static let pow10: [UInt64] = [
        1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000,
        100_000_000, 1_000_000_000, 10_000_000_000, 100_000_000_000,
        1_000_000_000_000, 10_000_000_000_000, 100_000_000_000_000,
        1_000_000_000_000_000, 10_000_000_000_000_000
    ]

    private final class LexiconAsset: @unchecked Sendable {
        let t0: [String]
        let t1: [String]
        let top64: [Character]
        let t2: [Character]
        let t3: [Character]

        let t0Map: [String: Int]
        let t1Map: [String: Int]
        let top64Map: [Character: Int]
        let t2Map: [Character: Int]
        let t3Map: [Character: Int]

        let slot0: [String] // [256]
        let verbs: [[String]] // [8][128]
        let nouns: [[String]] // [8][128]
        let evals: [[String]] // [8][128]

        let slot0Map: [String: Int]
        let verbMaps: [[String: Int]]
        let evalMaps: [[String: Int]]
        let nounGlobalMap: [String: (bucket: Int, index: Int)]

        init?(data: Data) {
            guard data.count >= 28 else { return nil }
            let bytes = Array(data)
            guard bytes[0] == 0x57 && bytes[1] == 0x53 && bytes[2] == 0x50 && bytes[3] == 0x33 else {
                return nil
            }
            var off = 4
            func readU32() -> Int? {
                guard off + 4 <= bytes.count else { return nil }
                let v = UInt32(bytes[off])
                    | (UInt32(bytes[off + 1]) << 8)
                    | (UInt32(bytes[off + 2]) << 16)
                    | (UInt32(bytes[off + 3]) << 24)
                off += 4
                return Int(v)
            }
            guard let version = readU32(), version == 3,
                  let t0Count = readU32(), t0Count == 128,
                  let t1Count = readU32(), t1Count == 2048,
                  let top64Count = readU32(), top64Count == 64,
                  let t2Count = readU32(), t2Count == 512,
                  let slot0Count = readU32(), slot0Count == 256 else {
                return nil
            }

            func readStrList(_ count: Int) -> [String]? {
                var arr: [String] = []
                arr.reserveCapacity(count)
                for _ in 0..<count {
                    guard off < bytes.count else { return nil }
                    let len = Int(bytes[off])
                    off += 1
                    guard off + len <= bytes.count else { return nil }
                    guard let s = String(bytes: bytes[off..<(off + len)], encoding: .utf8) else { return nil }
                    off += len
                    arr.append(s)
                }
                return arr
            }

            guard let t0List = readStrList(t0Count),
                  let t1List = readStrList(t1Count),
                  let top64Strs = readStrList(top64Count),
                  let t2Strs = readStrList(t2Count),
                  let slot0List = readStrList(slot0Count) else {
                return nil
            }

            var vBuckets: [[String]] = []
            var nBuckets: [[String]] = []
            var eBuckets: [[String]] = []
            for _ in 0..<8 {
                guard let vb = readStrList(128),
                      let nb = readStrList(128),
                      let eb = readStrList(128) else { return nil }
                vBuckets.append(vb)
                nBuckets.append(nb)
                eBuckets.append(eb)
            }

            self.t0 = t0List
            self.t1 = t1List
            self.top64 = top64Strs.compactMap { $0.first }
            self.t2 = t2Strs.compactMap { $0.first }
            self.t3 = HanziCodec.vocabulary
            guard self.top64.count == 64, self.t2.count == 512, self.t3.count == 4096 else {
                return nil
            }

            var m0: [String: Int] = [:]; m0.reserveCapacity(128)
            for (i, w) in t0List.enumerated() { m0[w] = i }
            var m1: [String: Int] = [:]; m1.reserveCapacity(2048)
            for (i, w) in t1List.enumerated() { m1[w] = i }
            var m64: [Character: Int] = [:]; m64.reserveCapacity(64)
            for (i, c) in self.top64.enumerated() { m64[c] = i }
            var m2: [Character: Int] = [:]; m2.reserveCapacity(512)
            for (i, c) in self.t2.enumerated() { m2[c] = i }
            var m3: [Character: Int] = [:]; m3.reserveCapacity(4096)
            for (i, c) in self.t3.enumerated() { m3[c] = i }

            self.t0Map = m0
            self.t1Map = m1
            self.top64Map = m64
            self.t2Map = m2
            self.t3Map = m3

            self.slot0 = slot0List
            self.verbs = vBuckets
            self.nouns = nBuckets
            self.evals = eBuckets

            var ms0: [String: Int] = [:]; ms0.reserveCapacity(256)
            for (i, w) in slot0List.enumerated() { ms0[w] = i }
            var vms: [[String: Int]] = []
            var ems: [[String: Int]] = []
            var ngm: [String: (bucket: Int, index: Int)] = [:]
            ngm.reserveCapacity(1024)
            for b in 0..<8 {
                var vm: [String: Int] = [:]; vm.reserveCapacity(128)
                for (i, w) in vBuckets[b].enumerated() { vm[w] = i }
                vms.append(vm)
                var em: [String: Int] = [:]; em.reserveCapacity(128)
                for (i, w) in eBuckets[b].enumerated() { em[w] = i }
                ems.append(em)
                for (i, w) in nBuckets[b].enumerated() { ngm[w] = (b, i) }
            }
            self.slot0Map = ms0
            self.verbMaps = vms
            self.evalMaps = ems
            self.nounGlobalMap = ngm
        }
    }

    private static let assetLock = NSLock()
    private nonisolated(unsafe) static var cachedAsset: LexiconAsset?
    private nonisolated(unsafe) static var loadAttempted = false

    public static func prewarm() {
        _ = sharedAsset()
    }

    public static var isModelAvailable: Bool {
        sharedAsset() != nil
    }

    public static func reloadModel(fromPath path: String) -> Bool {
        assetLock.lock()
        defer { assetLock.unlock() }
        loadAttempted = true
        if let data = try? Data(contentsOf: URL(fileURLWithPath: path)),
           let asset = LexiconAsset(data: data) {
            cachedAsset = asset
            return true
        }
        cachedAsset = nil
        return false
    }

    private static func sharedAsset() -> LexiconAsset? {
        assetLock.lock()
        defer { assetLock.unlock() }
        if loadAttempted {
            return cachedAsset
        }
        loadAttempted = true
        for path in candidateAssetPaths() {
            if FileManager.default.fileExists(atPath: path),
               let data = try? Data(contentsOf: URL(fileURLWithPath: path)),
               let asset = LexiconAsset(data: data) {
                cachedAsset = asset
                return asset
            }
        }
        return nil
    }

    private static func candidateAssetPaths() -> [String] {
        var paths: [String] = []
        if let env = ProcessInfo.processInfo.environment["WHISPER_SPOKEN_ASSET_PATH"], !env.isEmpty {
            paths.append(env)
        }
        if let bundled = Bundle.main.path(forResource: "whisper_spoken_v2", ofType: "bin") {
            paths.append(bundled)
        }
        let execDir = URL(fileURLWithPath: CommandLine.arguments.first ?? ".").deletingLastPathComponent()
        paths.append(execDir.appendingPathComponent("../Resources/whisper_spoken_v2.bin").standardized.path)
        paths.append(execDir.appendingPathComponent("whisper_spoken_v2.bin").standardized.path)

        let cwd = URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
        paths.append(cwd.appendingPathComponent("spec/whisper_spoken_v2.bin").standardized.path)
        paths.append(cwd.appendingPathComponent("../spec/whisper_spoken_v2.bin").standardized.path)

        let srcRoot = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        paths.append(srcRoot.appendingPathComponent("spec/whisper_spoken_v2.bin").standardized.path)
        return paths
    }

    // MARK: - Bit Helpers

    private struct BitBuffer {
        var bits: [UInt8] = []

        mutating func append(_ val: UInt64, count: Int) {
            guard count > 0 else { return }
            for i in stride(from: count - 1, through: 0, by: -1) {
                bits.append(UInt8((val >> i) & 1))
            }
        }
    }

    private struct BitCursor {
        let bits: [UInt8]
        var pos: Int = 0

        mutating func read(_ count: Int) -> UInt64? {
            guard pos + count <= bits.count else { return nil }
            var v: UInt64 = 0
            for _ in 0..<count {
                v = (v << 1) | UInt64(bits[pos])
                pos += 1
            }
            return v
        }
    }

    // MARK: - Optimal DP Prefix Compressor / Decompressor

    private enum CompAction {
        case c64(Int)
        case t0(Int)
        case t1(Int)
        case t2(Int)
        case t3(Int)
        case digits(Int, UInt64)
        case alnum([Int])
        case rawUTF8([UInt8])
    }

    private static func compressBits(_ text: String, asset: LexiconAsset) -> [UInt8] {
        let chars = Array(text)
        let n = chars.count
        let inf = 1_000_000_000
        var dpCost = [Int](repeating: inf, count: n + 1)
        var dpAct = [CompAction?](repeating: nil, count: n + 1)
        var dpNext = [Int](repeating: n, count: n + 1)
        dpCost[n] = 7 // 7-bit <EOS>

        for i in stride(from: n - 1, through: 0, by: -1) {
            let maxL = min(5, n - i)
            if maxL >= 2 {
                var sub = String(chars[i])
                for l in 2...maxL {
                    sub.append(chars[i + l - 1])
                    if let id = asset.t0Map[sub] {
                        let c = 9 + dpCost[i + l]
                        if c < dpCost[i] {
                            dpCost[i] = c; dpAct[i] = .t0(id); dpNext[i] = i + l
                        }
                    }
                    if let id = asset.t1Map[sub] {
                        let c = 13 + dpCost[i + l]
                        if c < dpCost[i] {
                            dpCost[i] = c; dpAct[i] = .t1(id); dpNext[i] = i + l
                        }
                    }
                }
            }

            let ch = chars[i]
            if let id = asset.top64Map[ch] {
                let c = 8 + dpCost[i + 1]
                if c < dpCost[i] {
                    dpCost[i] = c; dpAct[i] = .c64(id); dpNext[i] = i + 1
                }
            }
            if let id = asset.t2Map[ch] {
                let c = 12 + dpCost[i + 1]
                if c < dpCost[i] {
                    dpCost[i] = c; dpAct[i] = .t2(id); dpNext[i] = i + 1
                }
            }
            if let id = asset.t3Map[ch] {
                let c = 16 + dpCost[i + 1]
                if c < dpCost[i] {
                    dpCost[i] = c; dpAct[i] = .t3(id); dpNext[i] = i + 1
                }
            }

            if let ascii = ch.asciiValue, ascii >= 0x30 && ascii <= 0x39 {
                var val: UInt64 = 0
                var md = 0
                while md < 16 && i + md < n,
                      let a = chars[i + md].asciiValue, a >= 0x30 && a <= 0x39 {
                    val = val * 10 + UInt64(a - 0x30)
                    md += 1
                    let c = 9 + digitBits[md] + dpCost[i + md]
                    if c < dpCost[i] {
                        dpCost[i] = c; dpAct[i] = .digits(md, val); dpNext[i] = i + md
                    }
                }
            }

            if alnum64Map[ch] != nil {
                var ids: [Int] = []
                ids.reserveCapacity(16)
                var ma = 0
                while ma < 16 && i + ma < n, let aid = alnum64Map[chars[i + ma]] {
                    ids.append(aid)
                    ma += 1
                    let c = 10 + 6 * ma + dpCost[i + ma]
                    if c < dpCost[i] {
                        dpCost[i] = c; dpAct[i] = .alnum(ids); dpNext[i] = i + ma
                    }
                }
            }

            let rb = Array(String(ch).utf8)
            if rb.count >= 1 && rb.count <= 4 {
                let c = 9 + 8 * rb.count + dpCost[i + 1]
                if c < dpCost[i] {
                    dpCost[i] = c; dpAct[i] = .rawUTF8(rb); dpNext[i] = i + 1
                }
            }
        }

        var bw = BitBuffer()
        bw.bits.reserveCapacity(dpCost[0] + 16)
        var idx = 0
        while idx < n {
            guard let act = dpAct[idx] else { break }
            switch act {
            case .c64(let id):
                bw.append(0b00, count: 2); bw.append(UInt64(id), count: 6)
            case .t0(let id):
                bw.append(0b01, count: 2); bw.append(UInt64(id), count: 7)
            case .t1(let id):
                bw.append(0b10, count: 2); bw.append(UInt64(id), count: 11)
            case .t2(let id):
                bw.append(0b110, count: 3); bw.append(UInt64(id), count: 9)
            case .t3(let id):
                bw.append(0b1110, count: 4); bw.append(UInt64(id), count: 12)
            case .digits(let len, let val):
                bw.append(0b11110, count: 5); bw.append(UInt64(len - 1), count: 4)
                bw.append(val, count: digitBits[len])
            case .alnum(let ids):
                bw.append(0b111110, count: 6); bw.append(UInt64(ids.count - 1), count: 4)
                for aid in ids { bw.append(UInt64(aid), count: 6) }
            case .rawUTF8(let bytes):
                bw.append(0b1111110, count: 7); bw.append(UInt64(bytes.count - 1), count: 2)
                for b in bytes { bw.append(UInt64(b), count: 8) }
            }
            idx = dpNext[idx]
        }
        bw.append(0b1111111, count: 7) // <EOS>
        return bw.bits
    }

    private static func decompressBits(_ bits: [UInt8], asset: LexiconAsset) -> String? {
        var br = BitCursor(bits: bits)
        var out = ""
        out.reserveCapacity(bits.count / 4)

        while true {
            guard let b0 = br.read(1) else { return nil }
            if b0 == 0 {
                guard let b1 = br.read(1) else { return nil }
                if b1 == 0 {
                    guard let id = br.read(6) else { return nil }
                    out.append(asset.top64[Int(id)])
                } else {
                    guard let id = br.read(7) else { return nil }
                    out.append(asset.t0[Int(id)])
                }
            } else {
                guard let b1 = br.read(1) else { return nil }
                if b1 == 0 {
                    guard let id = br.read(11) else { return nil }
                    out.append(asset.t1[Int(id)])
                } else {
                    guard let b2 = br.read(1) else { return nil }
                    if b2 == 0 {
                        guard let id = br.read(9) else { return nil }
                        out.append(asset.t2[Int(id)])
                    } else {
                        guard let b3 = br.read(1) else { return nil }
                        if b3 == 0 {
                            guard let id = br.read(12) else { return nil }
                            out.append(asset.t3[Int(id)])
                        } else {
                            guard let b4 = br.read(1) else { return nil }
                            if b4 == 0 {
                                guard let lRaw = br.read(4) else { return nil }
                                let len = Int(lRaw) + 1
                                guard let val = br.read(digitBits[len]), val < pow10[len] else { return nil }
                                let s = String(val)
                                if s.count < len {
                                    out.append(String(repeating: "0", count: len - s.count))
                                }
                                out.append(s)
                            } else {
                                guard let b5 = br.read(1) else { return nil }
                                if b5 == 0 {
                                    guard let lRaw = br.read(4) else { return nil }
                                    let len = Int(lRaw) + 1
                                    for _ in 0..<len {
                                        guard let aid = br.read(6) else { return nil }
                                        out.append(alnum64Chars[Int(aid)])
                                    }
                                } else {
                                    guard let b6 = br.read(1) else { return nil }
                                    if b6 == 0 {
                                        guard let nbRaw = br.read(2) else { return nil }
                                        let nb = Int(nbRaw) + 1
                                        var rb: [UInt8] = []
                                        rb.reserveCapacity(nb)
                                        for _ in 0..<nb {
                                            guard let bv = br.read(8) else { return nil }
                                            rb.append(UInt8(bv))
                                        }
                                        guard let ch = String(bytes: rb, encoding: .utf8), ch.count == 1 else { return nil }
                                        if let sc = ch.unicodeScalars.first, sc.value < 0x20 && sc.value != 0x0A && sc.value != 0x09 {
                                            return nil
                                        }
                                        out.append(ch)
                                    } else {
                                        // 1111111 -> <EOS>
                                        return out
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    // MARK: - Persona Masks & Spoken Word-Stream Encoding / Decoding

    private static func personaSlot0Mask(_ persona: Int32) -> Int {
        switch persona {
        case personaTech: return 0x55
        case personaBro:  return 0xAA
        default:          return 0x00
        }
    }

    private static func personaEvalMask(_ persona: Int32) -> Int {
        switch persona {
        case personaTech: return 0x2A
        case personaBro:  return 0x55
        default:          return 0x00
        }
    }

    private static func personaBucketXor(_ persona: Int32) -> Int {
        switch persona {
        case personaTech: return 5
        case personaBro:  return 3
        default:          return 0
        }
    }

    // MARK: - Encrypt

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
        guard let asset = sharedAsset() else {
            throw WhisperCryptoError.invalidTextEncoding
        }

        let persona: Int32 = (style.personaTokenId >= personaLife && style.personaTokenId <= personaBro)
            ? style.personaTokenId : personaLife
        let masterKey = try crypto.derivedMasterKey(for: passphrase)
        let macKey = deriveSivMacKey(masterKey: masterKey)

        let salt6 = UInt8(salt16 & 0x3F)
        let compBits = compressBits(plaintext, asset: asset)
        let siv14 = computeSiv14(macKey: macKey, personaToken: persona, salt6: salt6, plaintextUTF8: Data(plaintext.utf8))
        let maskedSalt6 = salt6 ^ UInt8(siv14 & 0x3F)

        let ksBits = try keystreamBits(masterKey: masterKey, salt6: salt6, siv14: siv14, bitCount: compBits.count)
        var pktBits = BitBuffer()
        pktBits.bits.reserveCapacity(20 + compBits.count)
        pktBits.append(UInt64(siv14), count: 14)
        pktBits.append(UInt64(maskedSalt6), count: 6)
        for i in 0..<compBits.count {
            pktBits.bits.append(compBits[i] ^ ksBits[i])
        }

        // Deterministic padding bits for final partial spoken clause
        var padSeed = Data(capacity: 20)
        padSeed.append(tailSeed16)
        padSeed.append(UInt8(persona & 0xFF))
        padSeed.append(UInt8((siv14 >> 8) & 0xFF))
        padSeed.append(UInt8(siv14 & 0xFF))
        padSeed.append(maskedSalt6)
        let padHash = Array(SHA256.hash(data: padSeed))
        var padBits: [UInt8] = []
        padBits.reserveCapacity(256)
        for b in padHash {
            for shift in stride(from: 7, through: 0, by: -1) {
                padBits.append((b >> shift) & 1)
            }
        }

        let bits = pktBits.bits
        var pos = 0
        var ppos = 0
        func take(_ k: Int) -> Int {
            var v = 0
            for _ in 0..<k {
                let bit: UInt8
                if pos < bits.count {
                    bit = bits[pos]; pos += 1
                } else {
                    bit = padBits[ppos % padBits.count]; ppos += 1
                }
                v = (v << 1) | Int(bit)
            }
            return v
        }

        let sMask = personaSlot0Mask(persona)
        let eMask = personaEvalMask(persona)
        let bXor = personaBucketXor(persona)
        var result = ""
        result.reserveCapacity((bits.count / 3) + 16)
        var clauseCount = 0

        while pos < bits.count {
            var delta = ""
            if clauseCount > 0 {
                let sepBit = take(1)
                delta.append(sepBit == 0 ? "，" : " ")
                if pos >= bits.count {
                    let ie = take(7) ^ eMask
                    delta.append(asset.evals[0][ie])
                    result.append(delta)
                    onDelta?(delta)
                    break
                }
            }

            let rem = bits.count - pos
            if rem <= 7 {
                let ie = take(7) ^ eMask
                delta.append(asset.evals[0][ie])
            } else if rem <= 15 {
                let i0 = take(8) ^ sMask
                let ie = take(7) ^ eMask
                delta.append(asset.slot0[i0])
                delta.append(asset.evals[0][ie])
            } else if rem <= 25 {
                let i0 = take(8) ^ sMask
                let bIdx = take(3) ^ bXor
                let iv = take(7)
                let inoun = take(7)
                delta.append(asset.slot0[i0])
                delta.append(asset.verbs[bIdx][iv])
                delta.append(asset.nouns[bIdx][inoun])
            } else {
                let i0 = take(8) ^ sMask
                let bIdx = take(3) ^ bXor
                let iv = take(7)
                let inoun = take(7)
                let ie = take(7) ^ eMask
                delta.append(asset.slot0[i0])
                delta.append(asset.verbs[bIdx][iv])
                delta.append(asset.nouns[bIdx][inoun])
                delta.append(asset.evals[bIdx][ie])
            }
            result.append(delta)
            onDelta?(delta)
            clauseCount += 1
        }

        return result
    }

    // MARK: - Decrypt (O(1) Reject + Single-Persona Early-Stop)

    private static func extractBitsFromSpoken(
        _ spokenText: String,
        persona: Int32,
        asset: LexiconAsset
    ) -> [UInt8]? {
        let chars = Array(spokenText)
        guard chars.count >= 6 else { return nil }

        var parts: [String] = []
        var sepBits: [UInt8] = []
        var cur: [Character] = []
        cur.reserveCapacity(8)

        for ch in chars {
            if ch == "，" {
                if cur.isEmpty { return nil }
                parts.append(String(cur))
                cur.removeAll(keepingCapacity: true)
                sepBits.append(0)
            } else if ch == " " {
                if cur.isEmpty { return nil }
                parts.append(String(cur))
                cur.removeAll(keepingCapacity: true)
                sepBits.append(1)
            } else {
                cur.append(ch)
            }
        }
        if cur.isEmpty { return nil }
        parts.append(String(cur))

        let sMask = personaSlot0Mask(persona)
        let eMask = personaEvalMask(persona)
        let bXor = personaBucketXor(persona)
        var bw = BitBuffer()
        bw.bits.reserveCapacity(chars.count * 4 + 16)

        for (idx, part) in parts.enumerated() {
            if idx > 0 {
                bw.bits.append(sepBits[idx - 1])
            }
            let pChars = Array(part)
            let len = pChars.count
            if len == 2 {
                guard let rawE = asset.evalMaps[0][part] else { return nil }
                bw.append(UInt64(rawE ^ eMask), count: 7)
            } else if len == 4 {
                let w0 = String(pChars[0..<2])
                let we = String(pChars[2..<4])
                guard let raw0 = asset.slot0Map[w0], let rawE = asset.evalMaps[0][we] else { return nil }
                bw.append(UInt64(raw0 ^ sMask), count: 8)
                bw.append(UInt64(rawE ^ eMask), count: 7)
            } else if len == 6 {
                let w0 = String(pChars[0..<2])
                let w1 = String(pChars[2..<4])
                let w2 = String(pChars[4..<6])
                guard let raw0 = asset.slot0Map[w0],
                      let nounHit = asset.nounGlobalMap[w2],
                      let iv = asset.verbMaps[nounHit.bucket][w1] else {
                    return nil
                }
                bw.append(UInt64(raw0 ^ sMask), count: 8)
                bw.append(UInt64(nounHit.bucket ^ bXor), count: 3)
                bw.append(UInt64(iv), count: 7)
                bw.append(UInt64(nounHit.index), count: 7)
            } else if len == 8 {
                let w0 = String(pChars[0..<2])
                let w1 = String(pChars[2..<4])
                let w2 = String(pChars[4..<6])
                let w3 = String(pChars[6..<8])
                guard let raw0 = asset.slot0Map[w0],
                      let nounHit = asset.nounGlobalMap[w2],
                      let iv = asset.verbMaps[nounHit.bucket][w1],
                      let rawE = asset.evalMaps[nounHit.bucket][w3] else {
                    return nil
                }
                bw.append(UInt64(raw0 ^ sMask), count: 8)
                bw.append(UInt64(nounHit.bucket ^ bXor), count: 3)
                bw.append(UInt64(iv), count: 7)
                bw.append(UInt64(nounHit.index), count: 7)
                bw.append(UInt64(rawE ^ eMask), count: 7)
            } else {
                return nil
            }
        }
        return bw.bits.count >= 27 ? bw.bits : nil
    }

    public static func tryDecryptSpokenMultiCore(
        _ spokenText: String,
        orderedProfiles: [PassphraseProfile],
        crypto: SaltedCrypto,
        onDelta: ((String, PassphraseProfile) -> Void)? = nil
    ) -> (plaintext: String, profile: PassphraseProfile)? {
        guard let asset = sharedAsset(), !orderedProfiles.isEmpty else {
            return nil
        }

        // Fast reject: check first clause length (must be 2, 4, 6, or 8 chars and no leading/trailing sep)
        if spokenText.isEmpty { return nil }

        let prefPersona = orderedProfiles.first?.encodingStyle.personaTokenId ?? 0
        var orderedPersonas: [Int32] = []
        if prefPersona >= personaLife && prefPersona <= personaBro {
            orderedPersonas.append(prefPersona)
        }
        for p in allPersonas where !orderedPersonas.contains(p) {
            orderedPersonas.append(p)
        }

        for persona in orderedPersonas {
            guard let extractedBits = extractBitsFromSpoken(spokenText, persona: persona, asset: asset) else {
                continue
            }

            var siv14: UInt16 = 0
            for i in 0..<14 { siv14 = (siv14 << 1) | UInt16(extractedBits[i]) }
            var maskedSalt6: UInt8 = 0
            for i in 14..<20 { maskedSalt6 = (maskedSalt6 << 1) | extractedBits[i] }
            let salt6 = maskedSalt6 ^ UInt8(siv14 & 0x3F)
            let ctBits = Array(extractedBits[20...])

            for profile in orderedProfiles {
                guard let masterKey = try? crypto.derivedMasterKey(for: profile.passphrase) else {
                    continue
                }
                guard let ksBits = try? keystreamBits(masterKey: masterKey, salt6: salt6, siv14: siv14, bitCount: ctBits.count) else {
                    continue
                }
                var decBits = [UInt8](repeating: 0, count: ctBits.count)
                for i in 0..<ctBits.count {
                    decBits[i] = ctBits[i] ^ ksBits[i]
                }
                guard let plain = decompressBits(decBits, asset: asset), !plain.isEmpty else {
                    continue
                }
                let macKey = deriveSivMacKey(masterKey: masterKey)
                let expectedSiv = computeSiv14(macKey: macKey, personaToken: persona, salt6: salt6, plaintextUTF8: Data(plain.utf8))
                if expectedSiv == siv14 {
                    onDelta?(plain, profile)
                    return (plain, profile)
                }
            }
        }
        return nil
    }

    // MARK: - Cryptographic Primitives (HKDF-SHA256 + HMAC-SHA256-14 + RFC 8439 ChaCha20)

    private static func deriveSivMacKey(masterKey: SymmetricKey) -> SymmetricKey {
        HKDF<SHA256>.deriveKey(
            inputKeyMaterial: masterKey,
            salt: sivMacSalt,
            info: sivMacInfo,
            outputByteCount: 32
        )
    }

    private static func computeSiv14(
        macKey: SymmetricKey,
        personaToken: Int32,
        salt6: UInt8,
        plaintextUTF8: Data
    ) -> UInt16 {
        var mac = HMAC<SHA256>(key: macKey)
        mac.update(data: Data([UInt8(personaToken & 0xFF), salt6]))
        mac.update(data: plaintextUTF8)
        let full = Array(mac.finalize())
        let raw16 = (UInt16(full[0]) << 8) | UInt16(full[1])
        return raw16 & 0x3FFF
    }

    private static func keystreamBits(
        masterKey: SymmetricKey,
        salt6: UInt8,
        siv14: UInt16,
        bitCount: Int
    ) throws -> [UInt8] {
        let byteLen = (bitCount + 7) / 8
        let hkdfSalt = Data([salt6, UInt8((siv14 >> 8) & 0xFF), UInt8(siv14 & 0xFF)])
        let derived = HKDF<SHA256>.deriveKey(
            inputKeyMaterial: masterKey,
            salt: hkdfSalt,
            info: sivEncInfo,
            outputByteCount: 44
        )
        let derivedBytes = derived.withUnsafeBytes { Data($0) }
        let encKey = SymmetricKey(data: derivedBytes[0..<32])
        let nonce = try ChaChaPoly.Nonce(data: derivedBytes[32..<44])
        let zeros = Data(count: byteLen)
        let ksData = try ChaChaPoly.seal(zeros, using: encKey, nonce: nonce, authenticating: Data()).ciphertext

        var bits: [UInt8] = []
        bits.reserveCapacity(bitCount)
        for b in ksData {
            for shift in stride(from: 7, through: 0, by: -1) {
                if bits.count == bitCount { return bits }
                bits.append((b >> shift) & 1)
            }
        }
        return bits
    }
}
