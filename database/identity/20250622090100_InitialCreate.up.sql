CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;
CREATE TABLE "OAuthClients" (
    "Id" uuid NOT NULL,
    "ClientId" character varying(100) NOT NULL,
    "ClientSecretHash" character varying(255),
    "Name" character varying(200) NOT NULL,
    "Description" character varying(500),
    "Type" integer NOT NULL,
    "Platform" integer NOT NULL,
    "RedirectUris" character varying(2000) NOT NULL,
    "PostLogoutRedirectUris" character varying(2000),
    "AllowedScopes" character varying(1000) NOT NULL,
    "IsActive" boolean NOT NULL,
    "AccessTokenLifetime" integer NOT NULL,
    "RefreshTokenLifetime" integer NOT NULL,
    "AllowRefreshTokens" boolean NOT NULL,
    "RequirePkce" boolean NOT NULL,
    "ApplicationUrl" character varying(500),
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_OAuthClients" PRIMARY KEY ("Id")
);

CREATE TABLE "OpenIddictApplications" (
    "Id" text NOT NULL,
    "ApplicationType" character varying(50),
    "ClientId" character varying(100),
    "ClientSecret" text,
    "ClientType" character varying(50),
    "ConcurrencyToken" character varying(50),
    "ConsentType" character varying(50),
    "DisplayName" text,
    "DisplayNames" text,
    "JsonWebKeySet" text,
    "Permissions" text,
    "PostLogoutRedirectUris" text,
    "Properties" text,
    "RedirectUris" text,
    "Requirements" text,
    "Settings" text,
    CONSTRAINT "PK_OpenIddictApplications" PRIMARY KEY ("Id")
);

CREATE TABLE "OpenIddictScopes" (
    "Id" text NOT NULL,
    "ConcurrencyToken" character varying(50),
    "Description" text,
    "Descriptions" text,
    "DisplayName" text,
    "DisplayNames" text,
    "Name" character varying(200),
    "Properties" text,
    "Resources" text,
    CONSTRAINT "PK_OpenIddictScopes" PRIMARY KEY ("Id")
);

CREATE TABLE "Roles" (
    "Id" uuid NOT NULL,
    "Name" character varying(50) NOT NULL,
    "Description" character varying(200) NOT NULL,
    "Permissions" text NOT NULL,
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_Roles" PRIMARY KEY ("Id")
);

CREATE TABLE "Users" (
    "Id" uuid NOT NULL,
    "Email" character varying(256) NOT NULL,
    "Username" character varying(50) NOT NULL,
    "PasswordHash" character varying(255) NOT NULL,
    "FullName" character varying(200) NOT NULL,
    "AvatarUrl" character varying(500),
    "IsActive" boolean NOT NULL,
    "EmailConfirmed" boolean NOT NULL DEFAULT FALSE,
    "GoogleId" character varying(100),
    "LastLoginAt" timestamp with time zone,
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_Users" PRIMARY KEY ("Id")
);

CREATE TABLE "OpenIddictAuthorizations" (
    "Id" text NOT NULL,
    "ApplicationId" text,
    "ConcurrencyToken" character varying(50),
    "CreationDate" timestamp with time zone,
    "Properties" text,
    "Scopes" text,
    "Status" character varying(50),
    "Subject" character varying(400),
    "Type" character varying(50),
    CONSTRAINT "PK_OpenIddictAuthorizations" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~" FOREIGN KEY ("ApplicationId") REFERENCES "OpenIddictApplications" ("Id")
);

