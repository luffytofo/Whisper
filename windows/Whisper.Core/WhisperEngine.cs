using System.Text;

namespace Whisper.Core;

public enum SmartTransformKind
{
    Encrypted,
    Decrypted,
    Error
}

public sealed record SmartTransformResult(SmartTransformKind Kind, string Value);

public sealed record MatchedDecryption(string Plaintext, PassphraseProfile Profile);

public enum MultiProfileAnalysisKind
{
    Decrypted,
    NeedsEncryption,
    Error
}

public sealed class MultiProfileAnalysis
{
    public MultiProfileAnalysisKind Kind { get; }
    public MatchedDecryption? Match { get; }
    public string? TextOrError { get; }

    private MultiProfileAnalysis(MultiProfileAnalysisKind kind, MatchedDecryption? match, string? textOrError)
    {
        Kind = kind;
        Match = match;
        TextOrError = textOrError;
    }

    public static MultiProfileAnalysis Decrypted(MatchedDecryption match) =>
        new(MultiProfileAnalysisKind.Decrypted, match, null);

    public static MultiProfileAnalysis NeedsEncryption(string plaintext) =>
        new(MultiProfileAnalysisKind.NeedsEncryption, null, plaintext);

    public static MultiProfileAnalysis Error(string message) =>
        new(MultiProfileAnalysisKind.Error, null, message);
}

/// <summary>
/// High-level facade coordinating Whisper Protocol v1 (<c>ChaCha20-Poly1305</c> + <c>Argon2id</c> + <c>HKDF-SHA256</c>),
/// <c>·</c>/stealth 4096-Hanzi obfuscation, and WeChat <c>@mention</c> preservation on both send and receive.
/// </summary>
public sealed class WhisperEngine
{
    private readonly SaltedCrypto _crypto = new();

    public void Prewarm(IEnumerable<PassphraseProfile> profiles)
    {
        SpokenStegoCodec.Prewarm();
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (PassphraseProfile p in profiles)
        {
            distinct.Add(string.IsNullOrEmpty(p.Passphrase) ? SaltedCrypto.DefaultPassphrase : p.Passphrase);
        }
        _crypto.PrewarmPassphrases(distinct);
    }

    public string Encrypt(string plaintext, PassphraseProfile profile) =>
        Encrypt(plaintext, profile.Passphrase, profile.EncodingStyle);

    public string Encrypt(
        string plaintext,
        string passphrase = SaltedCrypto.DefaultPassphrase,
        bool hideDotPrefix = false) =>
        Encrypt(plaintext, passphrase, hideDotPrefix ? EncodingStyle.HanziStealth : EncodingStyle.HanziDot);

