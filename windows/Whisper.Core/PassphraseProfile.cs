using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Whisper.Core;

public sealed class PassphraseProfile : IEquatable<PassphraseProfile>
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("passphrase")]
    public string Passphrase { get; set; } = "";

    [JsonPropertyName("hideDotPrefix")]
    public bool HideDotPrefix { get; set; }

    public PassphraseProfile()
    {
        Id = Guid.NewGuid();
    }

    public PassphraseProfile(Guid id, string name, string passphrase, bool hideDotPrefix = false)
    {
        Id = id;
        Name = name;
        Passphrase = passphrase;
        HideDotPrefix = hideDotPrefix;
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
        hideDotPrefix: false);

    public PassphraseProfile Clone() => new(Id, Name, Passphrase, HideDotPrefix);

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
        HideDotPrefix == other.HideDotPrefix;

    public override bool Equals(object? obj) => obj is PassphraseProfile other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Id, Name, Passphrase, HideDotPrefix);
}