CREATE TABLE "ApiKeys" (
    "Id" uuid NOT NULL,
    "UserId" uuid NOT NULL,
    "Name" character varying(100) NOT NULL,
    "KeyHash" character varying(255) NOT NULL,
    "Scopes" text NOT NULL,
    "Status" integer NOT NULL,
    "ExpiresAt" timestamp with time zone,
    "LastUsedAt" timestamp with time zone,
    "UsageCount" integer NOT NULL,
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_ApiKeys" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_ApiKeys_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE TABLE "RefreshTokens" (
    "Id" uuid NOT NULL,
    "UserId" uuid NOT NULL,
    "Token" character varying(255) NOT NULL,
    "ExpiresAt" timestamp with time zone NOT NULL,
    "IsRevoked" boolean NOT NULL,
    "RevokedBy" character varying(100),
    "RevokedAt" timestamp with time zone,
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_RefreshTokens" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_RefreshTokens_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE TABLE "UserRoles" (
    "Id" uuid NOT NULL,
    "UserId" uuid NOT NULL,
    "RoleId" uuid NOT NULL,
    "AssignedAt" timestamp with time zone NOT NULL,
    "AssignedBy" uuid,
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_UserRoles" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_UserRoles_Roles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "Roles" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_UserRoles_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE TABLE "OpenIddictTokens" (
    "Id" text NOT NULL,
    "ApplicationId" text,
    "AuthorizationId" text,
    "ConcurrencyToken" character varying(50),
    "CreationDate" timestamp with time zone,
    "ExpirationDate" timestamp with time zone,
    "Payload" text,
    "Properties" text,
    "RedemptionDate" timestamp with time zone,
    "ReferenceId" character varying(100),
    "Status" character varying(50),
    "Subject" character varying(400),
    "Type" character varying(50),
    CONSTRAINT "PK_OpenIddictTokens" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId" FOREIGN KEY ("ApplicationId") REFERENCES "OpenIddictApplications" ("Id"),
    CONSTRAINT "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId" FOREIGN KEY ("AuthorizationId") REFERENCES "OpenIddictAuthorizations" ("Id")
);

