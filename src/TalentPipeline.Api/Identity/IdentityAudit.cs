using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Identity;

public sealed class IdentityAudit(SqlConnectionFactory connections)
{
    public async Task RecordAsync(Guid? userId, string action, string outcome, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@UserId, @Action, @Outcome)",
            new { UserId = userId, Action = action, Outcome = outcome },
            cancellationToken: cancellationToken));
    }
}
