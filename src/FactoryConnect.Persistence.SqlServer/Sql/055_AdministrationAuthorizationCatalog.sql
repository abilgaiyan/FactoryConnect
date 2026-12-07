-- Additive authorization catalog. Existing LocalUser roles and runtime policies remain unchanged until integration.
CREATE TABLE dbo.AdministrationRole
(
    RoleId uniqueidentifier NOT NULL CONSTRAINT PK_AdministrationRole PRIMARY KEY,
    RoleName nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL CONSTRAINT UQ_AdministrationRole_Name UNIQUE,
    IsSystem bit NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT CK_AdministrationRole_Name CHECK (LEN(LTRIM(RTRIM(RoleName))) > 0)
);
CREATE TABLE dbo.AdministrationPermission
(
    PermissionCode nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT PK_AdministrationPermission PRIMARY KEY
);
CREATE TABLE dbo.AdministrationRolePermission
(
    RoleId uniqueidentifier NOT NULL REFERENCES dbo.AdministrationRole(RoleId),
    PermissionCode nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL REFERENCES dbo.AdministrationPermission(PermissionCode),
    CONSTRAINT PK_AdministrationRolePermission PRIMARY KEY (RoleId, PermissionCode)
);
CREATE TABLE dbo.AdministrationUserRole
(
    UserId uniqueidentifier NOT NULL REFERENCES dbo.LocalUser(UserId),
    RoleId uniqueidentifier NOT NULL REFERENCES dbo.AdministrationRole(RoleId),
    CONSTRAINT PK_AdministrationUserRole PRIMARY KEY (UserId, RoleId)
);
INSERT dbo.AdministrationRole (RoleId, RoleName, IsSystem, IsActive)
VALUES ('00000000-0000-0000-0000-000000000001', N'Administrator', 1, 1),
       ('00000000-0000-0000-0000-000000000002', N'Supervisor', 1, 1),
       ('00000000-0000-0000-0000-000000000003', N'Manager', 1, 1);
INSERT dbo.AdministrationPermission (PermissionCode)
VALUES (N'OperationalRead'), (N'SupervisorWrite'), (N'AdministratorWrite');
INSERT dbo.AdministrationRolePermission (RoleId, PermissionCode)
SELECT r.RoleId, p.PermissionCode
FROM dbo.AdministrationRole r CROSS JOIN dbo.AdministrationPermission p
WHERE r.RoleName = N'Administrator'
   OR (r.RoleName = N'Supervisor' AND p.PermissionCode IN (N'OperationalRead', N'SupervisorWrite'))
   OR (r.RoleName = N'Manager' AND p.PermissionCode = N'OperationalRead');
-- Existing role assignments are deliberately not copied here: the runtime integration
-- must synchronize existing and newly created users atomically at cutover.
