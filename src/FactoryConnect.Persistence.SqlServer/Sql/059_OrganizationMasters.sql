-- Administrative identities are additive; historical reporting and acquisition
-- identities are not rewritten. Commission existing machines using their original IDs.
CREATE TABLE dbo.OrganizationCompany
(
    CompanyId uniqueidentifier NOT NULL CONSTRAINT PK_OrganizationCompany PRIMARY KEY,
    Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL CONSTRAINT UQ_OrganizationCompany_Code UNIQUE,
    DisplayName nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT CK_OrganizationCompany_Values CHECK (LEN(LTRIM(RTRIM(Code))) > 0 AND LEN(LTRIM(RTRIM(DisplayName))) > 0)
);
CREATE TABLE dbo.OrganizationSite
(
    SiteId uniqueidentifier NOT NULL CONSTRAINT PK_OrganizationSite PRIMARY KEY,
    CompanyId uniqueidentifier NOT NULL CONSTRAINT FK_OrganizationSite_CompanyId REFERENCES dbo.OrganizationCompany(CompanyId),
    Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
    DisplayName nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT UQ_OrganizationSite_Code UNIQUE (CompanyId, Code),
    CONSTRAINT CK_OrganizationSite_Values CHECK (LEN(LTRIM(RTRIM(Code))) > 0 AND LEN(LTRIM(RTRIM(DisplayName))) > 0)
);
CREATE TABLE dbo.OrganizationDepartment
(
    DepartmentId uniqueidentifier NOT NULL CONSTRAINT PK_OrganizationDepartment PRIMARY KEY,
    SiteId uniqueidentifier NOT NULL CONSTRAINT FK_OrganizationDepartment_SiteId REFERENCES dbo.OrganizationSite(SiteId),
    Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
    DisplayName nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT UQ_OrganizationDepartment_Code UNIQUE (SiteId, Code),
    CONSTRAINT CK_OrganizationDepartment_Values CHECK (LEN(LTRIM(RTRIM(Code))) > 0 AND LEN(LTRIM(RTRIM(DisplayName))) > 0)
);
CREATE TABLE dbo.OrganizationProductionLine
(
    ProductionLineId uniqueidentifier NOT NULL CONSTRAINT PK_OrganizationProductionLine PRIMARY KEY,
    DepartmentId uniqueidentifier NOT NULL CONSTRAINT FK_OrganizationProductionLine_DepartmentId REFERENCES dbo.OrganizationDepartment(DepartmentId),
    Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
    DisplayName nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT UQ_OrganizationProductionLine_Code UNIQUE (DepartmentId, Code),
    CONSTRAINT CK_OrganizationProductionLine_Values CHECK (LEN(LTRIM(RTRIM(Code))) > 0 AND LEN(LTRIM(RTRIM(DisplayName))) > 0)
);
CREATE TABLE dbo.OrganizationMachine
(
    MachineId uniqueidentifier NOT NULL CONSTRAINT PK_OrganizationMachine PRIMARY KEY,
    ProductionLineId uniqueidentifier NOT NULL CONSTRAINT FK_OrganizationMachine_ProductionLineId REFERENCES dbo.OrganizationProductionLine(ProductionLineId),
    Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
    DisplayName nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT UQ_OrganizationMachine_Code UNIQUE (ProductionLineId, Code),
    CONSTRAINT CK_OrganizationMachine_Values CHECK (MachineId <> '00000000-0000-0000-0000-000000000000' AND LEN(LTRIM(RTRIM(Code))) > 0 AND LEN(LTRIM(RTRIM(DisplayName))) > 0)
);
ALTER TABLE dbo.AdministrationUserMachine WITH CHECK
ADD CONSTRAINT FK_AdministrationUserMachine_OrganizationMachine
FOREIGN KEY (MachineId) REFERENCES dbo.OrganizationMachine(MachineId);
