using TalentPipeline.Profiles;

namespace TalentPipeline.Opportunities;

/// <summary>The requirement phrases Bob found in a pasted job description, before vocabulary mapping.</summary>
public sealed record PostingRequirementExtraction(string[] Required, string[] Preferred);

/// <summary>Bob's requirement extraction for mentee-supplied job descriptions.</summary>
public interface IBobPostingProvider
{
    string Version { get; }

    Task<PostingRequirementExtraction> ExtractAsync(string description, CancellationToken cancellationToken);
}

/// <summary>
/// Reads qualification sections from the description and proposes the shared-vocabulary skills mentioned in them.
/// When the description has no qualification headings, every mention is proposed as required.
/// </summary>
internal sealed class DeterministicBobPostingProvider : IBobPostingProvider
{
    private enum Section { Other, Required, Preferred }

    private static readonly Dictionary<string, Section> Headings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["required"] = Section.Required,
        ["requirements"] = Section.Required,
        ["required qualifications"] = Section.Required,
        ["required skills"] = Section.Required,
        ["minimum qualifications"] = Section.Required,
        ["basic qualifications"] = Section.Required,
        ["must have"] = Section.Required,
        ["qualifications"] = Section.Required,
        ["preferred"] = Section.Preferred,
        ["preferred qualifications"] = Section.Preferred,
        ["preferred skills"] = Section.Preferred,
        ["nice to have"] = Section.Preferred,
        ["desired qualifications"] = Section.Preferred,
        ["bonus"] = Section.Preferred
    };

    public string Version => "deterministic-posting-v1";

    public Task<PostingRequirementExtraction> ExtractAsync(string description, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var found = new Dictionary<Section, List<string>> { [Section.Other] = [], [Section.Required] = [], [Section.Preferred] = [] };
        var hasQualificationSections = false;
        var section = Section.Other;
        foreach (var rawLine in description.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().TrimStart('-', '*', '•').Trim();
            var separator = line.IndexOf(':');
            var heading = (separator >= 0 ? line[..separator] : line).Trim();
            if (Headings.TryGetValue(heading, out var next))
            {
                section = next;
                hasQualificationSections = true;
                line = separator >= 0 ? line[(separator + 1)..] : "";
            }
            else if (separator == line.Length - 1 && line.Length <= 60)
            {
                // Another heading such as "Benefits:" ends the qualification section.
                section = Section.Other;
                continue;
            }

            found[section].AddRange(SkillVocabulary.FindMentions(line));
        }

        return Task.FromResult(hasQualificationSections
            ? new PostingRequirementExtraction([.. found[Section.Required]], [.. found[Section.Preferred]])
            : new PostingRequirementExtraction([.. found[Section.Other]], []));
    }
}
