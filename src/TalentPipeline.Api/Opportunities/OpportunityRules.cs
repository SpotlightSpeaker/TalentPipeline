using System.Security.Cryptography;
using System.Text;
using TalentPipeline.Profiles;

namespace TalentPipeline.Opportunities;

public sealed class OpportunityRules(IConfiguration configuration)
{
    private static readonly string[] PostingTypes = ["internship", "co-op", "full-time"];
    private static readonly string[] WorkModes = ["on-site", "hybrid", "remote"];
    private readonly HashSet<string> approvedDomains = new(
        configuration.GetSection("Pilot:Opportunities:ApprovedDomains").Get<string[]>() ?? [],
        StringComparer.OrdinalIgnoreCase);

    public bool IsApproved(Uri url) => approvedDomains.Contains(url.IdnHost);

    public static bool TryGetHttpsUrl(string? value, out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048
            || !Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps || parsed.UserInfo.Length != 0 || !parsed.IsDefaultPort
            || parsed.HostNameType != UriHostNameType.Dns
            || parsed.AbsoluteUri.Length > 2048)
            return false;

        url = parsed;
        return true;
    }

    public static byte[] NormalizeUrlHash(Uri url) => SHA256.HashData(
        Encoding.UTF8.GetBytes(url.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped)));

    public Dictionary<string, string[]> ValidateProgramPosting(PublishOpportunityRequest request) =>
        ValidatePosting(request, requireApprovedDomain: true);

    /// <summary>A mentee's private posting may link anywhere over HTTPS but must carry the pasted description.</summary>
    public Dictionary<string, string[]> ValidatePrivatePosting(SavePrivatePostingRequest request)
    {
        var errors = ValidatePosting(AsPostingFields(request), requireApprovedDomain: false);
        if (string.IsNullOrWhiteSpace(request.Description))
            errors[nameof(request.Description)] = ["Paste the job description, up to 12,000 characters."];
        return errors;
    }

    public static PublishOpportunityRequest AsPostingFields(SavePrivatePostingRequest request) => new(
        request.Title, request.Type, request.PostingUrl, request.BusinessUnit, request.Location, request.WorkMode,
        request.Term, request.Deadline, request.RequisitionId, request.Description, [],
        request.RequiredQualifications, request.PreferredQualifications);

    private Dictionary<string, string[]> ValidatePosting(PublishOpportunityRequest request, bool requireApprovedDomain)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 180)
            errors[nameof(request.Title)] = ["Enter a title of up to 180 characters."];
        if (!PostingTypes.Contains(request.Type))
            errors[nameof(request.Type)] = ["Choose internship, co-op, or full-time."];
        if (!string.IsNullOrWhiteSpace(request.WorkMode) && !WorkModes.Contains(request.WorkMode))
            errors[nameof(request.WorkMode)] = ["Choose on-site, hybrid, or remote."];
        if (!TryGetHttpsUrl(request.PostingUrl, out var url))
            errors[nameof(request.PostingUrl)] = [requireApprovedDomain
                ? "Enter an HTTPS posting link on an approved careers domain."
                : "Enter the HTTPS link where you found the posting."];
        else if (requireApprovedDomain && !IsApproved(url))
            errors[nameof(request.PostingUrl)] = ["Enter an HTTPS posting link on an approved careers domain."];
        ValidateLength(nameof(request.BusinessUnit), request.BusinessUnit, 160);
        ValidateLength(nameof(request.Location), request.Location, 160);
        ValidateLength(nameof(request.Term), request.Term, 80);
        ValidateLength(nameof(request.RequisitionId), request.RequisitionId, 100);
        ValidateLength(nameof(request.Description), request.Description, 12000);
        ValidateList(nameof(request.InterestTags), request.InterestTags, 20, 80);
        ValidateList(nameof(request.RequiredQualifications), request.RequiredQualifications, 50, 150);
        ValidateList(nameof(request.PreferredQualifications), request.PreferredQualifications, 50, 150);
        return errors;

        void ValidateLength(string key, string? value, int max)
        {
            if (value?.Trim().Length > max)
                errors[key] = [$"Enter no more than {max} characters."];
        }

        void ValidateList(string key, string[]? values, int count, int length)
        {
            if (values?.Length > count || values?.Any(value => value?.Trim().Length > length) == true)
                errors[key] = [$"Enter at most {count} items of up to {length} characters each."];
        }
    }

    public Dictionary<string, string[]> ValidatePrivateDraft(DraftPrivatePostingRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (!TryGetHttpsUrl(request.PostingUrl, out _))
            errors[nameof(request.PostingUrl)] = ["Enter the HTTPS link where you found the posting."];
        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Trim().Length > 12000)
            errors[nameof(request.Description)] = ["Paste the job description, up to 12,000 characters."];
        return errors;
    }

    public bool IsExternal(Uri url) => !IsApproved(url);

    public static OpportunityQualification[] ConfirmedQualifications(PublishOpportunityRequest request) =>
        Qualifications(request.RequiredQualifications ?? [], request.PreferredQualifications ?? [], true);

    public static OpportunityQualification[] Qualifications(IEnumerable<string> required, IEnumerable<string> preferred,
        bool confirmed) =>
        Normalize(required, "required", confirmed)
            .Concat(Normalize(preferred, "preferred", confirmed))
            .DistinctBy(skill => skill.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public static string[] InterestTags(PublishOpportunityRequest request) =>
        (request.InterestTags ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static IEnumerable<OpportunityQualification> Normalize(IEnumerable<string> labels, string priority, bool confirmed) =>
        SkillVocabulary.Normalize(labels).Select(skill => new OpportunityQualification(skill.Label, priority, skill.NeedsReview, confirmed));
}
