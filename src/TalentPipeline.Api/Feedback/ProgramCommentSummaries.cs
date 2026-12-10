using System.Text.RegularExpressions;
using Dapper;
using TalentPipeline.Analytics;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Feedback;

/// <summary>
/// Bob's comment summarization. A configured model receives only comment text that has already had names, emails,
/// and phone numbers removed: no respondent, match, or survey identifiers, and no ratings.
/// </summary>
public interface IBobCommentSummaryProvider
{
    string Version { get; }

    Task<CommentSummaryDraft> SummarizeAsync(IReadOnlyList<string> redactedComments, CancellationToken cancellationToken);
}

public sealed record CommentSummaryDraft(string[] Themes, int Positive, int Neutral, int Negative);

// AiGenerated is always true: the page labels the summary as AI-generated.
public sealed record ProgramCommentSummary(Guid Id, bool AiGenerated, string ModelVersion, int CommentCount,
    int RedactionCount, string[] Themes, int Positive, int Neutral, int Negative, DateTimeOffset CreatedAt);

/// <summary>Finds themes and sentiment from fixed word lists, so demos and tests need no model.</summary>
internal sealed class DeterministicBobCommentSummaryProvider : IBobCommentSummaryProvider
{
    private static readonly (string Theme, Regex Pattern)[] Themes =
    [
        ("Scheduling and time", new(@"\b(?:schedul\w*|time|calendar|availability)\b", RegexOptions.IgnoreCase)),
        ("Career guidance", new(@"\b(?:career|job|resume|interview\w*|guidance)\b", RegexOptions.IgnoreCase)),
        ("Hands-on practice", new(@"\b(?:hands-on|practice|project\w*|exercise\w*)\b", RegexOptions.IgnoreCase)),
        ("Communication", new(@"\b(?:communicat\w*|respons\w*|email\w*|call\w*)\b", RegexOptions.IgnoreCase)),
        ("Networking", new(@"\b(?:network\w*|introduc\w*|connection\w*)\b", RegexOptions.IgnoreCase)),
    ];

    private static readonly Regex PositiveWords = new(@"\b(?:great|helpful|help(?:ed)?|easy|excellent|good|enjoy\w*|valuable)\b", RegexOptions.IgnoreCase);
    private static readonly Regex NegativeWords = new(@"\b(?:poor|bad|difficult|hard|unhelpful|frustrat\w*|unsafe|harass\w*|never|late)\b", RegexOptions.IgnoreCase);

    public string Version => "deterministic-summary-v1";

    public Task<CommentSummaryDraft> SummarizeAsync(IReadOnlyList<string> redactedComments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var themes = Themes.Select(theme => (theme.Theme, Count: redactedComments.Count(theme.Pattern.IsMatch)))
            .Where(theme => theme.Count > 0).OrderByDescending(theme => theme.Count).ThenBy(theme => theme.Theme)
            .Select(theme => theme.Theme).Take(3).ToArray();
        int positive = 0, neutral = 0, negative = 0;
        foreach (var comment in redactedComments)
        {
            var score = PositiveWords.Matches(comment).Count - NegativeWords.Matches(comment).Count;
            if (score > 0) positive++;
            else if (score < 0) negative++;
            else neutral++;
        }

        return Task.FromResult(new CommentSummaryDraft(themes, positive, neutral, negative));
    }
}

/// <summary>Removes emails, web addresses, phone numbers, and participant names before text leaves the application.</summary>
public static partial class CommentRedaction
{
    public static (string Text, int Removed) Redact(string comment, IReadOnlyCollection<string> participantNames)
    {
        var removed = 0;
        var text = Email().Replace(comment, _ => { removed++; return "[email removed]"; });
        text = WebAddress().Replace(text, _ => { removed++; return "[link removed]"; });
        text = Phone().Replace(text, match =>
        {
            if (match.Value.Count(char.IsDigit) < 7)
                return match.Value;
            removed++;
            return "[phone removed]";
        });
        foreach (var name in participantNames.Where(name => name.Length >= 3 && !name.Contains('@'))
            .OrderByDescending(name => name.Length))
        {
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])",
                _ => { removed++; return "[name removed]"; }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        return (text, removed);
    }

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"\bhttps?://\S+|\bwww\.\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"(?<![\w])\+?\(?\d[\d\s().-]{5,}\d(?![\w])", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();
}

/// <summary>
/// Summarizes program comments for IBM Program Administrators. The fewer-than-five rule applies: no summary is made
/// from fewer than five comments.
/// </summary>
public sealed class ProgramCommentSummaries(SqlConnectionFactory connections, IBobCommentSummaryProvider provider,
    PilotInstitution institution, TimeProvider clock)
{
    public async Task<ProgramCommentSummary?> CreateAsync(Guid administratorId, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> redacted;
        int removed;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            using var reader = await connection.QueryMultipleAsync(new CommandDefinition("""
                SELECT response.Comments
                FROM dbo.ProgramFeedbackResponses response
                JOIN dbo.ProgramFeedbackInvitations i ON i.Id = response.InvitationId
                JOIN dbo.PilotUsers respondent ON respondent.Id = i.RespondentId
                WHERE respondent.InstitutionId = @InstitutionId AND response.Comments IS NOT NULL
                ORDER BY response.SubmittedAt, response.InvitationId;

                SELECT UserName FROM dbo.PilotUsers WHERE InstitutionId = @InstitutionId;
                """, new { InstitutionId = institution.Id }, cancellationToken: cancellationToken));
            var comments = (await reader.ReadAsync<string>()).ToArray();
            if (comments.Length < SmallGroupSuppression.Threshold)
                return null;
            var names = (await reader.ReadAsync<string>()).ToArray();
            var results = comments.Select(comment => CommentRedaction.Redact(comment, names)).ToArray();
            redacted = results.Select(result => result.Text).ToArray();
            removed = results.Sum(result => result.Removed);
        }

        // The model call happens outside any database transaction.
        var draft = await provider.SummarizeAsync(redacted, cancellationToken);
        var summary = new ProgramCommentSummary(Guid.NewGuid(), true, provider.Version, redacted.Count, removed,
            draft.Themes, draft.Positive, draft.Neutral, draft.Negative, clock.GetUtcNow());

        await using var store = await connections.OpenAsync(cancellationToken);
        await using var transaction = await store.BeginTransactionAsync(cancellationToken);
        await store.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ProgramFeedbackSummaries (Id, CreatedAt, RequestedBy, ModelVersion, CommentCount, RedactionCount,
                Themes, PositiveCount, NeutralCount, NegativeCount)
            VALUES (@Id, @CreatedAt, @administratorId, @ModelVersion, @CommentCount, @RedactionCount, @themes,
                @Positive, @Neutral, @Negative);
            """, new
        {
            summary.Id, summary.CreatedAt, administratorId, summary.ModelVersion, summary.CommentCount,
            summary.RedactionCount, themes = string.Join('\n', summary.Themes), summary.Positive, summary.Neutral,
            summary.Negative
        }, transaction, cancellationToken: cancellationToken));
        await FeedbackAccessAudit.RecordAsync(store, transaction, administratorId, "CommentSummaryCreated", summary.Id,
            summary.CreatedAt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return summary;
    }
}
