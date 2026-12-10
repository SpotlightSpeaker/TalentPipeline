using System.Data;
using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Matching;

internal sealed class ScoringVersionStore(SqlConnectionFactory connections)
{
    private const string Columns = """
        Version, SkillsAlignment, CareerAndMentoringGoals, ProfessionalBackground, Experience, Interests, PublishedAt
        """;

    // Validation shared by preview and publish: each factor weight is a whole percentage and the five total 100.
    public static Dictionary<string, string[]> Validate(MatchingWeights weights)
    {
        int[] values = [weights.SkillsAlignment, weights.CareerAndMentoringGoals, weights.ProfessionalBackground,
            weights.Experience, weights.Interests];
        var errors = new Dictionary<string, string[]>();
        if (values.Any(value => value is < 0 or > 100))
            errors["weights"] = ["Enter each factor weight as a whole percentage from 0 to 100."];
        else if (values.Sum() != 100)
            errors["weights"] = [$"The five factor weights must total 100%. They total {values.Sum()}%."];
        return errors;
    }

    public async Task<ScoringVersion[]> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<VersionRow>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.ScoringVersions ORDER BY Number DESC;", cancellationToken: cancellationToken));
        return rows.Select(row => row.ToVersion()).ToArray();
    }

    public async Task<ScoringVersion> ReadCurrentAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        return await ReadCurrentAsync(transaction, cancellationToken);
    }

    public static async Task<ScoringVersion> ReadCurrentAsync(IDbTransaction transaction,
        CancellationToken cancellationToken)
    {
        var row = await transaction.Connection!.QuerySingleAsync<VersionRow>(new CommandDefinition(
            $"SELECT TOP (1) {Columns} FROM dbo.ScoringVersions ORDER BY Number DESC;", transaction: transaction,
            cancellationToken: cancellationToken));
        return row.ToVersion();
    }

    public async Task<ScoringVersion> PublishAsync(MatchingWeights weights, Guid administratorId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var row = await connection.QuerySingleAsync<VersionRow>(new CommandDefinition($"""
            DECLARE @Number int = (SELECT ISNULL(MAX(Number), 0) + 1 FROM dbo.ScoringVersions WITH (UPDLOCK, HOLDLOCK));
            INSERT dbo.ScoringVersions (Number, Version, SkillsAlignment, CareerAndMentoringGoals,
                ProfessionalBackground, Experience, Interests, PublishedBy)
            VALUES (@Number, CONCAT('pilot-v', @Number), @SkillsAlignment, @CareerAndMentoringGoals,
                @ProfessionalBackground, @Experience, @Interests, @AdministratorId);
            INSERT dbo.IdentityAudit (UserId, Action, Outcome)
            VALUES (@AdministratorId, 'ScoringVersionPublished', 'Succeeded');
            SELECT {Columns} FROM dbo.ScoringVersions WHERE Number = @Number;
            """, new
            {
                weights.SkillsAlignment, weights.CareerAndMentoringGoals, weights.ProfessionalBackground,
                weights.Experience, weights.Interests, administratorId
            }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return row.ToVersion();
    }

    private sealed record VersionRow(string Version, int SkillsAlignment, int CareerAndMentoringGoals,
        int ProfessionalBackground, int Experience, int Interests, DateTimeOffset PublishedAt)
    {
        public ScoringVersion ToVersion() => new(Version, new(SkillsAlignment, CareerAndMentoringGoals,
            ProfessionalBackground, Experience, Interests), PublishedAt);
    }
}
