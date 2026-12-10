import Foundation
import Compression

/// Deterministic, OS-independent compact text codec + RFC 1951 Raw DEFLATE (`Whisper Protocol v1`):
/// - Eliminates Apple-specific `CFString`/GB18030 dependencies so macOS, Windows, Linux, and mobile
///   clients encode and decode every Unicode scalar identically bit-for-bit.
///
/// Binary layout of `CompactCJK`:
/// - `0x00...0x7F`: 1 byte ASCII scalar `u`
/// - `0x80...0xD3` (`2 bytes`): `d = ((b0 - 0x80) << 8) | b1` in `0x0000...0x539F`:
///   - `0x0000...0x51FF`: CJK Unified Ideographs (`0x4E00 + d`)
///   - `0x5200...0x523F`: CJK Symbols & Punctuation (`0x3000 + (d - 0x5200)`)
///   - `0x5240...0x532F`: Halfwidth & Fullwidth Forms (`0xFF00 + (d - 0x5240)`)
///   - `0x5330...0x539F`: General Punctuation (`0x2000 + (d - 0x5330)`, e.g. `“”‘’—…•\u{2005}`)
/// - `0xE0` (`3 bytes`): `[0xE0, u >> 8, u & 0xFF]` for other BMP scalars `0x0080...0xFFFF`
/// - `0xE1` (`4 bytes`): `[0xE1, (u >> 16) & 0xFF, (u >> 8) & 0xFF, u & 0xFF]` for `0x10000...0x10FFFF`
public enum CompactTextCodec {
    public static func encodeCompactCJK(_ text: String) -> Data {
        var out = Data()
        out.reserveCapacity(text.utf8.count)

        for scalar in text.unicodeScalars {
            let u = scalar.value
            if u <= 0x007F {
                out.append(UInt8(u))
            } else if u >= 0x4E00 && u <= 0x9FFF {
                let d = u - 0x4E00
                out.append(0x80 + UInt8(d >> 8))
                out.append(UInt8(d & 0xFF))
            } else if u >= 0x3000 && u <= 0x303F {
                let d = 0x5200 + (u - 0x3000)
                out.append(0x80 + UInt8(d >> 8))
                out.append(UInt8(d & 0xFF))
            } else if u >= 0xFF00 && u <= 0xFFEF {
                let d = 0x5240 + (u - 0xFF00)
                out.append(0x80 + UInt8(d >> 8))
                out.append(UInt8(d & 0xFF))
            } else if u >= 0x2000 && u <= 0x206F {
                let d = 0x5330 + (u - 0x2000)
                out.append(0x80 + UInt8(d >> 8))
                out.append(UInt8(d & 0xFF))
            } else if u <= 0xFFFF {
                out.append(0xE0)
                out.append(UInt8(u >> 8))
                out.append(UInt8(u & 0xFF))
            } else {
                out.append(0xE1)
                out.append(UInt8((u >> 16) & 0xFF))
                out.append(UInt8((u >> 8) & 0xFF))
                out.append(UInt8(u & 0xFF))
            }
        }
        return out
    }

    public static func decodeCompactCJK(_ data: Data) throws -> String {
        var scalars = String.UnicodeScalarView()
        let bytes = Array(data)
        var i = 0

        while i < bytes.count {
            let b0 = bytes[i]
            let codePoint: UInt32
            if b0 <= 0x7F {
                codePoint = UInt32(b0)
                i += 1
            } else if b0 <= 0xDF {
                guard i + 1 < bytes.count else {
                    throw WhisperCryptoError.invalidTextEncoding
                }
                let d = (UInt32(b0 - 0x80) << 8) | UInt32(bytes[i + 1])
                if d <= 0x51FF {
                    codePoint = 0x4E00 + d
                } else if d <= 0x523F {
                    codePoint = 0x3000 + (d - 0x5200)
                } else if d <= 0x532F {
                    codePoint = 0xFF00 + (d - 0x5240)
                } else if d <= 0x539F {
                    codePoint = 0x2000 + (d - 0x5330)
                } else {
                    throw WhisperCryptoError.invalidTextEncoding
                }
                i += 2
            } else if b0 == 0xE0 {
                guard i + 2 < bytes.count else {
                    throw WhisperCryptoError.invalidTextEncoding
                }
                codePoint = (UInt32(bytes[i + 1]) << 8) | UInt32(bytes[i + 2])
                i += 3
            } else if b0 == 0xE1 {
                guard i + 3 < bytes.count else {
                    throw WhisperCryptoError.invalidTextEncoding
                }
                codePoint = (UInt32(bytes[i + 1]) << 16) | (UInt32(bytes[i + 2]) << 8) | UInt32(bytes[i + 3])
                i += 4
            } else {
                throw WhisperCryptoError.invalidTextEncoding
            }

            guard let scalar = UnicodeScalar(codePoint) else {
                throw WhisperCryptoError.invalidTextEncoding
            }
            scalars.append(scalar)
        }

        return String(scalars)
    }

    /// Encodes `text` using CompactCJK, applying RFC 1951 Raw DEFLATE when it yields a smaller payload.
    public static func encodeOptimal(_ text: String) -> (data: Data, isCompressed: Bool) {
        let compact = encodeCompactCJK(text)
        if compact.count > 32, let deflated = rawDeflateCompress(compact), deflated.count < compact.count {
            return (deflated, true)
        }
        return (compact, false)
    }

    public static func decode(_ data: Data, isCompressed: Bool) throws -> String {
        let rawBytes: Data
        if isCompressed {
            guard let inflated = rawDeflateDecompress(data) else {
                throw WhisperCryptoError.decompressionFailed
            }
            rawBytes = inflated
        } else {
            rawBytes = data
        }
        return try decodeCompactCJK(rawBytes)
    }

    /// RFC 1951 Raw DEFLATE compression (`COMPRESSION_ZLIB` in Apple's Compression framework emits raw DEFLATE).
    public static func rawDeflateCompress(_ input: Data) -> Data? {
        guard !input.isEmpty else { return nil }
        let dstCapacity = max(input.count + 64, 128)
        var dstBuffer = [UInt8](repeating: 0, count: dstCapacity)
        let compressedSize = input.withUnsafeBytes { srcBuf -> Int in
            guard let srcPtr = srcBuf.bindMemory(to: UInt8.self).baseAddress else { return 0 }
            return compression_encode_buffer(&dstBuffer, dstCapacity, srcPtr, input.count, nil, COMPRESSION_ZLIB)
        }
        guard compressedSize > 0 else { return nil }
        return Data(bytes: dstBuffer, count: compressedSize)
    }

    /// RFC 1951 Raw DEFLATE decompression.
    public static func rawDeflateDecompress(_ input: Data) -> Data? {
        guard !input.isEmpty else { return nil }
        var dstCapacity = max(input.count * 4, 256)
        let maxCapacity = 1_048_576
        while dstCapacity <= maxCapacity {
            var dstBuffer = [UInt8](repeating: 0, count: dstCapacity)
            let decompressedSize = input.withUnsafeBytes { srcBuf -> Int in
                guard let srcPtr = srcBuf.bindMemory(to: UInt8.self).baseAddress else { return 0 }
                return compression_decode_buffer(&dstBuffer, dstCapacity, srcPtr, input.count, nil, COMPRESSION_ZLIB)
            }
            if decompressedSize > 0 && decompressedSize < dstCapacity {
                return Data(bytes: dstBuffer, count: decompressedSize)
            }
            dstCapacity *= 2
        }
        return nil
    }
}
