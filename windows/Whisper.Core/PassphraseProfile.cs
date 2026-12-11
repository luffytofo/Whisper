using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Whisper.Core;

public enum EncodingStyle
{
    SpokenLife,
    SpokenTech,
    SpokenBro,
    HanziDot,
    HanziStealth,
    Mojibake,
    TechToken,
    Emoji
}

public static class EncodingStyleExtensions
{
    public static EncodingStyle[] AllStyles { get; } =
    {
        EncodingStyle.SpokenLife,
        EncodingStyle.SpokenTech,
        EncodingStyle.SpokenBro,
        EncodingStyle.HanziDot,
        EncodingStyle.HanziStealth,
        EncodingStyle.Mojibake,
        EncodingStyle.TechToken,
        EncodingStyle.Emoji
    };

    public static bool IsSpokenStyle(this EncodingStyle style) =>
        style is EncodingStyle.SpokenLife or EncodingStyle.SpokenTech or EncodingStyle.SpokenBro;

    public static int PersonaTokenId(this EncodingStyle style) => style switch
    {
        EncodingStyle.SpokenLife => SpokenStegoCodec.PersonaLife,
        EncodingStyle.SpokenTech => SpokenStegoCodec.PersonaTech,
        EncodingStyle.SpokenBro => SpokenStegoCodec.PersonaBro,
        _ => 0
    };

    public static string ToWireString(this EncodingStyle style) => style switch
    {
        EncodingStyle.SpokenLife => "spoken_life",
        EncodingStyle.SpokenTech => "spoken_tech",
        EncodingStyle.SpokenBro => "spoken_bro",
        EncodingStyle.HanziDot => "hanzi_dot",
        EncodingStyle.HanziStealth => "hanzi_stealth",
        EncodingStyle.Mojibake => "mojibake",
        EncodingStyle.TechToken => "tech_token",
        EncodingStyle.Emoji => "emoji",
        _ => "hanzi_dot"
    };

    public static EncodingStyle FromWireString(string? raw, bool fallbackHideDot = false) => raw switch
    {
        "spoken_life" => EncodingStyle.SpokenLife,
        "spoken_tech" => EncodingStyle.SpokenTech,
        "spoken_bro" => EncodingStyle.SpokenBro,
        "hanzi_dot" => EncodingStyle.HanziDot,
        "hanzi_stealth" => EncodingStyle.HanziStealth,
        "mojibake" => EncodingStyle.Mojibake,
        "tech_token" => EncodingStyle.TechToken,
        "emoji" => EncodingStyle.Emoji,
        _ => fallbackHideDot ? EncodingStyle.HanziStealth : EncodingStyle.HanziDot
    };

    public static string DisplayName(this EncodingStyle style) => style switch
    {
        EncodingStyle.SpokenLife => "自然口语 · 日常亲友",
        EncodingStyle.SpokenTech => "自然口语 · 职场技术",
        EncodingStyle.SpokenBro => "自然口语 · 兄弟闲聊",
        EncodingStyle.HanziDot => "纯汉字 · 经典标记",
        EncodingStyle.HanziStealth => "纯汉字 · 极简无前缀",
        EncodingStyle.Mojibake => "乱码风格 · U+FFFD",
        EncodingStyle.TechToken => "技术参数 · tk_ 字符串",
        EncodingStyle.Emoji => "趣味表情 · Emoji",
        _ => "纯汉字 · 经典标记"
    };

    public static string ShortBadge(this EncodingStyle style) => style switch
    {
        EncodingStyle.SpokenLife => "口语·日常",
        EncodingStyle.SpokenTech => "口语·职场",
        EncodingStyle.SpokenBro => "口语·闲聊",
        EncodingStyle.HanziDot => "·汉字",
        EncodingStyle.HanziStealth => "无·",
        EncodingStyle.Mojibake => "乱码",
        EncodingStyle.TechToken => "tk_",
        EncodingStyle.Emoji => "表情",
        _ => "·汉字"
    };

    public static string Subtitle(this EncodingStyle style) => style switch
    {
        EncodingStyle.SpokenLife => "日常生活口语 · 自动识别",
        EncodingStyle.SpokenTech => "办公技术口语 · 自动识别",
        EncodingStyle.SpokenBro => "朋友闲聊口语 · 自动识别",
        EncodingStyle.HanziDot => "带「·」汉字 · 自动识别",
        EncodingStyle.HanziStealth => "无「·」纯汉字 · 自动识别",
        EncodingStyle.Mojibake => "GBK 错码风格 · 自动识别",
        EncodingStyle.TechToken => "tk_ 参数串 · 双击全选",
        EncodingStyle.Emoji => "日常 Emoji 串 · 自动识别",
        _ => "带「·」汉字 · 自动识别"
    };
}

