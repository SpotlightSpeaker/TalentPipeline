ALTER TABLE dbo.PilotUsers ADD MustChangePassword bit NOT NULL
    CONSTRAINT DF_PilotUsers_MustChangePassword DEFAULT 0;
