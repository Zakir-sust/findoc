using FinDoc.Core.Metrics;
using FinDoc.Core.Prompting;

namespace FinDoc.Core.Answers;

/// <summary>
/// What the model must return in the JSON call (C18 spec). The JSON schema sent to the model is generated from this
/// type. No confidence field: the code computes it (<see cref="AnswerConfidence"/>), the model never rates itself.
/// </summary>
/// <param name="Answer">The answer with its citations in the text, or exactly "Not in Source".</param>
/// <param name="Citations">Every label the answer cites, e.g. <c>sources-[apple-fy2026]-[Item 8]</c>.</param>
public sealed record ModelAnswer(string Answer, List<string> Citations);

/// <summary>What <c>POST /chat/json</c> returns.</summary>
/// <param name="Citations">The labels cited, each one a label that was sent (checked).</param>
/// <param name="Confidence">0–1, computed by <see cref="AnswerConfidence.Compute"/>.</param>
/// <param name="Fallback">True when every attempt failed the checks and the code built this answer itself.</param>
public sealed record StructuredAnswer(string Answer, IReadOnlyList<string> Citations, double Confidence, bool Fallback)
{
    /// <summary>
    /// The safe fallback after the last retry fails: an answer the code builds, never the model's text (that text
    /// just failed the checks, so it's the one answer known to be wrong).
    /// <list type="bullet">
    /// <item>The tool found a value: quote it from the checked table with its citation.</item>
    /// <item>Otherwise: "Not in Source", no citations, confidence 0.</item>
    /// </list>
    /// </summary>
    public static StructuredAnswer FallbackFrom(IReadOnlyList<MetricResult> toolValues, double topRetrievalScore)
    {
        var found = toolValues.Where(r => r is { Found: true, Value: not null, Citation: not null }).ToList();
        if (found.Count == 0)
            return new StructuredAnswer(CitationPrompt.Refusal, [], 0, Fallback: true);

        var answer = string.Join("\n", found.Select(r =>
            $"{r.Company} {r.Metric}, fiscal {r.FiscalYear}: {AnswerChecks.Format(r.Value!.Value)} {r.Unit} {r.Citation}"));
        var citations = found.Select(r => r.Citation!).Distinct().ToList();
        var confidence = AnswerConfidence.Compute(topRetrievalScore, citations.Count, quotesTool: true, firstTry: false);

        return new StructuredAnswer(answer, citations, confidence, Fallback: true);
    }
}
