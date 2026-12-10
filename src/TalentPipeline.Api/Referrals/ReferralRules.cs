using TalentPipeline.Opportunities;

namespace TalentPipeline.Referrals;

public sealed class ReferralOptions
{
    /// <summary>The most open referral requests a mentee can have at once.</summary>
    public int MaxOpenRequests { get; set; } = 3;

    /// <summary>Days after a request closes before its resume attachment is deleted.</summary>
    public int AttachmentRetentionDays { get; set; } = 90;
}

internal static class ReferralRules
{
    public const int NoteMaxLength = 1000;
    public const int MessageMaxLength = 1000;
    public const int MaxAttachmentBytes = 5 * 1024 * 1024;

    public static readonly string[] OpenStatuses = ["pending", "more_info_requested", "approved"];
    public static readonly string[] DeclineReasons = ["not_a_good_fit_yet", "outside_my_area", "cannot_refer_for_this_team"];

    /// <summary>Returns the file format when the name and content are a PDF or DOCX resume within the size limit.</summary>
    public static string? AttachmentFormat(string fileName, ReadOnlySpan<byte> content)
    {
        if (content.Length is 0 or > MaxAttachmentBytes)
            return null;
        var format = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return format switch
        {
            "pdf" when content.StartsWith("%PDF-"u8) => "pdf",
            // DOCX files are ZIP packages.
            "docx" when content.StartsWith("PK\u0003\u0004"u8) => "docx",
            _ => null
        };
    }

    public static string ContentType(string format) => format == "pdf"
        ? "application/pdf"
        : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    public static ReferralMatchFactorSummary Summarize(MatchFactor factor)
    {
        string[] Labels(string outcome) => factor.Qualifications.Where(q => q.Outcome == outcome).Select(q => q.Label)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(factor.Status, factor.Percentage, Labels("matched"), Labels("partial"), Labels("missing"),
            Labels("unverified"), factor.UnavailableReason, factor.FormulaVersion);
    }
}
