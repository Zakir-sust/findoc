using FinDoc.Core.Answers;
using FinDoc.Core.Metrics;

namespace FinDoc.Tests.Answers;

/// <summary>The C18 checks on a parsed answer: pure functions, no model.</summary>
public class AnswerChecksTests
{
    private const string Item8 = "sources-[tesla-fy2025]-[Item 8]";
    private const string Apple8 = "sources-[apple-fy2026]-[Item 8]";
    private static readonly HashSet<string> Sent = [Item8, "sources-[tesla-fy2025]-[Item 7]"];

    private static readonly MetricResult AppleNetIncome =
        new(true, "Apple", "net_income", 2026, 132175m, "USD millions", "apple-fy2026", "Item 8", Apple8);

    [Theory]
    [InlineData($"About 423.7 million shares {Item8}", Item8)]
    [InlineData("About 423.7 million shares [sources-tesla-fy2025]-[Item 8]", "[sources-tesla-fy2025]-[Item 8]")] // gpt-4.1-mini's spelling (C14)
    public void A_cited_answer_passes(string answer, string citation) =>
        Assert.Empty(AnswerChecks.Find(new ModelAnswer(answer, [citation]), Sent, []));

    [Fact]
    public void A_refusal_with_no_citations_passes() =>
        Assert.Empty(AnswerChecks.Find(new ModelAnswer("Not in Source", []), Sent, []));

    [Theory]
    [InlineData("423.7 million", "sources-[tesla-fy2025]-[Item 1A]", "sources-[tesla-fy2025]-[Item 1A] was not one of the sources sent")]
    [InlineData("423.7 million", "Item 8", "\"Item 8\" in \"citations\" is not a source label")]
    [InlineData("Not in Source", Item8, "must have an empty \"citations\" list")]
    [InlineData("Not in Source. But about 423.7 million shares", Item8, "must have an empty \"citations\" list")] // refused, then answered (C12)
    public void A_bad_citation_fails_with_its_reason(string answer, string citation, string reason) =>
        Assert.Contains(AnswerChecks.Find(new ModelAnswer(answer, [citation]), Sent, []), p => p.Contains(reason));

    [Fact]
    public void An_uncited_answer_fails() =>
        Assert.Contains("cites no source", Assert.Single(AnswerChecks.Find(new ModelAnswer("About 423.7 million shares", []), Sent, [])));

    [Fact]
    public void An_empty_answer_fails() =>
        Assert.Equal(new[] { "The \"answer\" field is empty." }, AnswerChecks.Find(new ModelAnswer(" ", [Item8]), Sent, []));

    [Theory]
    [InlineData("Apple's net income was $132,175 million", true)]
    [InlineData("132175 USD millions", true)]
    [InlineData("about $132.2 billion", false)] // converted: the rule is to quote the tool's value (C17)
    [InlineData("1321750 USD millions", false)] // the digits are inside a different number
    [InlineData("Not in Source", false)]        // the tool found it and the model refused anyway (C17's override)
    public void The_tool_value_must_be_quoted(string answer, bool passes)
    {
        var sent = new HashSet<string>(Sent) { Apple8 };
        var citations = answer == "Not in Source" ? new List<string>() : [Apple8];

        var problems = AnswerChecks.Find(new ModelAnswer(answer, citations), sent, [AppleNetIncome]);

        Assert.Equal(passes, problems.Count == 0);
    }

    [Theory]
    [InlineData(0.71, 1, false, true, 0.65)]  // 0.497 + 0.05 + 0 + 0.1
    [InlineData(0.71, 1, false, false, 0.55)] // needed the retry
    [InlineData(0.71, 3, true, true, 0.80)]   // citations capped at 2
    [InlineData(0.0, 0, false, true, 0.10)]   // nothing retrieved, a first-try refusal
    public void Confidence_is_70_percent_retrieval(double top, int citations, bool tool, bool firstTry, double expected) =>
        Assert.Equal(expected, AnswerConfidence.Compute(top, citations, tool, firstTry));

    [Fact]
    public void The_fallback_quotes_the_tool_value_or_refuses()
    {
        var fromTool = StructuredAnswer.FallbackFrom([AppleNetIncome], topRetrievalScore: 0.71);
        Assert.Equal($"Apple net_income, fiscal 2026: 132175 USD millions {Apple8}", fromTool.Answer);
        Assert.Equal(new[] { Apple8 }, fromTool.Citations);
        Assert.True(fromTool.Fallback);

        var refusal = StructuredAnswer.FallbackFrom([], topRetrievalScore: 0.71);
        Assert.Equal(("Not in Source", 0, 0.0, true), (refusal.Answer, refusal.Citations.Count, refusal.Confidence, refusal.Fallback));
    }
}
