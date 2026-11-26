using System.Globalization;
using System.Text.RegularExpressions;
using FinDoc.Core.Metrics;
using FinDoc.Core.Prompting;

namespace FinDoc.Core.Answers;

/// <summary>
/// The checks a parsed <see cref="ModelAnswer"/> must pass (C18 spec). A valid JSON object proves the shape, not the
/// truth: these check the content against what was actually sent to the model.
/// </summary>
public static partial class AnswerChecks
{
    /// <summary>
    /// Every check the answer fails, worded for the model: the list goes into the retry message as the reason.
    /// Empty = the answer passes.
    /// </summary>
    /// <param name="labelsSent">The chunk labels in the prompt plus the citation of every tool result that found a value.</param>
    /// <param name="toolValues">What get_financial_metric returned during the first call (found or not).</param>
    public static List<string> Find(ModelAnswer? answer, IReadOnlySet<string> labelsSent, IReadOnlyList<MetricResult> toolValues)
    {
        // Claude's addition: an object with no answer text passes JSON parsing (the schema only says "a string").
        if (answer is null || string.IsNullOrWhiteSpace(answer.Answer))
            return ["The \"answer\" field is empty."];

        var problems = new List<string>();

        // 1. Citations only from the labels sent (C12/C13 rule, now on the citations array).
        var citations = answer.Citations ?? [];
        foreach (var citation in citations)
        {
            var label = CitationPrompt.FindCitations(citation).FirstOrDefault();
            if (label is null)
                problems.Add($"\"{citation}\" in \"citations\" is not a source label.");
            else if (!labelsSent.Contains(label))
                problems.Add($"{label} was not one of the sources sent.");
        }

        // 2. A refusal cites nothing. "Contains", not "equals": an answer that refuses and then answers anyway
        //    (C12's run 1) fails here too.
        var refuses = answer.Answer.Contains(CitationPrompt.Refusal, StringComparison.OrdinalIgnoreCase);
        if (refuses && citations.Count > 0)
            problems.Add($"A refusal (\"{CitationPrompt.Refusal}\") must have an empty \"citations\" list.");

        // 3. An answer cites at least one source: an uncited answer's facts came from nowhere we sent.
        if (!refuses && citations.Count == 0)
            problems.Add($"The answer cites no source. Cite the labels it comes from, or answer exactly \"{CitationPrompt.Refusal}\".");

        // 4. The tool found a value → the answer quotes that number (C17: the tool's number wins). Otherwise why call it?
        foreach (var tool in toolValues.Where(r => r is { Found: true, Value: not null }))
        {
            if (!ContainsNumber(answer.Answer, tool.Value!.Value))
                problems.Add($"get_financial_metric returned {Format(tool.Value.Value)} {tool.Unit} for {tool.Company} " +
                             $"{tool.Metric}, fiscal {tool.FiscalYear}. The answer must quote that number exactly.");
        }

        return problems;
    }

    /// <summary>The citations array as exact labels (a tolerant spelling such as <c>[sources-x]-[Item 8]</c> is rewritten), no repeats.</summary>
    public static List<string> Labels(ModelAnswer answer) =>
        (answer.Citations ?? []).SelectMany(CitationPrompt.FindCitations).Distinct().ToList();

    /// <summary>132175 → "132175", 41.01 → "41.01": no thousands separator, no trailing zeros.</summary>
    public static string Format(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    /// <summary>
    /// True when the answer has this exact number, with or without thousands separators ("132,175" and "132175" both
    /// count). "132.2 billion" doesn't: the rule is to quote the tool's value, not convert it (C17, G38).
    /// Digits right before or after don't count either, so 13217 isn't found inside 132175.
    /// </summary>
    internal static bool ContainsNumber(string text, decimal value)
    {
        var withoutSeparators = ThousandsSeparator().Replace(text, "");
        return Regex.IsMatch(withoutSeparators, $@"(?<![\d.]){Regex.Escape(Format(value))}(?![\d]|\.\d)");
    }

    // A comma between a digit and exactly three digits: "132,175" → "132175". A sentence comma ("2026, Apple") stays.
    [GeneratedRegex(@"(?<=\d),(?=\d{3}(?!\d))")]
    private static partial Regex ThousandsSeparator();
}
