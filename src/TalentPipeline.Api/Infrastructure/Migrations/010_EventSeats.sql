-- 011 adds the same Format column; whichever migration runs first creates it.
IF COL_LENGTH('dbo.PilotEvents', 'Format') IS NULL
BEGIN
    ALTER TABLE dbo.PilotEvents ADD [Format] nvarchar(12) NOT NULL
        CONSTRAINT DF_PilotEvents_Format DEFAULT 'InPerson'
        CONSTRAINT CK_PilotEvents_Format CHECK ([Format] IN ('InPerson', 'Virtual', 'Hybrid'));
END;

-- A null capacity means the format has no seat limit.
ALTER TABLE dbo.PilotEvents ADD
    InPersonCapacity int NULL CONSTRAINT CK_PilotEvents_InPersonCapacity CHECK (InPersonCapacity > 0),
    VirtualCapacity int NULL CONSTRAINT CK_PilotEvents_VirtualCapacity CHECK (VirtualCapacity > 0);

ALTER TABLE dbo.EventRegistrations ADD AttendanceFormat nvarchar(12) NULL;

-- Statements that use the new column are compiled separately from the ALTER above.
EXEC (N'
    UPDATE r SET AttendanceFormat = CASE e.[Format] WHEN ''Virtual'' THEN ''Virtual'' ELSE ''InPerson'' END
    FROM dbo.EventRegistrations r JOIN dbo.PilotEvents e ON e.Id = r.EventId;');
EXEC (N'ALTER TABLE dbo.EventRegistrations ALTER COLUMN AttendanceFormat nvarchar(12) NOT NULL;');
EXEC (N'
    ALTER TABLE dbo.EventRegistrations ADD CONSTRAINT CK_EventRegistrations_AttendanceFormat
        CHECK (AttendanceFormat IN (''InPerson'', ''Virtual''));
    CREATE INDEX IX_EventRegistrations_Event_Format_Status
        ON dbo.EventRegistrations (EventId, AttendanceFormat, Status, RegisteredAt, Id);');

ALTER TABLE dbo.EventRegistrations DROP CONSTRAINT CK_EventRegistrations_Cancellation, CK_EventRegistrations_Status;
ALTER TABLE dbo.EventRegistrations ADD
    CONSTRAINT CK_EventRegistrations_Status CHECK (Status IN ('Registered', 'Waitlisted', 'Cancelled')),
    CONSTRAINT CK_EventRegistrations_Cancellation CHECK (
        (Status IN ('Registered', 'Waitlisted') AND CancelledAt IS NULL) OR (Status = 'Cancelled' AND CancelledAt IS NOT NULL)
    );
