-- Optional start date and expected return date for leave requests.
-- Both are date-only (no time component) since admins plan at day granularity.
ALTER TABLE dbo.MentorParticipationChanges
    ADD StartDate date NULL,
        ExpectedReturnDate date NULL;