INSERT INTO "OAuthClients" ("Id", "AccessTokenLifetime", "AllowRefreshTokens", "AllowedScopes", "ApplicationUrl", "ClientId", "ClientSecretHash", "CreateBy", "CreatedAt", "Description", "IsActive", "IsDeleted", "Name", "Platform", "PostLogoutRedirectUris", "RedirectUris", "RefreshTokenLifetime", "RequirePkce", "Type", "UpdateBy", "UpdatedAt")
VALUES ('33333333-3333-3333-3333-333333333333', 3600, TRUE, 'openid,profile,email,offline_access', 'https://app.tihomo.vn', 'tihomo-web-client', NULL, NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z', 'Nuxt.js web application client', TRUE, NULL, 'TiHoMo Web Application', 0, 'http://localhost:3333,https://app.tihomo.vn', 'http://localhost:3333/auth/callback,https://app.tihomo.vn/auth/callback', 2592000, TRUE, 0, NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z');
INSERT INTO "OAuthClients" ("Id", "AccessTokenLifetime", "AllowRefreshTokens", "AllowedScopes", "ApplicationUrl", "ClientId", "ClientSecretHash", "CreateBy", "CreatedAt", "Description", "IsActive", "IsDeleted", "Name", "Platform", "PostLogoutRedirectUris", "RedirectUris", "RefreshTokenLifetime", "RequirePkce", "Type", "UpdateBy", "UpdatedAt")
VALUES ('44444444-4444-4444-4444-444444444444', 3600, TRUE, 'openid,profile,email,offline_access', NULL, 'tihomo-mobile-ios', NULL, NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z', 'iOS mobile application client', TRUE, NULL, 'TiHoMo iOS Application', 1, 'tihomo://logout,tihomo-ios://logout', 'tihomo://auth/callback,tihomo-ios://auth/callback', 2592000, TRUE, 0, NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z');
INSERT INTO "OAuthClients" ("Id", "AccessTokenLifetime", "AllowRefreshTokens", "AllowedScopes", "ApplicationUrl", "ClientId", "ClientSecretHash", "CreateBy", "CreatedAt", "Description", "IsActive", "IsDeleted", "Name", "Platform", "PostLogoutRedirectUris", "RedirectUris", "RefreshTokenLifetime", "RequirePkce", "Type", "UpdateBy", "UpdatedAt")
VALUES ('55555555-5555-5555-5555-555555555555', 3600, TRUE, 'openid,profile,email,offline_access', NULL, 'tihomo-mobile-android', NULL, NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z', 'Android mobile application client', TRUE, NULL, 'TiHoMo Android Application', 2, 'tihomo://logout,tihomo-android://logout', 'tihomo://auth/callback,tihomo-android://auth/callback', 2592000, TRUE, 0, NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z');

INSERT INTO "Roles" ("Id", "CreateBy", "CreatedAt", "Description", "IsDeleted", "Name", "Permissions", "UpdateBy", "UpdatedAt")
VALUES ('11111111-1111-1111-1111-111111111111', NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z', 'Standard user role', NULL, 'User', '["read:profile","update:profile"]', NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z');
INSERT INTO "Roles" ("Id", "CreateBy", "CreatedAt", "Description", "IsDeleted", "Name", "Permissions", "UpdateBy", "UpdatedAt")
VALUES ('22222222-2222-2222-2222-222222222222', NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z', 'Administrator role', NULL, 'Admin', '["*"]', NULL, TIMESTAMPTZ '2024-01-01T00:00:00Z');

CREATE INDEX "IX_ApiKeys_Id" ON "ApiKeys" ("Id");

CREATE UNIQUE INDEX "IX_ApiKeys_KeyHash" ON "ApiKeys" ("KeyHash");

CREATE INDEX "IX_ApiKeys_UserId" ON "ApiKeys" ("UserId");

CREATE UNIQUE INDEX "IX_OAuthClients_ClientId" ON "OAuthClients" ("ClientId");

CREATE INDEX "IX_OAuthClients_Id" ON "OAuthClients" ("Id");

CREATE UNIQUE INDEX "IX_OpenIddictApplications_ClientId" ON "OpenIddictApplications" ("ClientId");

CREATE INDEX "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type" ON "OpenIddictAuthorizations" ("ApplicationId", "Status", "Subject", "Type");

CREATE UNIQUE INDEX "IX_OpenIddictScopes_Name" ON "OpenIddictScopes" ("Name");

CREATE INDEX "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type" ON "OpenIddictTokens" ("ApplicationId", "Status", "Subject", "Type");

CREATE INDEX "IX_OpenIddictTokens_AuthorizationId" ON "OpenIddictTokens" ("AuthorizationId");

CREATE UNIQUE INDEX "IX_OpenIddictTokens_ReferenceId" ON "OpenIddictTokens" ("ReferenceId");

CREATE INDEX "IX_RefreshTokens_Id" ON "RefreshTokens" ("Id");

CREATE UNIQUE INDEX "IX_RefreshTokens_Token" ON "RefreshTokens" ("Token");

CREATE INDEX "IX_RefreshTokens_UserId" ON "RefreshTokens" ("UserId");

CREATE INDEX "IX_Roles_Id" ON "Roles" ("Id");

CREATE UNIQUE INDEX "IX_Roles_Name" ON "Roles" ("Name");

CREATE INDEX "IX_UserRoles_Id" ON "UserRoles" ("Id");

CREATE INDEX "IX_UserRoles_RoleId" ON "UserRoles" ("RoleId");

CREATE UNIQUE INDEX "IX_UserRoles_UserId_RoleId" ON "UserRoles" ("UserId", "RoleId");

CREATE UNIQUE INDEX "IX_Users_Email" ON "Users" ("Email");

CREATE UNIQUE INDEX "IX_Users_GoogleId" ON "Users" ("GoogleId");

CREATE INDEX "IX_Users_Id" ON "Users" ("Id");

CREATE UNIQUE INDEX "IX_Users_Username" ON "Users" ("Username");

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250622090100_InitialCreate', '10.0.12');

COMMIT;

