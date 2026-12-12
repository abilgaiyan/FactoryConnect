-- Read-only inventory for an explicitly selected local restored database.
-- Run against the restored Gajra database, not the production server.
SET NOCOUNT ON;
SELECT DB_NAME() AS DatabaseName;
SELECT CompanyId AS Id, Code, DisplayName, IsActive
FROM dbo.OrganizationCompany ORDER BY Code, CompanyId;
SELECT SiteId AS Id, CompanyId AS ParentId, Code, DisplayName, IsActive
FROM dbo.OrganizationSite ORDER BY CompanyId, Code, SiteId;
SELECT DepartmentId AS Id, SiteId AS ParentId, Code, DisplayName, IsActive
FROM dbo.OrganizationDepartment ORDER BY SiteId, Code, DepartmentId;
SELECT ProductionLineId AS Id, DepartmentId AS ParentId, Code, DisplayName, IsActive
FROM dbo.OrganizationProductionLine ORDER BY DepartmentId, Code, ProductionLineId;
SELECT MachineId AS Id, ProductionLineId AS ParentId, Code, DisplayName, IsActive
FROM dbo.OrganizationMachine ORDER BY ProductionLineId, Code, MachineId;
