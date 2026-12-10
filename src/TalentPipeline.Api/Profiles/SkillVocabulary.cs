using System.Text.RegularExpressions;

namespace TalentPipeline.Profiles;

public sealed record SkillTerm(string Label, bool NeedsReview);

public static class SkillVocabulary
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AI"] = "Artificial Intelligence",
        ["Artificial Intelligence"] = "Artificial Intelligence",
        ["ML"] = "Machine Learning",
        ["Machine Learning"] = "Machine Learning",
        ["NLP"] = "Natural Language Processing",
        ["Natural Language Processing"] = "Natural Language Processing",
        ["JS"] = "JavaScript",
        ["JavaScript"] = "JavaScript",
        ["TypeScript"] = "TypeScript",
        ["TS"] = "TypeScript",
        ["C#"] = "C#",
        ["C Sharp"] = "C#",
        ["Python"] = "Python",
        ["SQL"] = "SQL",
        ["Postgres"] = "PostgreSQL",
        ["PostgreSQL"] = "PostgreSQL",
        ["AWS"] = "Amazon Web Services",
        ["Amazon Web Services"] = "Amazon Web Services",
        ["Cyber Security"] = "Cybersecurity",
        ["Cybersecurity"] = "Cybersecurity",
        ["K8s"] = "Kubernetes",
        ["Kubernetes"] = "Kubernetes",
        ["Project Management"] = "Project Management",
        ["Program Management"] = "Program Management",
        ["Data Engineering"] = "Data Engineering",
        ["Data Science"] = "Data Science",
        ["Cloud Computing"] = "Cloud Computing",
        ["Research"] = "Research",
        ["Consulting"] = "Consulting",
        ["Product Management"] = "Product Management"
    };

    private static readonly Regex AliasMatcher = new(
        @"(?<![\p{L}\p{N}+#])(?:" + string.Join("|", Labels.Keys.OrderByDescending(alias => alias.Length)
            .Select(alias => Regex.Escape(alias).Replace(@"\ ", @"\s+"))) + @")(?![\p{L}\p{N}+#])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Neighbouring skills: evidence for one is partial evidence for the other. Labels are canonical where the
    // shared vocabulary has them; the rest are approved mentee profile terms outside the vocabulary.
    private static readonly (string, string)[] RelatedPairs =
    [
        ("JavaScript", "TypeScript"),
        ("SQL", "PostgreSQL"), ("SQL", "SQL Server"), ("SQL", "MySQL"), ("SQL", "SQLite"),
        ("Artificial Intelligence", "Machine Learning"), ("Machine Learning", "Natural Language Processing"),
        ("Machine Learning", "Deep learning"), ("Machine Learning", "Data Science"),
        ("Data Science", "Statistics"), ("Data Science", "Data analysis"), ("Data Engineering", "Data modeling"),
        ("Cloud Computing", "Amazon Web Services"), ("Cloud Computing", "Azure"), ("Cloud Computing", "Google Cloud"),
        ("Cloud Computing", "Kubernetes"), ("Kubernetes", "Docker"),
        ("Cybersecurity", "Network security"),
        ("Project Management", "Program Management"), ("Project Management", "Product Management")
    ];

    private static readonly ILookup<string, string> Related = RelatedPairs
        .SelectMany(pair => new[] { pair, (pair.Item2, pair.Item1) })
        .ToLookup(pair => pair.Item1, pair => pair.Item2, StringComparer.OrdinalIgnoreCase);

    /// <summary>The canonical label for a known skill or alias, otherwise the trimmed original label.</summary>
    public static string Canonical(string skill) => Normalize([skill]).Select(term => term.Label).SingleOrDefault() ?? "";

    /// <summary>Whether a known skill or alias is in the shared vocabulary.</summary>
    public static bool IsKnown(string skill) => Normalize([skill]).Any(term => !term.NeedsReview);

    /// <summary>Whether evidence for one skill is partial evidence for the other.</summary>
    public static bool AreRelated(string first, string second) =>
        Related[Canonical(first)].Contains(Canonical(second), StringComparer.OrdinalIgnoreCase);

    /// <summary>The canonical labels of the shared vocabulary, in alphabetical order.</summary>
    public static string[] KnownLabels { get; } =
        Labels.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Finds known skills and aliases mentioned in free text, in order of appearance.</summary>
    /// <remarks>Aliases of three characters or fewer, such as ML or TS, match only in their listed case.</remarks>
    public static IEnumerable<string> FindMentions(string text)
    {
        foreach (Match match in AliasMatcher.Matches(text))
        {
            var alias = Labels.Keys.First(key => string.Equals(
                string.Join(' ', match.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), key,
                StringComparison.OrdinalIgnoreCase));
            if (alias.Length > 3 || match.Value == alias)
                yield return match.Value;
        }
    }

    public static SkillTerm[] Normalize(IEnumerable<string> skills) => skills
        .Where(skill => !string.IsNullOrWhiteSpace(skill))
        .Select(skill => skill.Trim())
        .Select(skill => Labels.TryGetValue(string.Join(' ', skill.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries)), out var label)
            ? new SkillTerm(label, false)
            : new SkillTerm(skill, true))
        .DistinctBy(skill => skill.Label, StringComparer.OrdinalIgnoreCase)
        .ToArray();
}
