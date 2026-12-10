using System.Text.RegularExpressions;

namespace TalentPipeline.Feedback;

/// <summary>
/// Flags comments that mention safety, harassment, discrimination, or serious misconduct for administrator review.
/// It runs inside the application, so flagging never sends a comment to a model. It errs towards flagging: a person
/// reviews every flag.
/// </summary>
public static partial class SeriousCommentClassifier
{
    public static string[] Classify(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
            return [];
        var categories = new List<string>();
        if (Safety().IsMatch(comment)) categories.Add("Safety");
        if (Harassment().IsMatch(comment)) categories.Add("Harassment");
        if (Discrimination().IsMatch(comment)) categories.Add("Discrimination");
        if (Misconduct().IsMatch(comment)) categories.Add("Misconduct");
        return categories.ToArray();
    }

    [GeneratedRegex(@"\b(?:unsafe|threat(?:en(?:ed|ing|s)?|s)?|violen(?:t|ce)|hurt|self[- ]harm|suicid\w*|weapon\w*|danger(?:ous)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Safety();

    [GeneratedRegex(@"\b(?:harass\w*|bull(?:y|ied|ying)|stalk\w*|intimidat\w*|unwanted|inappropriate(?:ly)?|sexual\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Harassment();

    [GeneratedRegex(@"\b(?:discriminat\w*|racis[mt]\w*|sexis[mt]\w*|homophob\w*|transphob\w*|slurs?|bigot\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Discrimination();

    [GeneratedRegex(@"\b(?:misconduct|abus(?:e|ed|ive)|assault\w*|brib\w*|fraud\w*|retaliat\w*|exploit(?:ed|ing|ation)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Misconduct();
}
