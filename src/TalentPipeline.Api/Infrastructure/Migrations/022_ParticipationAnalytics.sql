IF COL_LENGTH('dbo.PilotUsers', 'RegisteredAt') IS NULL
BEGIN
    -- Accounts created before this migration take the migration time as their registration date.
    ALTER TABLE dbo.PilotUsers ADD RegisteredAt datetimeoffset NOT NULL
        CONSTRAINT DF_PilotUsers_RegisteredAt DEFAULT SYSUTCDATETIME();
END;

-- Each refresh stores raw daily counts per metric and participant role. Reports filter and suppress at read time,
-- so every view of one refresh shows the same figures however the source tables change afterwards.
CREATE TABLE dbo.AnalyticsSnapshots (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_AnalyticsSnapshots PRIMARY KEY NONCLUSTERED,
    Sequence bigint IDENTITY NOT NULL,
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    RefreshedAt datetimeoffset NOT NULL,
    [Trigger] varchar(10) NOT NULL CONSTRAINT CK_AnalyticsSnapshots_Trigger CHECK ([Trigger] IN ('Manual', 'Scheduled'))
);
CREATE UNIQUE CLUSTERED INDEX IX_AnalyticsSnapshots_Institution ON dbo.AnalyticsSnapshots (InstitutionId, Sequence);

CREATE TABLE dbo.AnalyticsSnapshotCounts (
    SnapshotId uniqueidentifier NOT NULL REFERENCES dbo.AnalyticsSnapshots(Id) ON DELETE CASCADE,
    Metric varchar(40) NOT NULL,
    Role nvarchar(40) NOT NULL,
    [Day] date NOT NULL,
    EventId uniqueidentifier NULL,
    [Count] int NOT NULL CONSTRAINT CK_AnalyticsSnapshotCounts_Count CHECK ([Count] > 0)
);
CREATE CLUSTERED INDEX IX_AnalyticsSnapshotCounts_Snapshot ON dbo.AnalyticsSnapshotCounts (SnapshotId, Metric);

CREATE TABLE dbo.AnalyticsSnapshotEvents (
    SnapshotId uniqueidentifier NOT NULL REFERENCES dbo.AnalyticsSnapshots(Id) ON DELETE CASCADE,
    EventId uniqueidentifier NOT NULL,
    Title nvarchar(160) NOT NULL,
    StartsAt datetimeoffset NOT NULL,
    CONSTRAINT PK_AnalyticsSnapshotEvents PRIMARY KEY (SnapshotId, EventId)
);
