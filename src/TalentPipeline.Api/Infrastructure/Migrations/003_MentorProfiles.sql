CREATE TABLE dbo.MentorProfiles (
    MentorId uniqueidentifier NOT NULL CONSTRAINT PK_MentorProfiles PRIMARY KEY
        REFERENCES dbo.PilotUsers(Id),
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    BusinessUnit nvarchar(160) NOT NULL,
    PrimaryMajor nvarchar(160) NOT NULL,
    ProfessionalBackground nvarchar(2000) NOT NULL,
    YearsOfExperience int NULL CONSTRAINT CK_MentorProfiles_Years CHECK (YearsOfExperience BETWEEN 0 AND 60),
    SkillsJson nvarchar(max) NOT NULL CONSTRAINT CK_MentorProfiles_SkillsJson CHECK (ISJSON(SkillsJson) = 1),
    MentoringGoals nvarchar(2000) NOT NULL,
    MentoringDisciplines nvarchar(500) NOT NULL,
    Interests nvarchar(2000) NOT NULL,
    Preferences nvarchar(2000) NOT NULL,
    Location nvarchar(160) NOT NULL,
    SchedulingAvailability nvarchar(500) NOT NULL,
    IsParticipating bit NOT NULL,
    Capacity int NOT NULL CONSTRAINT CK_MentorProfiles_Capacity CHECK (Capacity IN (1, 2)),
    CurrentMenteeCount int NOT NULL CONSTRAINT DF_MentorProfiles_MenteeCount DEFAULT 0,
    CONSTRAINT CK_MentorProfiles_MenteeCount CHECK (CurrentMenteeCount BETWEEN 0 AND Capacity),
    Version rowversion NOT NULL,
    Status AS CONVERT(nvarchar(10), CASE WHEN IsParticipating = 0 THEN 'InActive'
        WHEN CurrentMenteeCount = 2 THEN 'Matched2' WHEN CurrentMenteeCount = 1 THEN 'Matched1'
        ELSE 'UnMatched' END) PERSISTED,
    AvailableSlots AS (CASE WHEN IsParticipating = 1 THEN Capacity - CurrentMenteeCount ELSE 0 END) PERSISTED,
    IsEligible AS CONVERT(bit, CASE WHEN IsParticipating = 1 AND CurrentMenteeCount < Capacity
        THEN 1 ELSE 0 END) PERSISTED
);

CREATE INDEX IX_MentorProfiles_InstitutionEligibility ON dbo.MentorProfiles (InstitutionId, IsEligible);
