-- Figures that describe the program at refresh time rather than activity on a day, such as current matches and open
-- reassignment cases. Date filters do not apply to them; the role filter and suppression do.
CREATE TABLE dbo.AnalyticsSnapshotStatus (
    SnapshotId uniqueidentifier NOT NULL REFERENCES dbo.AnalyticsSnapshots(Id) ON DELETE CASCADE,
    Metric varchar(40) NOT NULL,
    Role nvarchar(40) NOT NULL,
    [Count] int NOT NULL CONSTRAINT CK_AnalyticsSnapshotStatus_Count CHECK ([Count] > 0),
    CONSTRAINT PK_AnalyticsSnapshotStatus PRIMARY KEY (SnapshotId, Metric, Role)
);

-- Survey ratings as daily response counts and score totals per respondent role, so averages filter and suppress
-- like counts. Individual answers never enter the snapshot.
CREATE TABLE dbo.AnalyticsSnapshotRatings (
    SnapshotId uniqueidentifier NOT NULL REFERENCES dbo.AnalyticsSnapshots(Id) ON DELETE CASCADE,
    Metric varchar(40) NOT NULL,
    Role nvarchar(40) NOT NULL,
    [Day] date NOT NULL,
    Responses int NOT NULL CONSTRAINT CK_AnalyticsSnapshotRatings_Responses CHECK (Responses > 0),
    Total int NOT NULL,
    CONSTRAINT PK_AnalyticsSnapshotRatings PRIMARY KEY (SnapshotId, Metric, Role, [Day])
);

-- Each standard AI summary: who asked, which refresh and filter it described, the model, and how many figures it
-- received and how many were withheld. The figures themselves are not stored.
CREATE TABLE dbo.AnalyticsSummaries (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_AnalyticsSummaries PRIMARY KEY,
    CreatedAt datetimeoffset NOT NULL,
    RequestedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    RefreshedAt datetimeoffset NOT NULL,
    RoleFilter nvarchar(40) NULL,
    FromFilter date NULL,
    ToFilter date NULL,
    ModelVersion nvarchar(60) NOT NULL,
    FigureCount int NOT NULL,
    WithheldCount int NOT NULL
);
