-- A replacement ranking belongs to the mentee's match request and, when made for a reassignment case, to that case.
ALTER TABLE dbo.MentorRankings ADD ReassignmentCaseId uniqueidentifier NULL
    CONSTRAINT FK_MentorRankings_ReassignmentCase REFERENCES dbo.ReassignmentCases(Id);

-- A transfer ends the previous assignment and keeps it as history.
ALTER TABLE dbo.MentorAssignments ADD EndedBy uniqueidentifier NULL
        CONSTRAINT FK_MentorAssignments_EndedBy REFERENCES dbo.PilotUsers(Id),
    EndReason nvarchar(20) NULL CONSTRAINT CK_MentorAssignments_EndReason CHECK (EndReason IN ('Transferred'));

-- The case's latest replacement ranking, the handover the administrator reviews for the new mentor, the
-- administrator's private notes, and the transfer that closes the case. Private notes never leave the case view.
ALTER TABLE dbo.ReassignmentCases ADD
    LatestRankingId uniqueidentifier NULL CONSTRAINT FK_ReassignmentCases_LatestRanking REFERENCES dbo.MentorRankings(Id),
    HandoverGoals nvarchar(2000) NULL,
    HandoverNextActions nvarchar(2000) NULL,
    HandoverNotes nvarchar(4000) NULL,
    PrivateNotes nvarchar(4000) NULL,
    HandoverApprovedAt datetimeoffset NULL,
    HandoverApprovedBy uniqueidentifier NULL CONSTRAINT FK_ReassignmentCases_HandoverApprovedBy REFERENCES dbo.PilotUsers(Id),
    ClosedBy uniqueidentifier NULL CONSTRAINT FK_ReassignmentCases_ClosedBy REFERENCES dbo.PilotUsers(Id),
    ReplacementAssignmentId uniqueidentifier NULL
        CONSTRAINT FK_ReassignmentCases_ReplacementAssignment REFERENCES dbo.MentorAssignments(Id);

-- Recommendations the mentee asked not to receive, with the concern raised. Later case rankings skip these mentors.
CREATE TABLE dbo.ReassignmentRecommendationRequests (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ReassignmentRecommendationRequests PRIMARY KEY,
    CaseId uniqueidentifier NOT NULL REFERENCES dbo.ReassignmentCases(Id),
    MentorId uniqueidentifier NOT NULL REFERENCES dbo.MentorProfiles(MentorId),
    Concern nvarchar(1000) NULL,
    RequestedAt datetimeoffset NOT NULL,
    CONSTRAINT UQ_ReassignmentRecommendationRequests_Mentor UNIQUE (CaseId, MentorId)
);

-- Transfer notices are written with the transfer and emailed after it commits; a pending row is retried.
CREATE TABLE dbo.ReassignmentNoticeDeliveries (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ReassignmentNoticeDeliveries PRIMARY KEY,
    CaseId uniqueidentifier NOT NULL REFERENCES dbo.ReassignmentCases(Id),
    RecipientId uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    Subject nvarchar(200) NOT NULL,
    Body nvarchar(2000) NOT NULL,
    CreatedAt datetimeoffset NOT NULL,
    SettledAt datetimeoffset NULL,
    CONSTRAINT UQ_ReassignmentNoticeDeliveries_Recipient UNIQUE (CaseId, RecipientId)
);

CREATE INDEX IX_ReassignmentNoticeDeliveries_Pending ON dbo.ReassignmentNoticeDeliveries (CreatedAt) WHERE SettledAt IS NULL;
