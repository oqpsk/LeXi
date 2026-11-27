namespace Lexi.Core;

public sealed record QuickMeaning(string Text, string Label, bool Core = false, bool Provisional = false, bool DictionaryExcerpt = false);

// Select existing completed definitions. Domain/display order is not evidence
// of centrality. Legacy/offline excerpts remain available but are labeled as such.
// Until any model completes, a streamed sense the model has finished and marked as the core
// meaning previews the overview; it is labeled provisional and replaced by completed answers.
public static class QuickRead
{
    public static string ValidGloss(string? value) => value is { Length: > 0 and <= 32 } &&
        Queries.HasChinese(value) && !value.Any(char.IsControl) ? value.Trim() : "";
    public static string? ValidEnglishTerm(string? value)
    {
        if (value is not { Length: > 0 and <= 120 } || !value.Any(char.IsAsciiLetter) ||
            Queries.HasChinese(value) || value.Any(char.IsControl) || value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 12)
            return null;
        return value.Trim();
    }
    public static string EnglishDefinition(AiSense sense)
    {
        var term = sense.EnglishTerm;
        if (string.IsNullOrEmpty(term) || string.Equals(term, sense.English.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
            return sense.English;
        return term + " — " + sense.English;
    }
    public static string LocalEnglishExcerpt(LocalHit hit)
    {
        var english = hit.Entry.English?.Trim() ?? "";
        var excerpt = Excerpt(english);
        // Long CEDICT entries delimit complete translations with semicolons.
        return excerpt.Length > 0 ? excerpt : Excerpt(english.Split([';', '\n'], 2)[0]);
    }
    public static string Excerpt(string value)
    {
        value = value.Trim();
        if (value.Length <= 60) return value.TrimEnd('。', '.', '；', ';');
        var sentence = value.Split(['。', '\n'], 2)[0].Trim();
        return sentence.Length <= 60 ? sentence : "";
    }
    // Render only a supplied equivalent; never guess a translation from word parts.
    public static string ChineseDefinition(AiSense sense)
    {
        var term = ValidGloss(sense.ChineseTerm);
        return term.Length == 0 || sense.Chinese.TrimStart().StartsWith(term, StringComparison.Ordinal) ?
            sense.Chinese : term + "；" + sense.Chinese;
    }
    public static string SummaryText(AiSense sense, string alternateTerm = "")
    {
        var term = ValidGloss(sense.ChineseTerm);
        if (term.Length == 0) term = ValidGloss(alternateTerm);
        var text = ValidGloss(sense.Gloss);
        if (text.Length == 0) text = Excerpt(sense.Chinese);
        if (term.Length == 0) return text;
        if (text.Length == 0) return term;
        var combined = text.StartsWith(term, StringComparison.Ordinal) ? text : term + "：" + text;
        // Keep the name instead of clipping an explanation mid-clause.
        return combined.Length <= 32 ? combined : term;
    }
    private static string Label(AiSense sense)
    { var label = LexicalLabels.Usage(sense.Register); return label.Length > 0 ? label : LexicalLabels.PartOfSpeech(sense.PartOfSpeech); }
    // lead: the model whose completed answer first gave the overview. Until the judge ranks meanings
    // across models, each model marks its own core meaning, often the same meaning in other words;
    // only the lead's are shown, so a second model finishing never lists a near-duplicate beside it.
    public static QuickMeaning[] Create(SenseGroup[] groups, SpecialistReference[] uncovered, LocalHit[] local, LookupModel? lead = null, bool chineseQuery = false)
    {
        var complete = groups.Where(g => g.Variants.Any(v => !v.Provisional)).ToArray();
        var assessed = complete.Any(g => g.OverviewAssessed);
        bool Led(SenseGroup g) => g.Variants.Any(v => !v.Provisional && v.Model == lead);
        if (!assessed && lead != null && complete.Any(Led)) complete = complete.Where(Led).ToArray();
        var selected = assessed
            ? complete.Where(g => g.OverviewRank != null).OrderBy(g => g.OverviewRank).ToArray()
            : complete.Where(g => g.Variants.Any(v => !v.Provisional && v.Sense.CoreMeaning == true)).ToArray();
        if (!assessed && selected.Length == 0 && complete.Length == 1 && uncovered.Length == 0 &&
            complete[0].Variants.All(v => v.Sense.CoreMeaning == null)) selected = complete;
        var core = selected.Length > 0;
        var choices = new List<QuickMeaning>();
        var overview = core ? selected : complete;
        if (chineseQuery)
        {
            var translations = overview.Select(g => g.Variants
                    .Where(v => !v.Provisional && !string.IsNullOrEmpty(v.Sense.EnglishTerm))
                    .OrderByDescending(v => !assessed && v.Model == lead).FirstOrDefault())
                .OfType<SenseCandidate>().Select(v => new QuickMeaning(v.Sense.EnglishTerm!, Label(v.Sense), core))
                .DistinctBy(m => m.Text, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (translations.Length > 0) return translations;
            var recorded = local.Where(h => h.Dictionary.AllowAiEvidence)
                .Select(h => new QuickMeaning(LocalEnglishExcerpt(h), h.Dictionary.Name, DictionaryExcerpt: true))
                .Where(m => m.Text.Length > 0).DistinctBy(m => m.Text).Take(2).ToArray();
            if (recorded.Length > 0) return recorded;
        }
        foreach (var group in overview)
        {
            var candidate = group.Variants.FirstOrDefault(v => !v.Provisional && !assessed && v.Model == lead) ?? group.Variants.First(v => !v.Provisional);
            var sense = candidate.Sense;
            var alternateTerm = group.Variants.Where(v => !v.Provisional).Select(v => ValidGloss(v.Sense.ChineseTerm)).FirstOrDefault(t => t.Length > 0) ?? "";
            choices.Add(new(SummaryText(sense, alternateTerm), Label(sense), core));
        }
        // Do not pad a deliberately short core summary with unrelated meanings.
        if (!core)
            choices.InsertRange(0, uncovered.Select(b => new QuickMeaning(Excerpt(b.Chinese), LexicalLabels.Usage(b.Domain))));
        if (choices.All(c => c.Text.Length == 0) && !core)
            choices.AddRange(local.Where(h => h.Dictionary.AllowAiEvidence).Select(h =>
                new QuickMeaning(Excerpt(h.Entry.Chinese), h.Dictionary.Name)));
        if (complete.Length == 0 && choices.All(c => c.Text.Length == 0))
            choices.AddRange(groups.Select(g => g.Variants.FirstOrDefault(v => v.Provisional && v.Sense.CoreMeaning == true))
                .OfType<SenseCandidate>().Select(v => new QuickMeaning((chineseQuery ? v.Sense.EnglishTerm : null) ?? SummaryText(v.Sense), Label(v.Sense), true, true)));
        return choices.Where(c => c.Text.Length > 0).DistinctBy(c => c.Text).Take(2).ToArray();
    }
}