[JsonConverter(typeof(PassphraseProfileJsonConverter))]
public sealed class PassphraseProfile : IEquatable<PassphraseProfile>
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Passphrase { get; set; } = "";
    public EncodingStyle EncodingStyle { get; set; } = EncodingStyle.HanziDot;

    [JsonIgnore]
    public bool HideDotPrefix
    {
        get => EncodingStyle == EncodingStyle.HanziStealth;
        set => EncodingStyle = value ? EncodingStyle.HanziStealth : EncodingStyle.HanziDot;
    }

    public PassphraseProfile()
    {
        Id = Guid.NewGuid();
    }

    public PassphraseProfile(Guid id, string name, string passphrase, EncodingStyle encodingStyle)
    {
        Id = id;
        Name = name;
        Passphrase = passphrase;
        EncodingStyle = encodingStyle;
    }

    public PassphraseProfile(Guid id, string name, string passphrase, bool hideDotPrefix = false)
    {
        Id = id;
        Name = name;
        Passphrase = passphrase;
        EncodingStyle = hideDotPrefix ? EncodingStyle.HanziStealth : EncodingStyle.HanziDot;
    }

    [JsonIgnore]
    public bool IsPublicDefault =>
        string.IsNullOrEmpty(Passphrase) || Passphrase == SaltedCrypto.DefaultPassphrase;

    [JsonIgnore]
    public bool HasHighEntropyKeyFormat =>
        Passphrase.StartsWith("wsp-", StringComparison.Ordinal) && Passphrase.Length >= 31;

    public static PassphraseProfile MakeDefault() => new(
        Guid.NewGuid(),
        "默认通用",
        SaltedCrypto.DefaultPassphrase,
        EncodingStyle.HanziDot);

    public PassphraseProfile Clone() => new(Id, Name, Passphrase, EncodingStyle);

    /// <summary>
    /// Generates an unbiased 140-bit CSPRNG key in 32-char Crockford Base32
    /// (<c>wsp-XXXXXXX-XXXXXXX-XXXXXXX-XXXXXXX</c>).
    /// </summary>
    public static string GenerateHighEntropyKey()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 32 unambiguous chars (5 bits/char)
        const int charCount = 28; // 28 * 5 = 140 bits
        Span<byte> randomBytes = stackalloc byte[charCount];
        RandomNumberGenerator.Fill(randomBytes);

        var sb = new StringBuilder(charCount + 7);
        sb.Append("wsp-");
        for (int i = 0; i < charCount; i++)
        {
            if (i > 0 && i % 7 == 0)
            {
                sb.Append('-');
            }
            sb.Append(alphabet[randomBytes[i] & 0x1F]);
        }
        CryptographicOperations.ZeroMemory(randomBytes);
        return sb.ToString();
    }

    public bool Equals(PassphraseProfile? other) =>
        other is not null &&
        Id == other.Id &&
        Name == other.Name &&
        Passphrase == other.Passphrase &&
        EncodingStyle == other.EncodingStyle;

    public override bool Equals(object? obj) => obj is PassphraseProfile other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Id, Name, Passphrase, EncodingStyle);
}

public sealed class PassphraseProfileJsonConverter : JsonConverter<PassphraseProfile>
{
    public override PassphraseProfile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected object for PassphraseProfile");
        }

        Guid id = Guid.NewGuid();
        string name = "";
        string passphrase = "";
        string? rawStyle = null;
        bool legacyHideDot = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            string prop = reader.GetString() ?? "";
            if (!reader.Read()) break;

            switch (prop)
            {
                case "id":
                    if (reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out Guid parsedId))
                    {
                        id = parsedId;
                    }
                    break;
                case "name":
                    name = reader.GetString() ?? "";
                    break;
                case "passphrase":
                    passphrase = reader.GetString() ?? "";
                    break;
                case "encodingStyle":
                    rawStyle = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    break;
                case "hideDotPrefix":
                    legacyHideDot = reader.TokenType == JsonTokenType.True;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        EncodingStyle resolved = EncodingStyleExtensions.FromWireString(rawStyle, fallbackHideDot: legacyHideDot);
        return new PassphraseProfile(id, name, passphrase, resolved);
    }

    public override void Write(Utf8JsonWriter writer, PassphraseProfile value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("id", value.Id);
        writer.WriteString("name", value.Name);
        writer.WriteString("passphrase", value.Passphrase);
        writer.WriteString("encodingStyle", value.EncodingStyle.ToWireString());
        writer.WriteBoolean("hideDotPrefix", value.HideDotPrefix);
        writer.WriteEndObject();
    }
}
