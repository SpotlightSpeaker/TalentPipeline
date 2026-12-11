using System.Text.RegularExpressions;

namespace TalentPipeline.MenteeProfiles;

internal static partial class ResumeRedaction
{
    private enum Section { Skills, CareerGoals, ProfessionalBackground, Experience, Interests, Education }

    private static readonly Dictionary<Section, EvidenceTerms> Terms = new()
    {
        [Section.Skills] = new(
            ["Python", "Java", "JavaScript", "TypeScript", "C#", "C++", ".NET", "SQL", "SQL Server",
            "PostgreSQL", "MySQL", "MongoDB", "SQLite", "Oracle Database", "HTML", "CSS", "React", "Angular",
            "Vue.js", "Node.js", "PowerShell", "Linux", "Git", "GitHub", "Docker", "Kubernetes", "Terraform",
            "AWS", "Azure", "Google Cloud", "Excel", "Power BI", "Tableau", "Figma", "R programming", "COBOL",
            "Go programming", "Rust programming", "Ruby", "Swift", "Kotlin", "Bash", "MATLAB", "Pandas", "NumPy",
            "Scikit-learn", "TensorFlow", "PyTorch", "SAS", "Apache Spark", "Apache Kafka", "dbt", "Salesforce",
            "Data analysis", "Data visualization", "Data modeling", "Statistics", "Machine learning", "Deep learning",
            "Natural language processing", "Accessibility", "User research", "Interaction design", "Prototyping",
            "Cloud computing", "Cybersecurity", "Network security", "Risk management", "Technical writing",
            "Project management", "Program management", "Product management", "Software testing", "Quality assurance",
            "Agile", "Scrum", "Leadership", "People management", "Team development", "Communication",
            "Presentation", "Collaboration", "Problem solving", "Public speaking", "Financial modeling"],
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["HTML5"] = "HTML", ["HTML 5"] = "HTML",
                ["CSS3"] = "CSS", ["CSS 3"] = "CSS"
            }),
        [Section.CareerGoals] = new("Software engineering", "Data science", "Data engineering", "Business analytics",
            "Cloud engineering", "Cybersecurity", "Product management", "UX design", "Project management",
            "Program management", "Financial analysis", "Research", "Entrepreneurship", "Technical leadership",
            "Machine learning engineering", "Career transition", "Professional development"),
        [Section.ProfessionalBackground] = new("Software engineer", "Software developer", "Full stack developer",
            "Backend developer", "Frontend developer", "Data scientist", "Data analyst", "Data engineer",
            "Business analyst", "Cloud engineer", "Security analyst", "Product manager", "Project manager",
            "Program manager", "UX designer", "Research assistant", "Teaching assistant", "Software engineering",
            "Information technology", "Financial services", "Manufacturing", "Retail", "Healthcare technology",
            "Education technology", "Consulting", "Engineering", "Software development", "Data analytics"),
        [Section.Experience] = new(
            ["Internship", "Coaching", "Training", "Mentoring", "Team leadership", "User interviews",
            "Research", "Software development", "Application development", "Data analysis", "Data visualization",
            "Dashboard development", "Database design", "Statistical analysis", "Machine learning", "Automation",
            "Quality assurance", "Testing", "Technical writing", "Stakeholder management", "Process improvement",
            "Project delivery", "Incident response", "Systems administration", "Volunteer experience"],
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Intern"] = "Internship", ["Internship experience"] = "Internship"
            }),
        [Section.Interests] = new("Software engineering", "Data science", "Data visualization", "Open source", "Accessibility",
            "Machine learning", "Robotics", "Entrepreneurship", "Cybersecurity", "Cloud computing", "Product design",
            "UX design", "Research", "Technical leadership", "Sustainability", "Financial technology"),
        [Section.Education] = new(
            ["Computer science", "Information systems", "Software engineering", "Data science",
            "Business administration", "Mathematics", "Statistics", "Information technology", "Cybersecurity",
            "Electrical engineering", "Mechanical engineering", "Bachelor's degree",
            "Master's degree", "Associate degree", "Doctorate", "PhD", "BSc", "MSc",
            "AWS Certified Cloud Practitioner", "CompTIA Security+", "Project Management Professional", "Certified ScrumMaster"],
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Bachelor of science"] = "Bachelor's degree", ["Bachelor of arts"] = "Bachelor's degree",
                ["Bachelor of Science"] = "Bachelor's degree", ["Bachelor of Arts"] = "Bachelor's degree",
                ["Master of science"] = "Master's degree", ["Master of arts"] = "Master's degree",
                ["Master of Science"] = "Master's degree", ["Master of Arts"] = "Master's degree"
            })
    };

    private static readonly Dictionary<string, Section> Headings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["skills"] = Section.Skills,
        ["technical skills"] = Section.Skills,
        ["core skills"] = Section.Skills,
        ["goals"] = Section.CareerGoals,
        ["career goals"] = Section.CareerGoals,
        ["career objective"] = Section.CareerGoals,
        ["objective"] = Section.CareerGoals,
        ["background"] = Section.ProfessionalBackground,
        ["professional background"] = Section.ProfessionalBackground,
        ["summary"] = Section.ProfessionalBackground,
        ["professional summary"] = Section.ProfessionalBackground,
        ["experience"] = Section.Experience,
        ["work experience"] = Section.Experience,
        ["professional experience"] = Section.Experience,
        ["projects"] = Section.Experience,
        ["interests"] = Section.Interests,
        ["professional interests"] = Section.Interests,
        ["education"] = Section.Education,
        ["qualifications"] = Section.Education,
        ["certifications"] = Section.Education
    };

    public static MenteeProfessionalEvidence AvailableTerms { get; } = new()
    {
        Skills = Terms[Section.Skills].OrderedLabels(),
        CareerGoals = Terms[Section.CareerGoals].OrderedLabels(),
        ProfessionalBackground = Terms[Section.ProfessionalBackground].OrderedLabels(),
        Experience = Terms[Section.Experience].OrderedLabels(),
        Interests = Terms[Section.Interests].OrderedLabels(),
        Education = Terms[Section.Education].OrderedLabels()
    };

    public static MenteeProfessionalEvidence ProjectProfessionalEvidence(string rawText)
    {
        Dictionary<Section, List<string>> found = Terms.Keys.ToDictionary(section => section, _ => new List<string>());
        var explicitYears = new HashSet<int>();
        Section? currentSection = null;
        foreach (var rawLine in rawText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.Length > 1000 || PrivateField().IsMatch(line))
                continue;

            var separator = line.IndexOf(':');
            var heading = separator >= 0 ? line[..separator].Trim() : line;
            if (Headings.TryGetValue(heading, out var section))
            {
                currentSection = section;
                line = separator >= 0 ? line[(separator + 1)..] : "";
            }
            else if (separator >= 0 && heading.All(character => char.IsLetter(character) || character == ' '))
            {
                // A field with an unrecognized label could contain an identifier or a private attribute.
                currentSection = null;
                continue;
            }

            if (currentSection is null || PrivateValue().IsMatch(line))
                continue;

            found[currentSection.Value].AddRange(Terms[currentSection.Value].Find(line));
            if (currentSection is Section.ProfessionalBackground or Section.Experience)
            {
                if (currentSection is not Section.Experience || !EmployerLine().IsMatch(line))
                    found[Section.Skills].AddRange(Terms[Section.Skills].Find(line));
                foreach (Match duration in Years().Matches(line))
                {
                    var years = int.Parse(duration.Groups["years"].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (years <= 70)
                        explicitYears.Add(years);
                }
            }
        }

        string[] Values(Section section) => found[section].Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();

        return new()
        {
            Skills = Values(Section.Skills),
            CareerGoals = Values(Section.CareerGoals),
            ProfessionalBackground = Values(Section.ProfessionalBackground),
            Experience = Values(Section.Experience),
            Interests = Values(Section.Interests),
            Education = Values(Section.Education),
            YearsExperience = explicitYears.Count == 1 ? explicitYears.Single() : null
        };
    }

    public static MenteeProfessionalEvidence? ValidateEvidence(MenteeProfessionalEvidence evidence)
    {
        var skills = Terms[Section.Skills].Validate(evidence.Skills);
        var careerGoals = Terms[Section.CareerGoals].Validate(evidence.CareerGoals);
        var background = Terms[Section.ProfessionalBackground].Validate(evidence.ProfessionalBackground);
        var experience = Terms[Section.Experience].Validate(evidence.Experience);
        var interests = Terms[Section.Interests].Validate(evidence.Interests);
        var education = Terms[Section.Education].Validate(evidence.Education);
        if (skills is null || careerGoals is null || background is null || experience is null || interests is null
            || education is null || evidence.YearsExperience is < 0 or > 70)
            return null;

        var safe = new MenteeProfessionalEvidence
        {
            Skills = skills, CareerGoals = careerGoals, ProfessionalBackground = background,
            Experience = experience, Interests = interests, Education = education, YearsExperience = evidence.YearsExperience
        };
        return safe.HasEvidence ? safe : null;
    }

    [GeneratedRegex(@"^\s*[-*•]?\s*(?:full\s+name|name|e-?mail|phone|mobile|contact|address|residence|location|date\s+of\s+birth|birth\s*date|age|ssn|passport|identity|nationality|citizenship|gender|pronouns|race|ethnicity|religion|marital\s+status|family|health|references?)\s*[:=]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrivateField();

    [GeneratedRegex(@"@|https?://|\bwww\.|\b(?:\d[\s().-]*){7,}\b|\b(?:born|diagnosed|pronouns|married|citizen of|date of birth)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrivateValue();

    [GeneratedRegex(@"(?<![\d.+–-])(?<years>\d{1,2})\+?\s+years?\s+(?:of\s+(?:professional\s+|work\s+)?)?experience\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Years();

    // Matches employer/company header lines in a work-history section, e.g. "Acme Corp — Software Engineer, 2020–2024"
    // or "Acme Corp | Software Engineer | Jan 2020 – Dec 2022". These lines should not be scanned for skills.
    [GeneratedRegex(@"[—–]|\d{4}\s*[-–—]\s*(?:\d{4}|present)|(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?\s+\d{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmployerLine();

    private sealed class EvidenceTerms
    {
        private readonly Dictionary<string, string> labels;
        private readonly Regex matcher;

        public EvidenceTerms(params string[] values)
            : this(values, null) { }

        public EvidenceTerms(string[] values, Dictionary<string, string>? aliases)
        {
            labels = values.ToDictionary(value => value, StringComparer.OrdinalIgnoreCase);
            if (aliases is not null)
                foreach (var (alias, canonical) in aliases)
                    labels[alias] = canonical;
            var allKeys = labels.Keys.OrderByDescending(k => k.Length).Select(k => Regex.Escape(k).Replace(@"\ ", @"\s+"));
            matcher = new Regex($"(?<![\\p{{L}}\\p{{N}}+#])(?:{string.Join("|", allKeys)})(?![\\p{{L}}\\p{{N}}+#])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public string[] OrderedLabels() => labels.Values.Order(StringComparer.OrdinalIgnoreCase).ToArray();

        public IEnumerable<string> Find(string text)
        {
            foreach (Match match in matcher.Matches(text))
                yield return labels[match.Value];
        }

        public string[]? Validate(string[]? supplied)
        {
            if (supplied is null || supplied.Length > 30)
                return null;

            var result = new List<string>();
            foreach (var value in supplied)
            {
                if (value is null || value.Length > 80 || !labels.TryGetValue(value.Trim(), out var label))
                    return null;
                result.Add(label);
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
}
