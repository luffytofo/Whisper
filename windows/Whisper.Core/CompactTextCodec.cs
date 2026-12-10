using System.IO.Compression;
using System.Text;

namespace Whisper.Core;

/// <summary>
/// Deterministic, OS-independent compact text codec + RFC 1951 Raw DEFLATE (Whisper Protocol v1).
/// Iterates strictly over Unicode Scalar values (<see cref="Rune"/>) so macOS &amp; Windows
/// encode every character and Emoji identically bit-for-bit.
/// </summary>
public static class CompactTextCodec
{
    private const int MaxDecompressedBytes = 1_048_576;

    public static byte[] EncodeCompactCJK(string text)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetByteCount(text));
        foreach (Rune rune in text.EnumerateRunes())
        {
            uint u = (uint)rune.Value;
            if (u <= 0x007Fu)
            {
                ms.WriteByte((byte)u);
            }
            else if (u is >= 0x4E00u and <= 0x9FFFu)
            {
                uint d = u - 0x4E00u;
                ms.WriteByte((byte)(0x80u + (d >> 8)));
                ms.WriteByte((byte)(d & 0xFFu));
            }
            else if (u is >= 0x3000u and <= 0x303Fu)
            {
                uint d = 0x5200u + (u - 0x3000u);
                ms.WriteByte((byte)(0x80u + (d >> 8)));
                ms.WriteByte((byte)(d & 0xFFu));
            }
            else if (u is >= 0xFF00u and <= 0xFFEFu)
            {
                uint d = 0x5240u + (u - 0xFF00u);
                ms.WriteByte((byte)(0x80u + (d >> 8)));
                ms.WriteByte((byte)(d & 0xFFu));
            }
            else if (u is >= 0x2000u and <= 0x206Fu)
            {
                uint d = 0x5330u + (u - 0x2000u);
                ms.WriteByte((byte)(0x80u + (d >> 8)));
                ms.WriteByte((byte)(d & 0xFFu));
            }
            else if (u <= 0xFFFFu)
            {
                ms.WriteByte(0xE0);
                ms.WriteByte((byte)(u >> 8));
                ms.WriteByte((byte)(u & 0xFFu));
            }
            else
            {
                ms.WriteByte(0xE1);
                ms.WriteByte((byte)((u >> 16) & 0xFFu));
                ms.WriteByte((byte)((u >> 8) & 0xFFu));
                ms.WriteByte((byte)(u & 0xFFu));
            }
        }
        return ms.ToArray();
    }

    public static string DecodeCompactCJK(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder(data.Length);
        int i = 0;
        while (i < data.Length)
        {
            byte b0 = data[i];
            int codePoint;
            if (b0 <= 0x7F)
            {
                codePoint = b0;
                i += 1;
            }
            else if (b0 <= 0xDF)
            {
                if (i + 1 >= data.Length)
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);
                int d = ((b0 - 0x80) << 8) | data[i + 1];
                if (d <= 0x51FF)
                    codePoint = 0x4E00 + d;
                else if (d <= 0x523F)
                    codePoint = 0x3000 + (d - 0x5200);
                else if (d <= 0x532F)
                    codePoint = 0xFF00 + (d - 0x5240);
                else if (d <= 0x539F)
                    codePoint = 0x2000 + (d - 0x5330);
                else
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);
                i += 2;
            }
            else if (b0 == 0xE0)
            {
                if (i + 2 >= data.Length)
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);
                codePoint = (data[i + 1] << 8) | data[i + 2];
                i += 3;
            }
            else if (b0 == 0xE1)
            {
                if (i + 3 >= data.Length)
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);
                codePoint = (data[i + 1] << 16) | (data[i + 2] << 8) | data[i + 3];
                i += 4;
            }
            else
            {
                throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);
            }

            if (!Rune.TryCreate(codePoint, out Rune rune))
                throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidTextEncoding);
            sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    public static (byte[] Data, bool IsCompressed) EncodeOptimal(string text)
    {
        byte[] compact = EncodeCompactCJK(text);
        if (compact.Length > 32)
        {
            byte[]? deflated = RawDeflateCompress(compact);
            if (deflated is not null && deflated.Length < compact.Length)
            {
                return (deflated, true);
            }
        }
        return (compact, false);
    }

    public static string Decode(ReadOnlySpan<byte> data, bool isCompressed)
    {
        if (isCompressed)
        {
            byte[] inflated = RawDeflateDecompress(data)
                ?? throw new WhisperCryptoException(WhisperCryptoErrorCode.DecompressionFailed);
            return DecodeCompactCJK(inflated);
        }
        return DecodeCompactCJK(data);
    }

    public static byte[]? RawDeflateCompress(byte[] input)
    {
        if (input.Length == 0) return null;
        using var output = new MemoryStream(input.Length);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(input, 0, input.Length);
        }
        byte[] compressed = output.ToArray();
        return compressed.Length > 0 ? compressed : null;
    }

    public static byte[]? RawDeflateDecompress(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty) return null;
        try
        {
            using var src = new MemoryStream(input.ToArray());
            using var deflate = new DeflateStream(src, CompressionMode.Decompress);
            using var dst = new MemoryStream();
            byte[] buffer = new byte[4096];
            int totalRead = 0;
            while (true)
            {
                int read = deflate.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                totalRead += read;
                if (totalRead > MaxDecompressedBytes)
                    return null;
                dst.Write(buffer, 0, read);
            }
            return totalRead > 0 ? dst.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }
}
