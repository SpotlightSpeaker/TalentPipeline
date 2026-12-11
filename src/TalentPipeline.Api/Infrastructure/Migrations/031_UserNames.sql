ALTER TABLE dbo.PilotUsers
    ADD FirstName nvarchar(64) NOT NULL CONSTRAINT DF_PilotUsers_FirstName DEFAULT '',
        LastName  nvarchar(64) NOT NULL CONSTRAINT DF_PilotUsers_LastName  DEFAULT '';
