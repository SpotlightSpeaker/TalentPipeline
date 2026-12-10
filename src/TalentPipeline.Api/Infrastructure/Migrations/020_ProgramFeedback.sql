-- Program feedback invitations. A mentor's program completion invites the mentor and the mentee of each match that
-- was current at completion, one invitation per respondent and match. A mentor without a current match gets one
-- invitation without a match.
CREATE TABLE dbo.ProgramFeedbackInvitations (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ProgramFeedbackInvitations PRIMARY KEY,
    ParticipationChangeId uniqueidentifier NOT NULL REFERENCES dbo.MentorParticipationChanges(Id),
    MentorId uniqueidentifier NOT NULL REFERENCES dbo.MentorProfiles(MentorId),
    AssignmentId uniqueidentifier NULL REFERENCES dbo.MentorAssignments(Id),
    RespondentId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    RespondentRole nvarchar(10) NOT NULL CONSTRAINT CK_ProgramFeedbackInvitations_Role
        CHECK (RespondentRole IN ('Mentor', 'Mentee')),
    QuestionSetVersion nvarchar(20) NOT NULL,
    SentAt datetimeoffset NOT NULL,
    ClosesAt datetimeoffset NOT NULL,
    RemindersSent tinyint NOT NULL CONSTRAINT DF_ProgramFeedbackInvitations_Reminders DEFAULT 0
        CONSTRAINT CK_ProgramFeedbackInvitations_Reminders CHECK (RemindersSent BETWEEN 0 AND 2),
    CompletedAt datetimeoffset NULL,
    -- NULL AssignmentId values compare equal here, so a mentor without a match is invited once per completion.
    CONSTRAINT UQ_ProgramFeedbackInvitations_Respondent UNIQUE (ParticipationChangeId, RespondentId, AssignmentId),
    CONSTRAINT CK_ProgramFeedbackInvitations_Window CHECK (ClosesAt > SentAt)
);

CREATE INDEX IX_ProgramFeedbackInvitations_Respondent ON dbo.ProgramFeedbackInvitations (RespondentId, SentAt DESC);
CREATE INDEX IX_ProgramFeedbackInvitations_Mentor ON dbo.ProgramFeedbackInvitations (MentorId);
CREATE INDEX IX_ProgramFeedbackInvitations_Open ON dbo.ProgramFeedbackInvitations (ClosesAt) WHERE CompletedAt IS NULL;

-- One final response per invitation. MatchSatisfaction is answered only for an invitation with a match.
-- Individual answers stay inside the application.
CREATE TABLE dbo.ProgramFeedbackResponses (
    InvitationId uniqueidentifier NOT NULL CONSTRAINT PK_ProgramFeedbackResponses PRIMARY KEY
        REFERENCES dbo.ProgramFeedbackInvitations(Id),
    SubmittedAt datetimeoffset NOT NULL,
    ProgramRating tinyint NOT NULL CONSTRAINT CK_ProgramFeedbackResponses_Program CHECK (ProgramRating BETWEEN 1 AND 5),
    MatchSatisfaction tinyint NULL CONSTRAINT CK_ProgramFeedbackResponses_Match CHECK (MatchSatisfaction BETWEEN 1 AND 5),
    CareerGoals tinyint NOT NULL CONSTRAINT CK_ProgramFeedbackResponses_Career CHECK (CareerGoals BETWEEN 1 AND 5),
    WouldRecommend bit NOT NULL,
    Comments nvarchar(1000) NULL
);

-- Email outbox: one row per invitation and message kind, so retries cannot create a second delivery.
CREATE TABLE dbo.ProgramFeedbackDeliveries (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ProgramFeedbackDeliveries PRIMARY KEY,
    InvitationId uniqueidentifier NOT NULL REFERENCES dbo.ProgramFeedbackInvitations(Id),
    Kind nvarchar(20) NOT NULL CONSTRAINT CK_ProgramFeedbackDeliveries_Kind
        CHECK (Kind IN ('Invitation', 'Reminder1', 'Reminder2')),
    CreatedAt datetimeoffset NOT NULL,
    SettledAt datetimeoffset NULL,
    Outcome nvarchar(12) NULL CONSTRAINT CK_ProgramFeedbackDeliveries_Outcome CHECK (Outcome IN ('Sent', 'Skipped')),
    CONSTRAINT UQ_ProgramFeedbackDeliveries_Invitation_Kind UNIQUE (InvitationId, Kind),
    CONSTRAINT CK_ProgramFeedbackDeliveries_Settled CHECK ((SettledAt IS NULL AND Outcome IS NULL)
        OR (SettledAt IS NOT NULL AND Outcome IS NOT NULL))
);

CREATE INDEX IX_ProgramFeedbackDeliveries_Pending ON dbo.ProgramFeedbackDeliveries (CreatedAt) WHERE SettledAt IS NULL;

-- A comment that mentions safety, harassment, discrimination, or serious misconduct. Flags are never resolved
-- automatically: only an authorized administrator marks one reviewed.
CREATE TABLE dbo.ProgramFeedbackFlags (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ProgramFeedbackFlags PRIMARY KEY,
    InvitationId uniqueidentifier NOT NULL CONSTRAINT UQ_ProgramFeedbackFlags_Invitation UNIQUE
        REFERENCES dbo.ProgramFeedbackResponses(InvitationId),
    Categories nvarchar(100) NOT NULL,
    FlaggedAt datetimeoffset NOT NULL,
    ReviewedBy uniqueidentifier NULL REFERENCES dbo.PilotUsers(Id),
    ReviewedAt datetimeoffset NULL,
    ReviewNote nvarchar(1000) NULL,
    CONSTRAINT CK_ProgramFeedbackFlags_Review CHECK ((ReviewedBy IS NULL AND ReviewedAt IS NULL)
        OR (ReviewedBy IS NOT NULL AND ReviewedAt IS NOT NULL))
);

CREATE INDEX IX_ProgramFeedbackFlags_Open ON dbo.ProgramFeedbackFlags (FlaggedAt) WHERE ReviewedAt IS NULL;

-- Who opened or changed individual feedback, and when. Identifiers and action codes only, never answers.
CREATE TABLE dbo.FeedbackAccessAudit (
    Id bigint IDENTITY NOT NULL CONSTRAINT PK_FeedbackAccessAudit PRIMARY KEY,
    OccurredAt datetimeoffset NOT NULL,
    AdministratorId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    Action nvarchar(40) NOT NULL CONSTRAINT CK_FeedbackAccessAudit_Action
        CHECK (Action IN ('FlaggedCommentViewed', 'FlaggedCommentReviewed', 'CommentSummaryCreated')),
    SubjectId uniqueidentifier NOT NULL
);

CREATE INDEX IX_FeedbackAccessAudit_Subject ON dbo.FeedbackAccessAudit (SubjectId, OccurredAt);

-- AI comment summaries: themes and sentiment counts only, with the model, the number of comments sent to it, and the
-- number of names, emails, and phone numbers removed first.
CREATE TABLE dbo.ProgramFeedbackSummaries (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ProgramFeedbackSummaries PRIMARY KEY,
    CreatedAt datetimeoffset NOT NULL,
    RequestedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    ModelVersion nvarchar(60) NOT NULL,
    CommentCount int NOT NULL,
    RedactionCount int NOT NULL,
    Themes nvarchar(2000) NOT NULL,
    PositiveCount int NOT NULL,
    NeutralCount int NOT NULL,
    NegativeCount int NOT NULL
);