    public string Encrypt(
        string plaintext,
        string passphrase,
        EncodingStyle style)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);

        var segments = MentionSegmenter.Segment(plaintext);
        var outSb = new StringBuilder();
        int encryptedChunks = 0;

        foreach (MessageSegment seg in segments)
        {
            switch (seg.Kind)
            {
                case MessageSegmentKind.Mention:
                case MessageSegmentKind.Newline:
                    outSb.Append(seg.Content);
                    break;
                case MessageSegmentKind.Text:
                    var (leadWs, core, trailWs) = SplitOuterWhitespace(seg.Content);
                    if (core.Length == 0)
                    {
                        outSb.Append(seg.Content);
                    }
                    else if (style.IsSpokenStyle())
                    {
                        outSb.Append(leadWs);
                        outSb.Append(SpokenStegoCodec.EncryptSpoken(core, passphrase, style, _crypto));
                        outSb.Append(trailWs);
                        encryptedChunks++;
                    }
                    else
                    {
                        SaltedBitStream stream = _crypto.EncryptToBitStream(core, passphrase);
                        outSb.Append(leadWs);
                        outSb.Append(DisguiseCodec.Encode(stream, style));
                        outSb.Append(trailWs);
                        encryptedChunks++;
                    }
                    break;
            }
        }

        if (encryptedChunks == 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.EmptyInput);

        return outSb.ToString();
    }

    public string Decrypt(string disguisedText, string passphrase = SaltedCrypto.DefaultPassphrase)
    {
        SmartTransformResult result = SmartAnalyzeAndTransform(
            disguisedText,
            passphrase,
            EncodingStyle.HanziDot,
            allowEncryptPlaintext: false);

        if (result.Kind == SmartTransformKind.Decrypted)
            return result.Value;

        var segments = MentionSegmenter.Segment(disguisedText);
        foreach (MessageSegment seg in segments)
        {
            if (seg.Kind != MessageSegmentKind.Text) continue;
            var (_, core, _) = SplitOuterWhitespace(seg.Content);
            if (core.Length == 0) continue;

            DisguiseAnalysis analysis = DisguiseCodec.Analyze(core);
            switch (analysis.Kind)
            {
                case DisguiseAnalysisKind.ExplicitCiphertext:
                case DisguiseAnalysisKind.ImplicitCandidate:
                    _ = _crypto.DecryptFromBitStream(analysis.Stream!, passphrase);
                    break;
                case DisguiseAnalysisKind.ExplicitInvalid:
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);
                case DisguiseAnalysisKind.NotCiphertext:
                    foreach (var cand in SpokenStegoCodec.ExtractCandidatePackets(core))
                    {
                        _ = SpokenStegoCodec.DecryptPacket(cand, passphrase, _crypto);
                    }
                    break;
            }
        }
        throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
    }

    public SmartTransformResult SmartTransform(
        string selectedText,
        string passphrase = SaltedCrypto.DefaultPassphrase,
        bool hideDotPrefix = false) =>
        SmartAnalyzeAndTransform(
            selectedText,
            passphrase,
            hideDotPrefix ? EncodingStyle.HanziStealth : EncodingStyle.HanziDot,
            allowEncryptPlaintext: true);

    public SmartTransformResult SmartTransform(
        string selectedText,
        string passphrase,
        EncodingStyle style) =>
        SmartAnalyzeAndTransform(selectedText, passphrase, style, allowEncryptPlaintext: true);

    public MultiProfileAnalysis AnalyzeForMultiProfile(
        string selectedText,
        IReadOnlyList<PassphraseProfile> profiles,
        Guid? preferredProfileId = null)
    {
        if (string.IsNullOrWhiteSpace(selectedText))
            return MultiProfileAnalysis.Error("请先选中一段文字，再按快捷键");

        var activeProfiles = profiles.Count == 0
            ? new List<PassphraseProfile> { PassphraseProfile.MakeDefault() }
            : new List<PassphraseProfile>(profiles);

        List<PassphraseProfile> orderedProfiles;
        if (preferredProfileId.HasValue)
        {
            int prefIdx = activeProfiles.FindIndex(p => p.Id == preferredProfileId.Value);
            if (prefIdx >= 0)
            {
                orderedProfiles = new List<PassphraseProfile>(activeProfiles.Count) { activeProfiles[prefIdx] };
                for (int i = 0; i < activeProfiles.Count; i++)
                {
                    if (i != prefIdx) orderedProfiles.Add(activeProfiles[i]);
                }
            }
            else
            {
                orderedProfiles = activeProfiles;
            }
        }
        else
        {
            orderedProfiles = activeProfiles;
        }

        var segments = MentionSegmenter.Segment(selectedText);
        var evaluated = new List<EvaluatedToken>(segments.Count);

        int decryptedCount = 0;
        int plaintextCount = 0;
        int mentionCount = 0;
        PassphraseProfile? firstMatchedProfile = null;

        foreach (MessageSegment seg in segments)
        {
            switch (seg.Kind)
            {
                case MessageSegmentKind.Mention:
                    mentionCount++;
                    evaluated.Add(new EvaluatedToken(TokenKind.Mention, seg.Content, "", ""));
                    break;
                case MessageSegmentKind.Newline:
                    evaluated.Add(new EvaluatedToken(TokenKind.Newline, seg.Content, "", ""));
                    break;
                case MessageSegmentKind.Text:
                    var (leadWs, core, trailWs) = SplitOuterWhitespace(seg.Content);
                    if (core.Length == 0)
                    {
                        evaluated.Add(new EvaluatedToken(TokenKind.Whitespace, seg.Content, "", ""));
                        break;
                    }

                    DisguiseAnalysis analysis = DisguiseCodec.Analyze(core);
                    switch (analysis.Kind)
                    {
                        case DisguiseAnalysisKind.ExplicitCiphertext:
                        {
                            SaltedBitStream stream = analysis.Stream!;
                            string? matchedPlain = null;
                            PassphraseProfile? matchedProfile = null;
                            foreach (PassphraseProfile profile in orderedProfiles)
                            {
                                try
                                {
                                    matchedPlain = _crypto.DecryptFromBitStream(stream, profile.Passphrase);
                                    matchedProfile = profile;
                                    break;
                                }
                                catch
                                {
                                    // Try next profile
                                }
                            }

                            if (matchedPlain is not null && matchedProfile is not null)
                            {
                                firstMatchedProfile ??= matchedProfile;
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, matchedPlain, trailWs));
                            }
                            else
                            {
                                return MultiProfileAnalysis.Error("所有已保存的口令均不匹配，或末尾有漏选字");
                            }
                            break;
                        }
                        case DisguiseAnalysisKind.ExplicitInvalid:
                            return MultiProfileAnalysis.Error(analysis.ErrorReason!);

                        case DisguiseAnalysisKind.ImplicitCandidate:
                        {
                            SaltedBitStream stream = analysis.Stream!;
                            string? matchedPlain = null;
                            PassphraseProfile? matchedProfile = null;
                            foreach (PassphraseProfile profile in orderedProfiles)
                            {
                                try
                                {
                                    matchedPlain = _crypto.DecryptFromBitStream(stream, profile.Passphrase);
                                    matchedProfile = profile;
                                    break;
                                }
                                catch
                                {
                                    // Try next profile
                                }
                            }

                            if (matchedPlain is not null && matchedProfile is not null)
                            {
                                firstMatchedProfile ??= matchedProfile;
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, matchedPlain, trailWs));
                            }
                            else if (TryDecryptSpokenMulti(core, orderedProfiles) is { } spokenHit)
                            {
                                firstMatchedProfile ??= spokenHit.Profile;
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, spokenHit.Plaintext, trailWs));
                            }
                            else
                            {
                                plaintextCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Plaintext, leadWs, core, trailWs));
                            }
                            break;
                        }
                        case DisguiseAnalysisKind.NotCiphertext:
                            if (TryDecryptSpokenMulti(core, orderedProfiles) is { } spokenMatch)
                            {
                                firstMatchedProfile ??= spokenMatch.Profile;
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, spokenMatch.Plaintext, trailWs));
                            }
                            else
                            {
                                plaintextCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Plaintext, leadWs, core, trailWs));
                            }
                            break;
                    }
                    break;
            }
        }

        if (decryptedCount == 0 && plaintextCount == 0)
        {
            return MultiProfileAnalysis.Error(mentionCount > 0
                ? "仅选中了 @提及对象，请同时选中需要加解密的文字"
                : "请先选中一段文字，再按快捷键");
        }

        if (decryptedCount > 0)
        {
            string formatted = AssembleDecryptedDisplay(evaluated);
            return MultiProfileAnalysis.Decrypted(new MatchedDecryption(
                formatted,
                firstMatchedProfile ?? orderedProfiles[0]));
        }

        return MultiProfileAnalysis.NeedsEncryption(selectedText);
    }

    private enum TokenKind { Mention, Newline, Whitespace, Decrypted, Plaintext }
    private readonly record struct EvaluatedToken(TokenKind Kind, string Part1, string Part2, string Part3);

    private SmartTransformResult SmartAnalyzeAndTransform(
        string selectedText,
        string passphrase,
        EncodingStyle style,
        bool allowEncryptPlaintext)
    {
        if (string.IsNullOrWhiteSpace(selectedText))
            return new SmartTransformResult(SmartTransformKind.Error, "请先选中一段文字，再按快捷键");

        var segments = MentionSegmenter.Segment(selectedText);
        var evaluated = new List<EvaluatedToken>(segments.Count);
        int decryptedCount = 0;
        int plaintextCount = 0;
        int mentionCount = 0;

        foreach (MessageSegment seg in segments)
        {
            switch (seg.Kind)
            {
                case MessageSegmentKind.Mention:
                    mentionCount++;
                    evaluated.Add(new EvaluatedToken(TokenKind.Mention, seg.Content, "", ""));
                    break;
                case MessageSegmentKind.Newline:
                    evaluated.Add(new EvaluatedToken(TokenKind.Newline, seg.Content, "", ""));
                    break;
                case MessageSegmentKind.Text:
                    var (leadWs, core, trailWs) = SplitOuterWhitespace(seg.Content);
                    if (core.Length == 0)
                    {
                        evaluated.Add(new EvaluatedToken(TokenKind.Whitespace, seg.Content, "", ""));
                        break;
                    }

                    DisguiseAnalysis analysis = DisguiseCodec.Analyze(core);
                    switch (analysis.Kind)
                    {
                        case DisguiseAnalysisKind.ExplicitCiphertext:
                            try
                            {
                                string plain = _crypto.DecryptFromBitStream(analysis.Stream!, passphrase);
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, plain, trailWs));
                            }
                            catch (WhisperCryptoException ex)
                            {
                                return new SmartTransformResult(SmartTransformKind.Error, ex.Message);
                            }
                            break;

                        case DisguiseAnalysisKind.ExplicitInvalid:
                            return new SmartTransformResult(SmartTransformKind.Error, analysis.ErrorReason!);

                        case DisguiseAnalysisKind.ImplicitCandidate:
                            try
                            {
                                string plain = _crypto.DecryptFromBitStream(analysis.Stream!, passphrase);
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, plain, trailWs));
                            }
                            catch
                            {
                                if (TryDecryptSpokenSingle(core, passphrase, style) is { } spokenPlain)
                                {
                                    decryptedCount++;
                                    evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, spokenPlain, trailWs));
                                }
                                else
                                {
                                    plaintextCount++;
                                    evaluated.Add(new EvaluatedToken(TokenKind.Plaintext, leadWs, core, trailWs));
                                }
                            }
                            break;

                        case DisguiseAnalysisKind.NotCiphertext:
                            if (TryDecryptSpokenSingle(core, passphrase, style) is { } spPlain)
                            {
                                decryptedCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Decrypted, leadWs, spPlain, trailWs));
                            }
                            else
                            {
                                plaintextCount++;
                                evaluated.Add(new EvaluatedToken(TokenKind.Plaintext, leadWs, core, trailWs));
                            }
                            break;
                    }
                    break;
            }
        }

        if (decryptedCount == 0 && plaintextCount == 0)
        {
            return new SmartTransformResult(
                SmartTransformKind.Error,
                mentionCount > 0 ? "仅选中了 @提及对象，请同时选中需要加解密的文字" : "请先选中一段文字，再按快捷键");
        }

        if (decryptedCount > 0)
        {
            return new SmartTransformResult(SmartTransformKind.Decrypted, AssembleDecryptedDisplay(evaluated));
        }

        if (!allowEncryptPlaintext)
        {
            return new SmartTransformResult(
                SmartTransformKind.Error,
                WhisperCryptoException.GetUserMessage(WhisperCryptoErrorCode.InvalidHeader));
        }

        try
        {
            var outSb = new StringBuilder();
            foreach (EvaluatedToken tok in evaluated)
            {
                switch (tok.Kind)
                {
                    case TokenKind.Mention:
                    case TokenKind.Newline:
                    case TokenKind.Whitespace:
                        outSb.Append(tok.Part1);
                        break;
                    case TokenKind.Plaintext:
                        outSb.Append(tok.Part1);
                        if (style.IsSpokenStyle())
                        {
                            outSb.Append(SpokenStegoCodec.EncryptSpoken(tok.Part2, passphrase, style, _crypto));
                        }
                        else
                        {
                            SaltedBitStream stream = _crypto.EncryptToBitStream(tok.Part2, passphrase);
                            outSb.Append(DisguiseCodec.Encode(stream, style));
                        }
                        outSb.Append(tok.Part3);
                        break;
                }
            }
            return new SmartTransformResult(SmartTransformKind.Encrypted, outSb.ToString());
        }
        catch (WhisperCryptoException ex)
        {
            return new SmartTransformResult(SmartTransformKind.Error, ex.Message);
        }
    }

    private static string AssembleDecryptedDisplay(List<EvaluatedToken> tokens)
    {
        int firstIdx = -1;
        int lastIdx = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind is TokenKind.Decrypted or TokenKind.Plaintext)
            {
                if (firstIdx == -1) firstIdx = i;
                lastIdx = i;
            }
        }
        if (firstIdx == -1) return "";

        var sb = new StringBuilder();
        for (int i = firstIdx; i <= lastIdx; i++)
        {
            bool isFirst = i == firstIdx;
            bool isLast = i == lastIdx;
            EvaluatedToken tok = tokens[i];
            switch (tok.Kind)
            {
                case TokenKind.Mention:
                    sb.Append(MentionSegmenter.DisplayStringForMention(tok.Part1));
                    break;
                case TokenKind.Newline:
                case TokenKind.Whitespace:
                    sb.Append(tok.Part1);
                    break;
                case TokenKind.Decrypted:
                case TokenKind.Plaintext:
                    if (!isFirst) sb.Append(tok.Part1);
                    sb.Append(tok.Part2);
                    if (!isLast) sb.Append(tok.Part3);
                    break;
            }
        }
        return sb.ToString();
    }

    private MatchedDecryption? TryDecryptSpokenMulti(string core, IReadOnlyList<PassphraseProfile> orderedProfiles)
    {
        int prefPersona = orderedProfiles.Count > 0 ? orderedProfiles[0].EncodingStyle.PersonaTokenId() : 0;
        var candidates = SpokenStegoCodec.ExtractCandidatePackets(core, prefPersona);
        if (candidates.Count == 0) return null;

        foreach (var cand in candidates)
        {
            foreach (PassphraseProfile profile in orderedProfiles)
            {
                try
                {
                    string plain = SpokenStegoCodec.DecryptPacket(cand, profile.Passphrase, _crypto);
                    return new MatchedDecryption(plain, profile);
                }
                catch
                {
                    // Next profile
                }
            }
        }
        return null;
    }

    private string? TryDecryptSpokenSingle(string core, string passphrase, EncodingStyle preferredStyle)
    {
        var candidates = SpokenStegoCodec.ExtractCandidatePackets(core, preferredStyle.PersonaTokenId());
        foreach (var cand in candidates)
        {
            try
            {
                return SpokenStegoCodec.DecryptPacket(cand, passphrase, _crypto);
            }
            catch
            {
                // Next candidate persona
            }
        }
        return null;
    }

    private static (string Lead, string Core, string Trail) SplitOuterWhitespace(string s)
    {
        var runes = new List<Rune>(s.Length);
        foreach (Rune r in s.EnumerateRunes())
        {
            runes.Add(r);
        }

        int start = 0;
        while (start < runes.Count && (Rune.IsWhiteSpace(runes[start]) || runes[start].Value is '\r' or '\n'))
        {
            start++;
        }
        if (start == runes.Count) return (s, "", "");

        int end = runes.Count - 1;
        while (end >= start && (Rune.IsWhiteSpace(runes[end]) || runes[end].Value is '\r' or '\n'))
        {
            end--;
        }

        static string Slice(List<Rune> list, int from, int count)
        {
            if (count <= 0) return "";
            var sb = new StringBuilder(count);
            for (int k = from; k < from + count; k++) sb.Append(list[k].ToString());
            return sb.ToString();
        }

        return (Slice(runes, 0, start), Slice(runes, start, end - start + 1), Slice(runes, end + 1, runes.Count - (end + 1)));
    }
}
