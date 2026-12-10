-- Published mentor scoring versions. Rankings copy the version name and weights they were scored with, so a
-- later version never rewrites the scoring context of an existing recommendation.
CREATE TABLE dbo.ScoringVersions (
    Number int NOT NULL CONSTRAINT PK_ScoringVersions PRIMARY KEY
        CONSTRAINT CK_ScoringVersions_Number CHECK (Number > 0),
    Version nvarchar(60) NOT NULL CONSTRAINT UQ_ScoringVersions_Version UNIQUE,
    SkillsAlignment int NOT NULL CONSTRAINT CK_ScoringVersions_Skills CHECK (SkillsAlignment BETWEEN 0 AND 100),
    CareerAndMentoringGoals int NOT NULL CONSTRAINT CK_ScoringVersions_Goals CHECK (CareerAndMentoringGoals BETWEEN 0 AND 100),
    ProfessionalBackground int NOT NULL
        CONSTRAINT CK_ScoringVersions_Background CHECK (ProfessionalBackground BETWEEN 0 AND 100),
    Experience int NOT NULL CONSTRAINT CK_ScoringVersions_Experience CHECK (Experience BETWEEN 0 AND 100),
    Interests int NOT NULL CONSTRAINT CK_ScoringVersions_Interests CHECK (Interests BETWEEN 0 AND 100),
    PublishedAt datetimeoffset NOT NULL CONSTRAINT DF_ScoringVersions_PublishedAt DEFAULT SYSUTCDATETIME(),
    PublishedBy uniqueidentifier NULL REFERENCES dbo.PilotUsers(Id),
    CONSTRAINT CK_ScoringVersions_Total
        CHECK (SkillsAlignment + CareerAndMentoringGoals + ProfessionalBackground + Experience + Interests = 100)
);

-- The agreed pilot weights, which ticket 05 rankings were scored with.
INSERT dbo.ScoringVersions (Number, Version, SkillsAlignment, CareerAndMentoringGoals, ProfessionalBackground,
    Experience, Interests)
VALUES (1, 'pilot-v1', 20, 20, 25, 25, 10);
