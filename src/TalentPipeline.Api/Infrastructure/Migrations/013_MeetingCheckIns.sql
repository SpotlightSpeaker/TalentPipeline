-- A held mentorship meeting, identified by its match (assignment) and reported meeting time to the minute.
-- Either participant may report it; a report by the other participant confirms it.
CREATE TABLE dbo.MentorshipMeetings (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MentorshipMeetings PRIMARY KEY,
    AssignmentId uniqueidentifier NOT NULL REFERENCES dbo.MentorAssignments(Id),
    HeldAt datetimeoffset NOT NULL,
    ReportedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    ReportedAt datetimeoffset NOT NULL,
    ConfirmedBy uniqueidentifier NULL REFERENCES dbo.PilotUsers(Id),
    ConfirmedAt datetimeoffset NULL,
    CONSTRAINT UQ_MentorshipMeetings_Assignment_HeldAt UNIQUE (AssignmentId, HeldAt),
    CONSTRAINT CK_MentorshipMeetings_Minute CHECK (DATEPART(second, HeldAt) = 0 AND DATEPART(nanosecond, HeldAt) = 0),
    CONSTRAINT CK_MentorshipMeetings_Confirmation CHECK (
        (ConfirmedBy IS NULL AND ConfirmedAt IS NULL)
        OR (ConfirmedBy IS NOT NULL AND ConfirmedAt IS NOT NULL AND ConfirmedBy <> ReportedBy))
);

-- One check-in survey per meeting, always addressed to the mentee.
CREATE TABLE dbo.MeetingFeedbackInvitations (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MeetingFeedbackInvitations PRIMARY KEY,
    MeetingId uniqueidentifier NOT NULL REFERENCES dbo.MentorshipMeetings(Id),
    AssignmentId uniqueidentifier NOT NULL REFERENCES dbo.MentorAssignments(Id),
    RespondentId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    QuestionSetVersion nvarchar(20) NOT NULL,
    SentAt datetimeoffset NOT NULL,
    ClosesAt datetimeoffset NOT NULL,
    RemindersSent tinyint NOT NULL CONSTRAINT DF_MeetingFeedbackInvitations_Reminders DEFAULT 0
        CONSTRAINT CK_MeetingFeedbackInvitations_Reminders CHECK (RemindersSent BETWEEN 0 AND 2),
    CompletedAt datetimeoffset NULL,
    CONSTRAINT UQ_MeetingFeedbackInvitations_Meeting UNIQUE (MeetingId),
    CONSTRAINT CK_MeetingFeedbackInvitations_Window CHECK (ClosesAt > SentAt)
);

CREATE INDEX IX_MeetingFeedbackInvitations_Respondent ON dbo.MeetingFeedbackInvitations (RespondentId, SentAt DESC);
CREATE INDEX IX_MeetingFeedbackInvitations_Open ON dbo.MeetingFeedbackInvitations (ClosesAt) WHERE CompletedAt IS NULL;

-- One final response per invitation. Individual answers stay inside the application.
CREATE TABLE dbo.MeetingFeedbackResponses (
    InvitationId uniqueidentifier NOT NULL CONSTRAINT PK_MeetingFeedbackResponses PRIMARY KEY
        REFERENCES dbo.MeetingFeedbackInvitations(Id),
    SubmittedAt datetimeoffset NOT NULL,
    MeetingValue tinyint NOT NULL CONSTRAINT CK_MeetingFeedbackResponses_Value CHECK (MeetingValue BETWEEN 1 AND 5),
    GoalsAchieved nvarchar(6) NOT NULL CONSTRAINT CK_MeetingFeedbackResponses_Goals
        CHECK (GoalsAchieved IN ('Yes', 'Partly', 'No')),
    NextActionsDefined bit NOT NULL,
    Notes nvarchar(1000) NULL
);

-- Email outbox: one row per invitation and message kind, so retries cannot create a second delivery.
CREATE TABLE dbo.MeetingFeedbackDeliveries (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MeetingFeedbackDeliveries PRIMARY KEY,
    InvitationId uniqueidentifier NOT NULL REFERENCES dbo.MeetingFeedbackInvitations(Id),
    Kind nvarchar(20) NOT NULL CONSTRAINT CK_MeetingFeedbackDeliveries_Kind
        CHECK (Kind IN ('Invitation', 'Reminder1', 'Reminder2')),
    CreatedAt datetimeoffset NOT NULL,
    SettledAt datetimeoffset NULL,
    Outcome nvarchar(12) NULL CONSTRAINT CK_MeetingFeedbackDeliveries_Outcome CHECK (Outcome IN ('Sent', 'Skipped')),
    CONSTRAINT UQ_MeetingFeedbackDeliveries_Invitation_Kind UNIQUE (InvitationId, Kind),
    CONSTRAINT CK_MeetingFeedbackDeliveries_Settled CHECK ((SettledAt IS NULL AND Outcome IS NULL) OR (SettledAt IS NOT NULL AND Outcome IS NOT NULL))
);

CREATE INDEX IX_MeetingFeedbackDeliveries_Pending ON dbo.MeetingFeedbackDeliveries (CreatedAt) WHERE SettledAt IS NULL;
