IF COL_LENGTH('dbo.PilotEvents', 'Format') IS NULL
BEGIN
    ALTER TABLE dbo.PilotEvents ADD [Format] nvarchar(12) NOT NULL
        CONSTRAINT DF_PilotEvents_Format DEFAULT 'InPerson'
        CONSTRAINT CK_PilotEvents_Format CHECK ([Format] IN ('InPerson', 'Virtual', 'Hybrid'));
END;

CREATE TABLE dbo.EventAttendance (
    RegistrationId uniqueidentifier NOT NULL CONSTRAINT PK_EventAttendance PRIMARY KEY
        REFERENCES dbo.EventRegistrations(Id),
    RecordedAt datetimeoffset NOT NULL,
    RecordedBy uniqueidentifier NOT NULL REFERENCES dbo.PilotUsers(Id),
    Modality nvarchar(12) NOT NULL CONSTRAINT CK_EventAttendance_Modality CHECK (Modality IN ('InPerson', 'Virtual')),
    [Method] nvarchar(8) NOT NULL CONSTRAINT CK_EventAttendance_Method CHECK ([Method] IN ('Qr', 'Manual')),
    CONSTRAINT CK_EventAttendance_QrInPerson CHECK ([Method] = 'Manual' OR Modality = 'InPerson')
);
