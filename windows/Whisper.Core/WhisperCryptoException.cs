namespace Whisper.Core;

public enum WhisperCryptoErrorCode
{
    EmptyInput,
    PayloadTooLarge,
    RandomGenerationFailed,
    KeyDerivationFailed,
    InvalidHeader,
    TruncatedData,
    AuthenticationFailed,
    DecompressionFailed,
    InvalidTextEncoding
}

public sealed class WhisperCryptoException : Exception
{
    public WhisperCryptoErrorCode Code { get; }

    public WhisperCryptoException(WhisperCryptoErrorCode code, string? detail = null)
        : base(detail is { Length: > 0 } ? $"{GetUserMessage(code)} ({detail})" : GetUserMessage(code))
    {
        Code = code;
    }

    public static string GetUserMessage(WhisperCryptoErrorCode code) => code switch
    {
        WhisperCryptoErrorCode.EmptyInput => "输入内容为空",
        WhisperCryptoErrorCode.PayloadTooLarge => "文本过长，超出单条加密上限",
        WhisperCryptoErrorCode.RandomGenerationFailed => "系统随机数生成失败",
        WhisperCryptoErrorCode.KeyDerivationFailed => "密钥派生失败",
        WhisperCryptoErrorCode.InvalidHeader => "非有效转换格式",
        WhisperCryptoErrorCode.TruncatedData => "内容选中不完整，请确认首尾汉字没有漏选",
        WhisperCryptoErrorCode.AuthenticationFailed => "口令不匹配，或末尾有漏选字",
        WhisperCryptoErrorCode.DecompressionFailed => "数据解压失败",
        WhisperCryptoErrorCode.InvalidTextEncoding => "解密结果文本解码失败",
        _ => "加解密失败"
    };
}
