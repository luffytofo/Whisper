using System.Text;

namespace Whisper.Core;

public enum MessageSegmentKind
{
    Mention,
    Newline,
    Text
}

public readonly record struct MessageSegment(MessageSegmentKind Kind, string Content);

/// <summary>
/// Tokenizes WeChat text into preserved <c>@mention</c> tokens, line breaks, and regular text segments.
/// Operates over Unicode scalar (<see cref="Rune"/>) arrays to avoid splitting surrogate-pair Emojis.
/// </summary>
public static class MentionSegmenter
{
    public const int WeChatMentionSpaceCodePoint = 0x2005;
    public const string WeChatMentionSpaceString = "\u2005";

    private static readonly HashSet<int> DotPrefixes = new()
    {
        0x00B7, // ·
        0x30FB, // ・
        0x2022, // •
        0x2219, // ∙
        0x22C5  // ⋅
    };

    private static readonly HashSet<int> ManualStopPunctuation = new()
    {
        '，', '。', '！', '？', '、', '：', '；', '“', '”', '‘', '’',
        ',', '!', '?', ':', ';', '"', '\''
    };

    public static List<MessageSegment> Segment(string input)
    {
        var result = new List<MessageSegment>();
        if (string.IsNullOrEmpty(input)) return result;

        var runes = new List<Rune>(input.Length);
        foreach (Rune r in input.EnumerateRunes())
        {
            runes.Add(r);
        }

        int n = runes.Count;
        var textBuffer = new StringBuilder();
        int i = 0;

        void FlushText()
        {
            if (textBuffer.Length > 0)
            {
                result.Add(new MessageSegment(MessageSegmentKind.Text, textBuffer.ToString()));
                textBuffer.Clear();
            }
        }

        while (i < n)
        {
            Rune ch = runes[i];

            if (ch.Value == '\r' || ch.Value == '\n')
            {
                FlushText();
                if (ch.Value == '\r' && i + 1 < n && runes[i + 1].Value == '\n')
                {
                    result.Add(new MessageSegment(MessageSegmentKind.Newline, "\r\n"));
                    i += 2;
                }
                else
                {
                    result.Add(new MessageSegment(MessageSegmentKind.Newline, ch.ToString()));
                    i += 1;
                }
                continue;
            }

            if (ch.Value == '@')
            {
                // Tier 1: Native WeChat mention terminated by U+2005
                int? wechatEnd = MatchWeChatNativeMention(runes, i);
                if (wechatEnd.HasValue && !IsLikelyEmailAt(runes, i, wechatEnd.Value - 1))
                {
                    FlushText();
                    result.Add(new MessageSegment(MessageSegmentKind.Mention, JoinRunes(runes, i, wechatEnd.Value)));
                    i = wechatEnd.Value;
                    continue;
                }

                // Tier 2: Manually typed @Nickname
                int? manualEnd = MatchManualMention(runes, i);
                if (manualEnd.HasValue)
                {
                    FlushText();
                    result.Add(new MessageSegment(MessageSegmentKind.Mention, JoinRunes(runes, i, manualEnd.Value)));
                    i = manualEnd.Value;
                    continue;
                }
            }

            textBuffer.Append(ch.ToString());
            i += 1;
        }

        FlushText();
        return result;
    }

    public static string DisplayStringForMention(string rawMention) =>
        rawMention.Replace(WeChatMentionSpaceString, " ", StringComparison.Ordinal);

    private static string JoinRunes(List<Rune> runes, int start, int endExclusive)
    {
        var sb = new StringBuilder(endExclusive - start);
        for (int k = start; k < endExclusive; k++)
        {
            sb.Append(runes[k].ToString());
        }
        return sb.ToString();
    }

    private static int? MatchWeChatNativeMention(List<Rune> runes, int atIdx)
    {
        int maxEnd = Math.Min(runes.Count, atIdx + 66);
        int j = atIdx + 1;
        while (j < maxEnd)
        {
            int v = runes[j].Value;
            if (v == WeChatMentionSpaceCodePoint)
            {
                return (j > atIdx + 1) ? (j + 1) : null;
            }
            if (v == '@' || v == '\n' || v == '\r')
            {
                return null;
            }
            j += 1;
        }
        return null;
    }

    private static int? MatchManualMention(List<Rune> runes, int atIdx)
    {
        if (atIdx > 0 && IsAsciiEmailLocalRune(runes[atIdx - 1]))
            return null;
        if (atIdx + 1 >= runes.Count || !IsValidManualNicknameStart(runes[atIdx + 1]))
            return null;

        int maxEnd = Math.Min(runes.Count, atIdx + 34);
        int j = atIdx + 1;
        while (j < maxEnd)
        {
            Rune ch = runes[j];
            if (Rune.IsWhiteSpace(ch) || ch.Value == '\n' || ch.Value == '\r' || ch.Value == '@' || ManualStopPunctuation.Contains(ch.Value))
                break;
            if (DotPrefixes.Contains(ch.Value) && HasMinimumCipherHanzi(runes, j))
                break;
            if (ch.Value == DisguiseCodec.MojibakeLeadCodePoint
                && j + 1 < runes.Count
                && runes[j + 1].Value == DisguiseCodec.ReplacementCodePoint)
                break;
            if (DisguiseCodec.IsEmojiTableCodePoint(ch.Value) && HasMinimumCipherEmojis(runes, j))
                break;
            j += 1;
        }

        if (j <= atIdx + 1) return null;

        if (j < runes.Count)
        {
            int next = runes[j].Value;
            if (next == ' ' || next == 0x00A0 || next == WeChatMentionSpaceCodePoint)
            {
                j += 1;
            }
        }
        return j;
    }

    private static bool IsValidManualNicknameStart(Rune ch)
    {
        if (Rune.IsLetter(ch) || Rune.IsNumber(ch) || ch.Value == '_')
            return true;
        int v = ch.Value;
        return (v >= 0x1F300 && v <= 0x1FAFF) || (v >= 0x2600 && v <= 0x27BF);
    }

    private static bool HasMinimumCipherHanzi(List<Rune> runes, int dotIdx)
    {
        int needed = HanziCodec.MinimumHanziCount;
        if (dotIdx + needed >= runes.Count) return false;
        for (int k = 1; k <= needed; k++)
        {
            int v = runes[dotIdx + k].Value;
            if (v < 0x4E00 || v > 0x9FA5)
                return false;
        }
        return true;
    }

    private static bool HasMinimumCipherEmojis(List<Rune> runes, int startIdx)
    {
        const int needed = 36;
        if (startIdx + needed > runes.Count) return false;
        for (int k = 0; k < needed; k++)
        {
            if (!DisguiseCodec.IsEmojiTableCodePoint(runes[startIdx + k].Value))
                return false;
        }
        return true;
    }

    private static bool IsAsciiEmailLocalRune(Rune r)
    {
        int v = r.Value;
        return (v >= 0x30 && v <= 0x39)
            || (v >= 0x41 && v <= 0x5A)
            || (v >= 0x61 && v <= 0x7A)
            || v == '.' || v == '_' || v == '%' || v == '+' || v == '-';
    }

    private static bool IsLikelyEmailAt(List<Rune> runes, int atIndex, int mentionEndExclusive)
    {
        if (atIndex <= 0 || !IsAsciiEmailLocalRune(runes[atIndex - 1]))
            return false;
        bool hasDot = false;
        for (int k = atIndex + 1; k < mentionEndExclusive; k++)
        {
            if (runes[k].Value == '.') hasDot = true;
            if (!IsAsciiEmailLocalRune(runes[k])) return false;
        }
        return hasDot;
    }
}
