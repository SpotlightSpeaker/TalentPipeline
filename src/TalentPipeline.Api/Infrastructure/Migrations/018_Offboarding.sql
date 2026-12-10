-- A mentor's open participation change. Leave can end with a return; withdrawal and program completion are final.
-- While a change is open the mentor is not participating, so the computed Status is InActive.
ALTER TABLE dbo.MentorProfiles ADD ParticipationChange nvarchar(20) NULL
    CONSTRAINT CK_MentorProfiles_ParticipationChange CHECK (ParticipationChange IN ('Leave', 'Withdrawal', 'Completion'));

-- Every reported change, including returns. Reason is private to IBM Program Administrators.
CREATE TABLE dbo.MentorParticipationChanges (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_MentorParticipationChanges PRIMARY KEY,
    MentorId uniqueidentifier NOT NULL REFERENCES dbo.MentorProfiles(MentorId),
    Change nvarchar(20) NOT NULL CONSTRAINT CK_MentorParticipationChanges_Change
        CHECK (Change IN ('Leave', 'Withdrawal', 'Completion', 'Return')),
    Reason nvarchar(1000) NULL,
    ReportedAt datetimeoffset NOT NULL CONSTRAINT DF_MentorParticipationChanges_ReportedAt DEFAULT SYSUTCDATETIME()
);

CREATE INDEX IX_MentorParticipationChanges_Mentor ON dbo.MentorParticipationChanges (MentorId, ReportedAt DESC);

-- A paused assignment stays current (it keeps the mentee's one mentor and the mentor's slot) until it resumes or ends.
ALTER TABLE dbo.MentorAssignments ADD PausedAt datetimeoffset NULL, PausedBy uniqueidentifier NULL
    CONSTRAINT FK_MentorAssignments_PausedBy REFERENCES dbo.PilotUsers(Id);

-- A reassignment case for one current assignment whose mentor is InActive. The previous assignment stays current
-- until the case closes with a transfer.
CREATE TABLE dbo.ReassignmentCases (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ReassignmentCases PRIMARY KEY,
    AssignmentId uniqueidentifier NOT NULL REFERENCES dbo.MentorAssignments(Id),
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    OpenedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    OpenedAt datetimeoffset NOT NULL CONSTRAINT DF_ReassignmentCases_OpenedAt DEFAULT SYSUTCDATETIME(),
    ClosedAt datetimeoffset NULL
);

CREATE UNIQUE INDEX UQ_ReassignmentCases_OpenAssignment ON dbo.ReassignmentCases (AssignmentId) WHERE ClosedAt IS NULL;
CREATE INDEX IX_ReassignmentCases_Open ON dbo.ReassignmentCases (InstitutionId, OpenedAt) WHERE ClosedAt IS NULL;
