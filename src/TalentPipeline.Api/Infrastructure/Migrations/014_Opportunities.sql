CREATE TABLE dbo.Opportunities (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_Opportunities PRIMARY KEY,
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    CreatedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    Source varchar(10) NOT NULL CONSTRAINT CK_Opportunities_Source CHECK (Source IN ('program', 'private')),
    Status varchar(10) NOT NULL CONSTRAINT CK_Opportunities_Status CHECK (Status IN ('open', 'closed')),
    Title nvarchar(180) NOT NULL,
    Type varchar(12) NOT NULL CONSTRAINT CK_Opportunities_Type CHECK (Type IN ('internship', 'co-op', 'full-time')),
    BusinessUnit nvarchar(160) NOT NULL,
    Location nvarchar(160) NOT NULL,
    WorkMode varchar(8) NULL CONSTRAINT CK_Opportunities_WorkMode CHECK (WorkMode IN ('on-site', 'hybrid', 'remote')),
    Term nvarchar(80) NOT NULL,
    Deadline date NULL,
    PostingUrl nvarchar(2048) NOT NULL,
    NormalizedUrlHash binary(32) NOT NULL,
    RequisitionId nvarchar(100) NULL,
    Description nvarchar(max) NOT NULL,
    InterestTagsJson nvarchar(max) NOT NULL CONSTRAINT CK_Opportunities_InterestTags CHECK (ISJSON(InterestTagsJson) = 1),
    Version bigint NOT NULL CONSTRAINT DF_Opportunities_Version DEFAULT 1,
    CreatedAt datetimeoffset NOT NULL CONSTRAINT DF_Opportunities_CreatedAt DEFAULT SYSUTCDATETIME(),
    UpdatedAt datetimeoffset NOT NULL CONSTRAINT DF_Opportunities_UpdatedAt DEFAULT SYSUTCDATETIME()
);

CREATE UNIQUE INDEX UQ_Opportunities_ProgramUrl ON dbo.Opportunities (InstitutionId, NormalizedUrlHash)
    WHERE Source = 'program';
CREATE UNIQUE INDEX UQ_Opportunities_ProgramRequisition ON dbo.Opportunities (InstitutionId, RequisitionId)
    WHERE Source = 'program' AND RequisitionId IS NOT NULL;
CREATE UNIQUE INDEX UQ_Opportunities_PrivateUrl ON dbo.Opportunities (InstitutionId, CreatedBy, NormalizedUrlHash)
    WHERE Source = 'private';
CREATE UNIQUE INDEX UQ_Opportunities_PrivateRequisition ON dbo.Opportunities (InstitutionId, CreatedBy, RequisitionId)
    WHERE Source = 'private' AND RequisitionId IS NOT NULL;
CREATE INDEX IX_Opportunities_Board ON dbo.Opportunities (InstitutionId, Source, Status, Deadline);

CREATE TABLE dbo.OpportunityQualifications (
    OpportunityId uniqueidentifier NOT NULL REFERENCES dbo.Opportunities(Id),
    Label nvarchar(150) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Priority varchar(10) NOT NULL CONSTRAINT CK_OpportunityQualifications_Priority CHECK (Priority IN ('required', 'preferred')),
    NeedsReview bit NOT NULL,
    IsConfirmed bit NOT NULL,
    CONSTRAINT PK_OpportunityQualifications PRIMARY KEY (OpportunityId, Label)
);

CREATE TABLE dbo.OpportunityApplications (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_OpportunityApplications PRIMARY KEY,
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    MenteeId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    OpportunityId uniqueidentifier NOT NULL REFERENCES dbo.Opportunities(Id),
    Status varchar(30) NOT NULL,
    AppliedAt datetimeoffset NULL,
    UpdatedAt datetimeoffset NOT NULL,
    CONSTRAINT UQ_OpportunityApplications_MenteeOpportunity UNIQUE (MenteeId, OpportunityId)
);
CREATE INDEX IX_OpportunityApplications_Confirmed ON dbo.OpportunityApplications (InstitutionId, AppliedAt)
    WHERE AppliedAt IS NOT NULL;

CREATE TABLE dbo.OpportunityApplicationHistory (
    Id bigint IDENTITY NOT NULL CONSTRAINT PK_OpportunityApplicationHistory PRIMARY KEY,
    ApplicationId uniqueidentifier NOT NULL REFERENCES dbo.OpportunityApplications(Id),
    Status varchar(30) NOT NULL,
    OccurredAt datetimeoffset NOT NULL
);
CREATE INDEX IX_OpportunityApplicationHistory_Application ON dbo.OpportunityApplicationHistory (ApplicationId, Id);
