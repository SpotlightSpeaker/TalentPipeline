CREATE TABLE dbo.EventFeedbackInvitations (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_EventFeedbackInvitations PRIMARY KEY,
    RegistrationId uniqueidentifier NOT NULL REFERENCES dbo.EventAttendance(RegistrationId),
    EventId uniqueidentifier NOT NULL REFERENCES dbo.PilotEvents(Id),
    RespondentId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    QuestionSetVersion nvarchar(20) NOT NULL,
    SentAt datetimeoffset NOT NULL,
    ClosesAt datetimeoffset NOT NULL,
    RemindersSent tinyint NOT NULL CONSTRAINT DF_EventFeedbackInvitations_Reminders DEFAULT 0
        CONSTRAINT CK_EventFeedbackInvitations_Reminders CHECK (RemindersSent BETWEEN 0 AND 2),
    CompletedAt datetimeoffset NULL,
    CONSTRAINT UQ_EventFeedbackInvitations_Registration UNIQUE (RegistrationId),
    CONSTRAINT CK_EventFeedbackInvitations_Window CHECK (ClosesAt > SentAt)
);

CREATE INDEX IX_EventFeedbackInvitations_Respondent ON dbo.EventFeedbackInvitations (RespondentId, SentAt DESC);
CREATE INDEX IX_EventFeedbackInvitations_Open ON dbo.EventFeedbackInvitations (ClosesAt) WHERE CompletedAt IS NULL;

-- One response per invitation. Individual answers stay inside the application.
CREATE TABLE dbo.EventFeedbackResponses (
    InvitationId uniqueidentifier NOT NULL CONSTRAINT PK_EventFeedbackResponses PRIMARY KEY
        REFERENCES dbo.EventFeedbackInvitations(Id),
    SubmittedAt datetimeoffset NOT NULL,
    EventQuality tinyint NOT NULL CONSTRAINT CK_EventFeedbackResponses_EventQuality CHECK (EventQuality BETWEEN 1 AND 5),
    SpeakerQuality tinyint NOT NULL CONSTRAINT CK_EventFeedbackResponses_SpeakerQuality CHECK (SpeakerQuality BETWEEN 1 AND 5),
    Relevance tinyint NOT NULL CONSTRAINT CK_EventFeedbackResponses_Relevance CHECK (Relevance BETWEEN 1 AND 5),
    MostUseful nvarchar(1000) NULL,
    Improvements nvarchar(1000) NULL
);

-- Email outbox: one row per invitation and message kind, so retries cannot create a second delivery.
CREATE TABLE dbo.EventFeedbackDeliveries (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_EventFeedbackDeliveries PRIMARY KEY,
    InvitationId uniqueidentifier NOT NULL REFERENCES dbo.EventFeedbackInvitations(Id),
    Kind nvarchar(20) NOT NULL CONSTRAINT CK_EventFeedbackDeliveries_Kind
        CHECK (Kind IN ('Invitation', 'Reminder1', 'Reminder2')),
    CreatedAt datetimeoffset NOT NULL,
    SettledAt datetimeoffset NULL,
    Outcome nvarchar(12) NULL CONSTRAINT CK_EventFeedbackDeliveries_Outcome CHECK (Outcome IN ('Sent', 'Skipped')),
    CONSTRAINT UQ_EventFeedbackDeliveries_Invitation_Kind UNIQUE (InvitationId, Kind),
    CONSTRAINT CK_EventFeedbackDeliveries_Settled CHECK ((SettledAt IS NULL AND Outcome IS NULL) OR (SettledAt IS NOT NULL AND Outcome IS NOT NULL))
);

CREATE INDEX IX_EventFeedbackDeliveries_Pending ON dbo.EventFeedbackDeliveries (CreatedAt) WHERE SettledAt IS NULL;
