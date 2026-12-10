CREATE TABLE dbo.Institutions (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_Institutions PRIMARY KEY,
    Name nvarchar(160) NOT NULL
);

CREATE TABLE dbo.PilotUsers (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_PilotUsers PRIMARY KEY,
    InstitutionId uniqueidentifier NOT NULL REFERENCES dbo.Institutions(Id),
    Role nvarchar(40) NOT NULL CONSTRAINT CK_PilotUsers_Role CHECK
        (Role IN ('Student', 'Mentor', 'IbmProgramAdministrator', 'UniversityAdministrator')),
    UserName nvarchar(254) NOT NULL,
    NormalizedUserName nvarchar(254) NOT NULL,
    Email nvarchar(254) NOT NULL,
    NormalizedEmail nvarchar(254) NOT NULL,
    EmailConfirmed bit NOT NULL,
    PasswordHash nvarchar(max) NULL,
    SecurityStamp nvarchar(100) NULL,
    ConcurrencyStamp nvarchar(100) NOT NULL,
    LockoutEnd datetimeoffset NULL,
    LockoutEnabled bit NOT NULL,
    AccessFailedCount int NOT NULL,
    CONSTRAINT UQ_PilotUsers_NormalizedUserName UNIQUE (NormalizedUserName),
    CONSTRAINT UQ_PilotUsers_NormalizedEmail UNIQUE (NormalizedEmail)
);

CREATE TABLE dbo.IdentityAudit (
    Id bigint IDENTITY NOT NULL CONSTRAINT PK_IdentityAudit PRIMARY KEY,
    OccurredAt datetimeoffset NOT NULL CONSTRAINT DF_IdentityAudit_OccurredAt DEFAULT SYSUTCDATETIME(),
    UserId uniqueidentifier NULL REFERENCES dbo.PilotUsers(Id) ON DELETE SET NULL,
    Action nvarchar(50) NOT NULL,
    Outcome nvarchar(30) NOT NULL
);
