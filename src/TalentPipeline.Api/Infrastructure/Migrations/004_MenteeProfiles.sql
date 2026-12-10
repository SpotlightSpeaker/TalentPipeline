CREATE TABLE dbo.MenteeProfiles (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MenteeProfiles PRIMARY KEY,
    UserId uniqueidentifier NOT NULL CONSTRAINT UQ_MenteeProfiles_UserId UNIQUE REFERENCES dbo.PilotUsers(Id),
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    LatestUploadId uniqueidentifier NULL,
    ApprovedUploadId uniqueidentifier NULL,
    ApprovedAt datetimeoffset NULL,
    ApprovedEvidence nvarchar(max) NULL,
    CONSTRAINT CK_MenteeProfiles_Approval CHECK (
        (ApprovedUploadId IS NULL AND ApprovedAt IS NULL AND ApprovedEvidence IS NULL)
        OR (ApprovedUploadId IS NOT NULL AND ApprovedAt IS NOT NULL AND ApprovedEvidence IS NOT NULL AND ISJSON(ApprovedEvidence) = 1)
    )
);

CREATE TABLE dbo.MenteeResumeUploads (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MenteeResumeUploads PRIMARY KEY,
    ProfileId uniqueidentifier NOT NULL REFERENCES dbo.MenteeProfiles(Id),
    FileFormat varchar(4) NOT NULL CONSTRAINT CK_MenteeResumeUploads_Format CHECK (FileFormat IN ('pdf', 'docx', 'txt')),
    Status varchar(20) NOT NULL CONSTRAINT CK_MenteeResumeUploads_Status CHECK
        (Status IN ('Processing', 'ReadyForReview', 'NeedsReplacement', 'Approved', 'Superseded')),
    SubmittedAt datetimeoffset NOT NULL CONSTRAINT DF_MenteeResumeUploads_SubmittedAt DEFAULT SYSUTCDATETIME(),
    ProcessedAt datetimeoffset NULL,
    EngineVersion varchar(60) NULL,
    FailureReason varchar(40) NULL,
    DraftRevision int NOT NULL CONSTRAINT DF_MenteeResumeUploads_Revision DEFAULT 1,
    DraftEvidence nvarchar(max) NULL,
    CONSTRAINT CK_MenteeResumeUploads_Draft CHECK (DraftEvidence IS NULL OR ISJSON(DraftEvidence) = 1)
);

CREATE TABLE dbo.MenteeResumeUploadPayloads (
    UploadId uniqueidentifier NOT NULL CONSTRAINT PK_MenteeResumeUploadPayloads PRIMARY KEY
        REFERENCES dbo.MenteeResumeUploads(Id) ON DELETE CASCADE,
    Ciphertext varbinary(max) NOT NULL
);

CREATE INDEX IX_MenteeResumeUploads_Recovery ON dbo.MenteeResumeUploads (Status, SubmittedAt);
