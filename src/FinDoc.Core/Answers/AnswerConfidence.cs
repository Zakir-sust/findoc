namespace FinDoc.Core.Answers;

/// <summary>
/// The confidence on a <c>POST /chat/json</c> answer, computed by the code (C18 spec), never asked of the model.
/// </summary>
/// <remarks>
/// Jakir's weights: the retrieval score counts 70%; the other 30% goes to the citations, the tool and the checks.
/// Claude's reading of "the rest": split evenly, 10% each, as below.
/// It's a heuristic score from signals we have, not a probability that the answer is right: nothing has calibrated
/// it against labelled answers yet (that is judge calibration's kind of work, C24).
/// </remarks>
public static class AnswerConfidence
{
    public const double RetrievalWeight = 0.7;
    public const double CitationWeight = 0.1;
    public const double ToolWeight = 0.1;
    public const double FirstTryWeight = 0.1;

    /// <param name="topRetrievalScore">The best cosine similarity among the retrieved chunks (0 when none came back).</param>
    /// <param name="citations">Valid citations in the answer: 1 earns half the citation weight, 2 or more all of it.</param>
    /// <param name="quotesTool">The answer quotes a value get_financial_metric found (read from the checked table).</param>
    /// <param name="firstTry">It passed every check without a retry.</param>
    /// <returns>0–1, rounded to 2 decimals.</returns>
    public static double Compute(double topRetrievalScore, int citations, bool quotesTool, bool firstTry)
    {
        var score =
            RetrievalWeight * Math.Clamp(topRetrievalScore, 0, 1) +
            CitationWeight * Math.Min(citations, 2) / 2.0 +
            ToolWeight * (quotesTool ? 1 : 0) +
            FirstTryWeight * (firstTry ? 1 : 0);

        return Math.Round(score, 2);
    }
}
