-- A mentee's request that their current mentor refer them for one saved or applied-to opportunity.
-- Open statuses are pending, more_info_requested, and approved; ClosedAt is set when the request reaches
-- referral_submitted, declined, withdrawn, or expired.
CREATE TABLE dbo.ReferralRequests (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ReferralRequests PRIMARY KEY,
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    ApplicationId uniqueidentifier NOT NULL REFERENCES dbo.OpportunityApplications(Id),
    OpportunityId uniqueidentifier NOT NULL REFERENCES dbo.Opportunities(Id),
    MenteeId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    MentorId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    AssignmentId uniqueidentifier NOT NULL REFERENCES dbo.MentorAssignments(Id),
    Status varchar(30) NOT NULL CONSTRAINT CK_ReferralRequests_Status CHECK (Status IN
        ('pending', 'more_info_requested', 'approved', 'referral_submitted', 'declined', 'withdrawn', 'expired')),
    Note nvarchar(1000) NOT NULL,
    MatchFactorJson nvarchar(max) NOT NULL CONSTRAINT CK_ReferralRequests_MatchFactor CHECK (ISJSON(MatchFactorJson) = 1),
    DeclineReason varchar(40) NULL,
    CreatedAt datetimeoffset NOT NULL,
    RespondedAt datetimeoffset NULL,
    SubmittedAt datetimeoffset NULL,
    ClosedAt datetimeoffset NULL,
    CONSTRAINT CK_ReferralRequests_Closed CHECK (
        (ClosedAt IS NULL AND Status IN ('pending', 'more_info_requested', 'approved'))
        OR (ClosedAt IS NOT NULL AND Status IN ('referral_submitted', 'declined', 'withdrawn', 'expired')))
);

-- One open request per mentee and opportunity.
CREATE UNIQUE INDEX UQ_ReferralRequests_OpenOpportunity ON dbo.ReferralRequests (MenteeId, OpportunityId)
    WHERE ClosedAt IS NULL;
CREATE INDEX IX_ReferralRequests_Mentee ON dbo.ReferralRequests (MenteeId, CreatedAt);
CREATE INDEX IX_ReferralRequests_Mentor ON dbo.ReferralRequests (MentorId, CreatedAt);
CREATE INDEX IX_ReferralRequests_Status ON dbo.ReferralRequests (InstitutionId, Status);

-- Every decision and message on a request. Status is the request's status after the event.
CREATE TABLE dbo.ReferralRequestHistory (
    Id bigint IDENTITY NOT NULL CONSTRAINT PK_ReferralRequestHistory PRIMARY KEY,
    RequestId uniqueidentifier NOT NULL REFERENCES dbo.ReferralRequests(Id),
    Event varchar(30) NOT NULL,
    Status varchar(30) NOT NULL,
    ActorId uniqueidentifier NULL REFERENCES dbo.PilotUsers(Id),
    Message nvarchar(1000) NULL,
    OccurredAt datetimeoffset NOT NULL
);
CREATE INDEX IX_ReferralRequestHistory_Request ON dbo.ReferralRequestHistory (RequestId, Id);

-- The resume shared with a request. The metadata row outlives the encrypted payload so history stays intact.
CREATE TABLE dbo.ReferralAttachments (
    RequestId uniqueidentifier NOT NULL CONSTRAINT PK_ReferralAttachments PRIMARY KEY
        REFERENCES dbo.ReferralRequests(Id),
    FileFormat varchar(4) NOT NULL CONSTRAINT CK_ReferralAttachments_Format CHECK (FileFormat IN ('pdf', 'docx')),
    SizeBytes int NOT NULL,
    UploadedAt datetimeoffset NOT NULL,
    DeletedAt datetimeoffset NULL,
    DeletionReason varchar(20) NULL CONSTRAINT CK_ReferralAttachments_Deletion CHECK (DeletionReason IN ('mentee', 'retention')),
    CONSTRAINT CK_ReferralAttachments_Deleted CHECK ((DeletedAt IS NULL AND DeletionReason IS NULL)
        OR (DeletedAt IS NOT NULL AND DeletionReason IS NOT NULL))
);
CREATE INDEX IX_ReferralAttachments_Retained ON dbo.ReferralAttachments (RequestId) WHERE DeletedAt IS NULL;

CREATE TABLE dbo.ReferralAttachmentPayloads (
    RequestId uniqueidentifier NOT NULL CONSTRAINT PK_ReferralAttachmentPayloads PRIMARY KEY
        REFERENCES dbo.ReferralAttachments(RequestId),
    Ciphertext varbinary(max) NOT NULL
);
