CREATE TABLE dbo.PilotEvents (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_PilotEvents PRIMARY KEY,
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    CreatedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    Title nvarchar(160) NOT NULL,
    Description nvarchar(2000) NOT NULL,
    StartsAt datetimeoffset NOT NULL,
    EndsAt datetimeoffset NOT NULL,
    Status nvarchar(20) NOT NULL CONSTRAINT CK_PilotEvents_Status CHECK (Status IN ('Draft', 'Published', 'Cancelled')),
    CONSTRAINT CK_PilotEvents_Dates CHECK (EndsAt > StartsAt)
);

CREATE INDEX IX_PilotEvents_Institution_Status_Start ON dbo.PilotEvents (InstitutionId, Status, StartsAt);

CREATE TABLE dbo.EventRegistrations (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_EventRegistrations PRIMARY KEY,
    EventId uniqueidentifier NOT NULL REFERENCES dbo.PilotEvents(Id),
    ParticipantId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    Status nvarchar(20) NOT NULL CONSTRAINT CK_EventRegistrations_Status CHECK (Status IN ('Registered', 'Cancelled')),
    RegisteredAt datetimeoffset NOT NULL,
    CancelledAt datetimeoffset NULL,
    CONSTRAINT UQ_EventRegistrations_Event_Participant UNIQUE (EventId, ParticipantId),
    CONSTRAINT CK_EventRegistrations_Cancellation CHECK (
        (Status = 'Registered' AND CancelledAt IS NULL) OR (Status = 'Cancelled' AND CancelledAt IS NOT NULL)
    )
);

CREATE TABLE dbo.InAppNotifications (
    Id bigint IDENTITY NOT NULL CONSTRAINT PK_InAppNotifications PRIMARY KEY,
    RecipientId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    SubjectId uniqueidentifier NOT NULL,
    Kind nvarchar(50) NOT NULL,
    Message nvarchar(500) NOT NULL,
    CreatedAt datetimeoffset NOT NULL
);

CREATE INDEX IX_InAppNotifications_Recipient_Created ON dbo.InAppNotifications (RecipientId, CreatedAt DESC, Id DESC);
