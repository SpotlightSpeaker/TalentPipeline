CREATE TABLE dbo.MatchRequests (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MatchRequests PRIMARY KEY,
    MenteeProfileId uniqueidentifier NOT NULL CONSTRAINT UQ_MatchRequests_Profile UNIQUE
        REFERENCES dbo.MenteeProfiles(Id),
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    RequestedAt datetimeoffset NOT NULL CONSTRAINT DF_MatchRequests_RequestedAt DEFAULT SYSUTCDATETIME(),
    LatestRankingId uniqueidentifier NULL
);

CREATE INDEX IX_MatchRequests_InstitutionDate ON dbo.MatchRequests (InstitutionId, RequestedAt, Id);

CREATE TABLE dbo.MentorRankings (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MentorRankings PRIMARY KEY,
    RequestId uniqueidentifier NOT NULL REFERENCES dbo.MatchRequests(Id),
    FormulaVersion nvarchar(60) NOT NULL,
    WeightsJson nvarchar(max) NOT NULL CONSTRAINT CK_MentorRankings_Weights CHECK (ISJSON(WeightsJson) = 1),
    FreshnessHash binary(32) NOT NULL,
    CreatedAt datetimeoffset NOT NULL CONSTRAINT DF_MentorRankings_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_MentorRankings_RequestAndId UNIQUE (RequestId, Id)
);

ALTER TABLE dbo.MatchRequests ADD CONSTRAINT FK_MatchRequests_LatestRanking
    FOREIGN KEY (Id, LatestRankingId) REFERENCES dbo.MentorRankings(RequestId, Id);

CREATE TABLE dbo.MentorRankingCandidates (
    RankingId uniqueidentifier NOT NULL REFERENCES dbo.MentorRankings(Id),
    MentorId uniqueidentifier NOT NULL REFERENCES dbo.MentorProfiles(MentorId),
    Rank int NOT NULL CONSTRAINT CK_MentorRankingCandidates_Rank CHECK (Rank BETWEEN 1 AND 3),
    Score decimal(5,2) NOT NULL CONSTRAINT CK_MentorRankingCandidates_Score CHECK (Score BETWEEN 0 AND 100),
    FactorsJson nvarchar(max) NOT NULL CONSTRAINT CK_MentorRankingCandidates_Factors CHECK (ISJSON(FactorsJson) = 1),
    CONSTRAINT PK_MentorRankingCandidates PRIMARY KEY (RankingId, MentorId),
    CONSTRAINT UQ_MentorRankingCandidates_Rank UNIQUE (RankingId, Rank)
);
