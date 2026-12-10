-- Mentees are UnMatched until assigned and Matched1 while they have a current mentor.
ALTER TABLE dbo.MenteeProfiles ADD MatchStatus nvarchar(10) NOT NULL
    CONSTRAINT DF_MenteeProfiles_MatchStatus DEFAULT 'UnMatched'
    CONSTRAINT CK_MenteeProfiles_MatchStatus CHECK (MatchStatus IN ('UnMatched', 'Matched1', 'InActive'));

-- Every administrator decision on a ranking: an assignment or leaving the mentee UnMatched.
CREATE TABLE dbo.MatchDecisions (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MatchDecisions PRIMARY KEY,
    RequestId uniqueidentifier NOT NULL,
    RankingId uniqueidentifier NOT NULL,
    Outcome nvarchar(20) NOT NULL CONSTRAINT CK_MatchDecisions_Outcome CHECK (Outcome IN ('Assigned', 'LeftUnmatched')),
    MentorId uniqueidentifier NULL,
    Reason nvarchar(1000) NULL,
    DecidedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    DecidedAt datetimeoffset NOT NULL CONSTRAINT DF_MatchDecisions_DecidedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_MatchDecisions_Ranking FOREIGN KEY (RequestId, RankingId)
        REFERENCES dbo.MentorRankings(RequestId, Id),
    CONSTRAINT FK_MatchDecisions_Candidate FOREIGN KEY (RankingId, MentorId)
        REFERENCES dbo.MentorRankingCandidates(RankingId, MentorId),
    CONSTRAINT CK_MatchDecisions_Mentor CHECK ((Outcome = 'Assigned' AND MentorId IS NOT NULL)
        OR (Outcome = 'LeftUnmatched' AND MentorId IS NULL))
);

CREATE INDEX IX_MatchDecisions_Request ON dbo.MatchDecisions (RequestId, DecidedAt);

-- A current assignment has no EndedAt. Reassignment ends the row and keeps it as history.
CREATE TABLE dbo.MentorAssignments (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MentorAssignments PRIMARY KEY,
    DecisionId uniqueidentifier NOT NULL CONSTRAINT UQ_MentorAssignments_Decision UNIQUE
        REFERENCES dbo.MatchDecisions(Id),
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    MenteeProfileId uniqueidentifier NOT NULL REFERENCES dbo.MenteeProfiles(Id),
    MentorId uniqueidentifier NOT NULL REFERENCES dbo.MentorProfiles(MentorId),
    StartedAt datetimeoffset NOT NULL CONSTRAINT DF_MentorAssignments_StartedAt DEFAULT SYSUTCDATETIME(),
    EndedAt datetimeoffset NULL
);

CREATE UNIQUE INDEX UQ_MentorAssignments_CurrentMentee ON dbo.MentorAssignments (MenteeProfileId)
    WHERE EndedAt IS NULL;
CREATE INDEX IX_MentorAssignments_CurrentMentor ON dbo.MentorAssignments (MentorId) WHERE EndedAt IS NULL;
