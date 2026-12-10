using System.Data.Common;
using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Notifications;

public sealed record InAppNotification(long Id, Guid SubjectId, string Kind, string Message, DateTimeOffset CreatedAt);

/// <summary>One in-app notification to add: its recipient, the record it is about, its kind, and its text.</summary>
public sealed record InAppNotice(Guid RecipientId, Guid SubjectId, string Kind, string Message);

public sealed class InAppNotificationStore(SqlConnectionFactory connections)
{
    public async Task<InAppNotification[]> ListAsync(Guid recipientId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var notifications = await connection.QueryAsync<InAppNotification>(new CommandDefinition("""
            SELECT Id, SubjectId, Kind, Message, CreatedAt
            FROM dbo.InAppNotifications WHERE RecipientId = @recipientId
            ORDER BY CreatedAt DESC, Id DESC;
            """, new { recipientId }, cancellationToken: cancellationToken));
        return notifications.ToArray();
    }

    public Task AddAsync(DbConnection connection, DbTransaction transaction, IEnumerable<Guid> recipientIds,
        Guid subjectId, string kind, string message, DateTimeOffset createdAt, CancellationToken cancellationToken) =>
        AddAsync(connection, transaction,
            recipientIds.Select(recipientId => new InAppNotice(recipientId, subjectId, kind, message)), createdAt,
            cancellationToken);

    /// <summary>Adds notifications that differ in recipient, subject, kind, or text, in the caller's transaction.</summary>
    public Task AddAsync(DbConnection connection, DbTransaction transaction, IEnumerable<InAppNotice> notices,
        DateTimeOffset createdAt, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.InAppNotifications (RecipientId, SubjectId, Kind, Message, CreatedAt)
            VALUES (@RecipientId, @SubjectId, @Kind, @Message, @createdAt);
            """, notices.Select(notice => new { notice.RecipientId, notice.SubjectId, notice.Kind, notice.Message, createdAt }),
            transaction: transaction, cancellationToken: cancellationToken));
}
