using Dapper;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Contacts;

// Returns only the contacts the caller may see. Participants see their current matches: an assignment is current
// while it has no EndedAt, so ending it removes the address from both sides. A University Administrator sees the
// participants of their own institution and an IBM Program Administrator sees the participants of every program
// institution. Administrator accounts are not listed.
internal sealed class ContactDirectoryStore(SqlConnectionFactory connections)
{
    private const string CurrentMatches = """
        SELECT mentor.Id AS UserId, mentor.UserName AS Name, mentor.Role, mentor.Email,
            'CurrentMentor' AS Relationship
        FROM dbo.MentorAssignments assignment
        JOIN dbo.MenteeProfiles profile ON profile.Id = assignment.MenteeProfileId
        JOIN dbo.PilotUsers mentor ON mentor.Id = assignment.MentorId
        WHERE assignment.EndedAt IS NULL AND profile.UserId = @CallerId
          AND assignment.InstitutionId = @InstitutionId
        UNION ALL
        SELECT mentee.Id, mentee.UserName, mentee.Role, mentee.Email, 'CurrentMentee'
        FROM dbo.MentorAssignments assignment
        JOIN dbo.MenteeProfiles profile ON profile.Id = assignment.MenteeProfileId
        JOIN dbo.PilotUsers mentee ON mentee.Id = profile.UserId
        WHERE assignment.EndedAt IS NULL AND assignment.MentorId = @CallerId
          AND assignment.InstitutionId = @InstitutionId
        """;

    private const string InstitutionParticipants = """
        SELECT participant.Id AS UserId, participant.UserName AS Name, participant.Role, participant.Email,
            CAST(NULL AS nvarchar(20)) AS Relationship
        FROM dbo.PilotUsers participant
        WHERE participant.Role IN ('Student', 'Mentor') AND participant.InstitutionId = @InstitutionId
        """;

    private const string ProgramParticipants = """
        SELECT participant.Id AS UserId, participant.UserName AS Name, participant.Role, participant.Email,
            CAST(NULL AS nvarchar(20)) AS Relationship
        FROM dbo.PilotUsers participant
        WHERE participant.Role IN ('Student', 'Mentor')
        """;

    public Task<DirectoryContact[]> ListAsync(Guid callerId, string callerRole, Guid institutionId,
        CancellationToken cancellationToken) =>
        QueryAsync(callerId, callerRole, institutionId, null, cancellationToken);

    public async Task<DirectoryContact?> ReadAsync(Guid callerId, string callerRole, Guid institutionId, Guid userId,
        CancellationToken cancellationToken) =>
        (await QueryAsync(callerId, callerRole, institutionId, userId, cancellationToken)).SingleOrDefault();

    private async Task<DirectoryContact[]> QueryAsync(Guid callerId, string callerRole, Guid institutionId,
        Guid? userId, CancellationToken cancellationToken)
    {
        var visible = callerRole switch
        {
            PilotRoles.Student or PilotRoles.Mentor => CurrentMatches,
            PilotRoles.UniversityAdministrator => InstitutionParticipants,
            PilotRoles.IbmProgramAdministrator => ProgramParticipants,
            _ => null
        };
        if (visible is null)
            return [];

        await using var connection = await connections.OpenAsync(cancellationToken);
        var contacts = await connection.QueryAsync<DirectoryContact>(new CommandDefinition($"""
            SELECT * FROM ({visible}) contact
            WHERE @UserId IS NULL OR contact.UserId = @UserId
            ORDER BY contact.Name, contact.UserId
            """, new { CallerId = callerId, InstitutionId = institutionId, UserId = userId },
            cancellationToken: cancellationToken));
        return contacts.ToArray();
    }
}
