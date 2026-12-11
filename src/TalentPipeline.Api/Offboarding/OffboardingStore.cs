using Dapper;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Offboarding;

internal enum OffboardingResult { Saved, NotFound, Invalid, Conflict }

internal sealed record OffboardingOutcome<T>(OffboardingResult Result, T? Value = default, string? Message = null);

internal static class ParticipationChanges
{
    public const string Leave = nameof(Leave);
    public const string Withdrawal = nameof(Withdrawal);
    public const string Completion = nameof(Completion);
    public const string Return = nameof(Return);

    public static readonly string[] All = [Leave, Withdrawal, Completion, Return];

    // Leave can end with a return or turn into a withdrawal or completion. Withdrawal and completion are final.
    public static string? Refuse(string? current, string change) => (current, change) switch
    {
        (null, Return) => "You are not on leave.",
        (Leave, Return) => null,
        (null, _) => null,
        (Leave, Leave) => "You are already on leave.",
        (Leave, _) => null,
        _ => "Your participation has ended. Contact an IBM Program Administrator to rejoin."
    };

    public static string Describe(string change) => change switch
    {
        Leave => "reported leave",
        Withdrawal => "withdrew from the program",
        Completion => "completed the program",
        _ => "returned from leave"
    };
}

internal sealed class OffboardingStore(SqlConnectionFactory connections, InAppNotificationStore notifications,
    TimeProvider time)
{
    // Current assignments with the mentee and any open reassignment case.
    private const string AffectedMentees = """
        SELECT assignment.Id AS AssignmentId, assignment.MentorId, assignment.MenteeProfileId,
            mentee.UserName AS MenteeName, assignment.StartedAt, assignment.PausedAt,
            reassignment.Id AS CaseId, reassignment.OpenedAt
        FROM dbo.MentorAssignments assignment
        JOIN dbo.MentorProfiles profile ON profile.MentorId = assignment.MentorId
        JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
        JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
        LEFT JOIN dbo.ReassignmentCases reassignment
            ON reassignment.AssignmentId = assignment.Id AND reassignment.ClosedAt IS NULL
        WHERE assignment.InstitutionId = @InstitutionId AND assignment.EndedAt IS NULL
        """;

    public async Task<MentorParticipation?> ReadParticipationAsync(Guid mentorId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<MentorParticipation>(new CommandDefinition("""
            SELECT profile.Status, profile.ParticipationChange AS Change, latest.ReportedAt
            FROM dbo.MentorProfiles profile
            OUTER APPLY (SELECT TOP (1) ReportedAt FROM dbo.MentorParticipationChanges change
                WHERE change.MentorId = profile.MentorId AND change.Change = profile.ParticipationChange
                ORDER BY change.ReportedAt DESC) latest
            WHERE profile.MentorId = @MentorId AND profile.InstitutionId = @InstitutionId;
            """, new { mentorId, institutionId }, cancellationToken: cancellationToken));
    }

    public async Task<OffboardingOutcome<MentorParticipation>> ReportAsync(Guid mentorId, Guid institutionId,
        ParticipationChangeRequest request, CancellationToken cancellationToken)
    {
        var change = ParticipationChanges.All.FirstOrDefault(known =>
            string.Equals(known, request.Change?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (change is null)
            return new(OffboardingResult.Invalid, Message: "Choose Leave, Withdrawal, Completion, or Return.");
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        // Date fields are only relevant for Leave; ignore them for other change types.
        var startDate = change == ParticipationChanges.Leave ? request.StartDate : null;
        var expectedReturnDate = change == ParticipationChanges.Leave ? request.ExpectedReturnDate : null;

        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await connection.QuerySingleOrDefaultAsync<CurrentRow>(new CommandDefinition("""
            SELECT profile.ParticipationChange AS Change, mentor.UserName AS MentorName
            FROM dbo.MentorProfiles profile WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.PilotUsers mentor ON mentor.Id = profile.MentorId
            WHERE profile.MentorId = @MentorId AND profile.InstitutionId = @InstitutionId;
            """, new { mentorId, institutionId }, transaction, cancellationToken: cancellationToken));
        if (current is null)
            return new(OffboardingResult.NotFound, Message: "Save your mentor profile before reporting a change.");
        if (ParticipationChanges.Refuse(current.Change, change) is { } refusal)
            return new(OffboardingResult.Conflict, Message: refusal);

        var now = time.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition("""
            IF @Change = 'Return'
            BEGIN
                UPDATE dbo.MentorProfiles SET ParticipationChange = NULL, IsParticipating = 1 WHERE MentorId = @MentorId;
                UPDATE dbo.MentorAssignments SET PausedAt = NULL, PausedBy = NULL
                WHERE MentorId = @MentorId AND EndedAt IS NULL AND PausedAt IS NOT NULL;
            END
            ELSE
                UPDATE dbo.MentorProfiles SET ParticipationChange = @Change, IsParticipating = 0 WHERE MentorId = @MentorId;

            INSERT dbo.MentorParticipationChanges (Id, MentorId, Change, Reason, StartDate, ExpectedReturnDate, ReportedAt)
            VALUES (NEWID(), @MentorId, @Change, @Reason, @StartDate, @ExpectedReturnDate, @Now);
            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@MentorId, 'MentorParticipationChanged', 'Succeeded');
            """, new { mentorId, change, reason, startDate, expectedReturnDate, now }, transaction, cancellationToken: cancellationToken));

        // The reason stays out of notifications so only the offboarding view shows it.
        var administrators = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT Id FROM dbo.PilotUsers WHERE InstitutionId = @InstitutionId AND Role = 'IbmProgramAdministrator';
            """, new { institutionId }, transaction, cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction, administrators, mentorId, "MentorParticipationChanged",
            $"{current.MentorName} {ParticipationChanges.Describe(change)}.", now, cancellationToken);

        // Notify mentees when their mentor returns from leave so they know the mentorship has resumed.
        if (change == ParticipationChanges.Return)
        {
            var menteeIds = await connection.QueryAsync<Guid>(new CommandDefinition("""
                SELECT menteeProfile.UserId
                FROM dbo.MentorAssignments assignment
                JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
                WHERE assignment.MentorId = @MentorId AND assignment.EndedAt IS NULL;
                """, new { mentorId }, transaction, cancellationToken: cancellationToken));
            await notifications.AddAsync(connection, transaction, menteeIds, mentorId, "MentorReturned",
                $"Your mentor {current.MentorName} has returned and your mentorship has resumed.", now, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new(OffboardingResult.Saved,
            await ReadParticipationAsync(mentorId, institutionId, cancellationToken));
    }

    // Pausing keeps the assignment current, so the mentee keeps one mentor and the mentor keeps the slot.
    public Task<OffboardingOutcome<AffectedMentee>> PauseAsync(Guid assignmentId, Guid institutionId,
        Guid administratorId, CancellationToken cancellationToken) =>
        RespondAsync(assignmentId, institutionId, administratorId, "MentorAssignmentPaused",
            "Your mentorship is paused while your mentor is away. An IBM Program Administrator will follow up.",
            assignment => assignment.PausedAt is null ? null : "This assignment is already paused.", """
                UPDATE dbo.MentorAssignments SET PausedAt = @Now, PausedBy = @AdministratorId WHERE Id = @AssignmentId;
                """, cancellationToken);

    // The previous assignment stays current until a transfer closes the case.
    public Task<OffboardingOutcome<AffectedMentee>> OpenCaseAsync(Guid assignmentId, Guid institutionId,
        Guid administratorId, CancellationToken cancellationToken) =>
        RespondAsync(assignmentId, institutionId, administratorId, "ReassignmentCaseOpened",
            "An IBM Program Administrator started finding you a new mentor. Your current assignment stays in place until then.",
            assignment => assignment.CaseId is null ? null : "A reassignment case is already open for this mentee.", """
                INSERT dbo.ReassignmentCases (Id, AssignmentId, InstitutionId, OpenedBy, OpenedAt)
                VALUES (NEWID(), @AssignmentId, @InstitutionId, @AdministratorId, @Now);
                """, cancellationToken);

    // Locks the current assignment and its mentor, requires the mentor to be InActive, applies the response, and
    // tells the mentee without sharing the mentor's reason.
    private async Task<OffboardingOutcome<AffectedMentee>> RespondAsync(Guid assignmentId, Guid institutionId,
        Guid administratorId, string kind, string message, Func<AssignmentRow, string?> refuse, string apply,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var assignment = await connection.QuerySingleOrDefaultAsync<AssignmentRow>(new CommandDefinition("""
            SELECT menteeProfile.UserId AS MenteeId, profile.Status AS MentorStatus, assignment.PausedAt,
                reassignment.Id AS CaseId
            FROM dbo.MentorAssignments assignment WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.MentorProfiles profile WITH (UPDLOCK, HOLDLOCK) ON profile.MentorId = assignment.MentorId
            JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
            LEFT JOIN dbo.ReassignmentCases reassignment WITH (UPDLOCK, HOLDLOCK)
                ON reassignment.AssignmentId = assignment.Id AND reassignment.ClosedAt IS NULL
            WHERE assignment.Id = @AssignmentId AND assignment.InstitutionId = @InstitutionId
                AND assignment.EndedAt IS NULL;
            """, new { assignmentId, institutionId }, transaction, cancellationToken: cancellationToken));
        if (assignment is null)
            return new(OffboardingResult.NotFound);
        if (assignment.MentorStatus != "InActive")
            return new(OffboardingResult.Conflict, Message: "Reassignment can start only when the mentor is InActive.");
        if (refuse(assignment) is { } refusal)
            return new(OffboardingResult.Conflict, Message: refusal);

        var now = time.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition(apply + """

            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@AdministratorId, @Kind, 'Succeeded');
            """, new { assignmentId, institutionId, administratorId, now, kind }, transaction,
            cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction, [assignment.MenteeId], assignmentId, kind, message, now,
            cancellationToken);
        var affected = await connection.QuerySingleAsync<AffectedRow>(new CommandDefinition(AffectedMentees
            + " AND assignment.Id = @AssignmentId;", new { assignmentId, institutionId }, transaction,
            cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return new(OffboardingResult.Saved, affected.ToAffected(now));
    }

    public async Task<OffboardingMentor[]> ListMentorsAsync(Guid institutionId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT profile.MentorId, mentor.UserName AS MentorName, profile.Status,
                profile.ParticipationChange AS Change, latest.Reason, latest.ReportedAt
            FROM dbo.MentorProfiles profile
            JOIN dbo.PilotUsers mentor ON mentor.Id = profile.MentorId AND mentor.InstitutionId = @InstitutionId
            OUTER APPLY (SELECT TOP (1) Reason, ReportedAt FROM dbo.MentorParticipationChanges change
                WHERE change.MentorId = profile.MentorId AND change.Change = profile.ParticipationChange
                ORDER BY change.ReportedAt DESC) latest
            WHERE profile.InstitutionId = @InstitutionId AND profile.Status = 'InActive'
                AND (profile.ParticipationChange IS NOT NULL OR profile.CurrentMenteeCount > 0)
            ORDER BY latest.ReportedAt DESC, profile.MentorId;

            """ + AffectedMentees + """
                AND profile.Status = 'InActive'
            ORDER BY assignment.StartedAt, assignment.Id;
            """, new { institutionId }, cancellationToken: cancellationToken));
        var mentors = (await rows.ReadAsync<MentorRow>()).ToArray();
        var affected = (await rows.ReadAsync<AffectedRow>()).ToLookup(row => row.MentorId);
        var now = time.GetUtcNow();
        return mentors.Select(mentor => new OffboardingMentor(mentor.MentorId, mentor.MentorName, mentor.Status,
            mentor.Change, mentor.Reason, mentor.ReportedAt,
            affected[mentor.MentorId].Select(row => row.ToAffected(now)).ToArray())).ToArray();
    }

    private sealed record AssignmentRow(Guid MenteeId, string MentorStatus, DateTimeOffset? PausedAt, Guid? CaseId);

    private sealed record CurrentRow(string? Change, string MentorName);

    private sealed record MentorRow(Guid MentorId, string MentorName, string Status, string? Change, string? Reason,
        DateTimeOffset? ReportedAt);

    private sealed record AffectedRow(Guid AssignmentId, Guid MentorId, Guid MenteeProfileId, string MenteeName,
        DateTimeOffset StartedAt, DateTimeOffset? PausedAt, Guid? CaseId, DateTimeOffset? OpenedAt)
    {
        public AffectedMentee ToAffected(DateTimeOffset now) => new(AssignmentId, MenteeProfileId, MenteeName, StartedAt,
            PausedAt, CaseId is { } caseId
                ? new(caseId, OpenedAt!.Value, ReassignmentPolicy.DueAt(OpenedAt.Value),
                    ReassignmentPolicy.IsOverdue(OpenedAt.Value, null, now))
                : null);
    }
}
