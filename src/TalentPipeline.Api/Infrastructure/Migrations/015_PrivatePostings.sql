-- Mentee-saved postings record whether the link is outside the program's approved careers domains.
ALTER TABLE dbo.Opportunities ADD IsExternal bit NOT NULL CONSTRAINT DF_Opportunities_IsExternal DEFAULT 0;
