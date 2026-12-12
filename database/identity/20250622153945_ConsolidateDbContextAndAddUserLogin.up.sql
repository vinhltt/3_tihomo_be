START TRANSACTION;
ALTER TABLE "ApiKeys" DROP CONSTRAINT "FK_ApiKeys_Users_UserId";

ALTER TABLE "OpenIddictAuthorizations" DROP CONSTRAINT "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~";

ALTER TABLE "OpenIddictTokens" DROP CONSTRAINT "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId";

ALTER TABLE "OpenIddictTokens" DROP CONSTRAINT "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId";

ALTER TABLE "RefreshTokens" DROP CONSTRAINT "FK_RefreshTokens_Users_UserId";

ALTER TABLE "UserRoles" DROP CONSTRAINT "FK_UserRoles_Roles_RoleId";

ALTER TABLE "UserRoles" DROP CONSTRAINT "FK_UserRoles_Users_UserId";

ALTER TABLE "Users" DROP CONSTRAINT "PK_Users";

ALTER TABLE "Roles" DROP CONSTRAINT "PK_Roles";

ALTER TABLE "OpenIddictTokens" DROP CONSTRAINT "PK_OpenIddictTokens";

ALTER TABLE "OpenIddictScopes" DROP CONSTRAINT "PK_OpenIddictScopes";

ALTER TABLE "OpenIddictAuthorizations" DROP CONSTRAINT "PK_OpenIddictAuthorizations";

ALTER TABLE "OpenIddictApplications" DROP CONSTRAINT "PK_OpenIddictApplications";

ALTER TABLE "UserRoles" DROP CONSTRAINT "PK_UserRoles";

ALTER TABLE "RefreshTokens" DROP CONSTRAINT "PK_RefreshTokens";

ALTER TABLE "OAuthClients" DROP CONSTRAINT "PK_OAuthClients";

ALTER TABLE "ApiKeys" DROP CONSTRAINT "PK_ApiKeys";

ALTER TABLE "Users" RENAME TO users;

ALTER TABLE "Roles" RENAME TO roles;

ALTER TABLE "UserRoles" RENAME TO user_roles;

ALTER TABLE "RefreshTokens" RENAME TO refresh_tokens;

ALTER TABLE "OAuthClients" RENAME TO o_auth_clients;

ALTER TABLE "ApiKeys" RENAME TO api_keys;

ALTER TABLE users RENAME COLUMN "Username" TO username;

ALTER TABLE users RENAME COLUMN "Email" TO email;

ALTER TABLE users RENAME COLUMN "Id" TO id;

ALTER TABLE users RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE users RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE users RENAME COLUMN "PasswordHash" TO password_hash;

ALTER TABLE users RENAME COLUMN "LastLoginAt" TO last_login_at;

ALTER TABLE users RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE users RENAME COLUMN "IsActive" TO is_active;

ALTER TABLE users RENAME COLUMN "GoogleId" TO google_id;

ALTER TABLE users RENAME COLUMN "FullName" TO full_name;

ALTER TABLE users RENAME COLUMN "EmailConfirmed" TO email_confirmed;

ALTER TABLE users RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE users RENAME COLUMN "CreateBy" TO create_by;

ALTER TABLE users RENAME COLUMN "AvatarUrl" TO avatar_url;

ALTER INDEX "IX_Users_Username" RENAME TO ix_users_username;

ALTER INDEX "IX_Users_Id" RENAME TO ix_users_id;

ALTER INDEX "IX_Users_Email" RENAME TO ix_users_email;

ALTER INDEX "IX_Users_GoogleId" RENAME TO ix_users_google_id;

ALTER TABLE roles RENAME COLUMN "Permissions" TO permissions;

ALTER TABLE roles RENAME COLUMN "Name" TO name;

ALTER TABLE roles RENAME COLUMN "Description" TO description;

ALTER TABLE roles RENAME COLUMN "Id" TO id;

ALTER TABLE roles RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE roles RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE roles RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE roles RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE roles RENAME COLUMN "CreateBy" TO create_by;

ALTER INDEX "IX_Roles_Name" RENAME TO ix_roles_name;

ALTER INDEX "IX_Roles_Id" RENAME TO ix_roles_id;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "Type" TO type;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "Subject" TO subject;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "Status" TO status;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "Properties" TO properties;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "Payload" TO payload;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "Id" TO id;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "ReferenceId" TO reference_id;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "RedemptionDate" TO redemption_date;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "ExpirationDate" TO expiration_date;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "CreationDate" TO creation_date;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "ConcurrencyToken" TO concurrency_token;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "AuthorizationId" TO authorization_id;

ALTER TABLE "OpenIddictTokens" RENAME COLUMN "ApplicationId" TO application_id;

ALTER INDEX "IX_OpenIddictTokens_ReferenceId" RENAME TO ix_open_iddict_tokens_reference_id;

ALTER INDEX "IX_OpenIddictTokens_AuthorizationId" RENAME TO ix_open_iddict_tokens_authorization_id;

ALTER INDEX "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type" RENAME TO ix_open_iddict_tokens_application_id_status_subject_type;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "Resources" TO resources;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "Properties" TO properties;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "Name" TO name;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "Descriptions" TO descriptions;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "Description" TO description;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "Id" TO id;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "DisplayNames" TO display_names;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "DisplayName" TO display_name;

ALTER TABLE "OpenIddictScopes" RENAME COLUMN "ConcurrencyToken" TO concurrency_token;

ALTER INDEX "IX_OpenIddictScopes_Name" RENAME TO ix_open_iddict_scopes_name;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "Type" TO type;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "Subject" TO subject;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "Status" TO status;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "Scopes" TO scopes;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "Properties" TO properties;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "Id" TO id;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "CreationDate" TO creation_date;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "ConcurrencyToken" TO concurrency_token;

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN "ApplicationId" TO application_id;

ALTER INDEX "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type" RENAME TO ix_open_iddict_authorizations_application_id_status_subject_type;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "Settings" TO settings;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "Requirements" TO requirements;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "Properties" TO properties;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "Permissions" TO permissions;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "Id" TO id;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "RedirectUris" TO redirect_uris;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "PostLogoutRedirectUris" TO post_logout_redirect_uris;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "JsonWebKeySet" TO json_web_key_set;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "DisplayNames" TO display_names;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "DisplayName" TO display_name;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "ConsentType" TO consent_type;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "ConcurrencyToken" TO concurrency_token;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "ClientType" TO client_type;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "ClientSecret" TO client_secret;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "ClientId" TO client_id;

ALTER TABLE "OpenIddictApplications" RENAME COLUMN "ApplicationType" TO application_type;

ALTER INDEX "IX_OpenIddictApplications_ClientId" RENAME TO ix_open_iddict_applications_client_id;

ALTER TABLE user_roles RENAME COLUMN "Id" TO id;

ALTER TABLE user_roles RENAME COLUMN "UserId" TO user_id;

ALTER TABLE user_roles RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE user_roles RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE user_roles RENAME COLUMN "RoleId" TO role_id;

ALTER TABLE user_roles RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE user_roles RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE user_roles RENAME COLUMN "CreateBy" TO create_by;

ALTER TABLE user_roles RENAME COLUMN "AssignedBy" TO assigned_by;

ALTER TABLE user_roles RENAME COLUMN "AssignedAt" TO assigned_at;

ALTER INDEX "IX_UserRoles_UserId_RoleId" RENAME TO ix_user_roles_user_id_role_id;

ALTER INDEX "IX_UserRoles_RoleId" RENAME TO ix_user_roles_role_id;

ALTER INDEX "IX_UserRoles_Id" RENAME TO ix_user_roles_id;

ALTER TABLE refresh_tokens RENAME COLUMN "Token" TO token;

ALTER TABLE refresh_tokens RENAME COLUMN "Id" TO id;

ALTER TABLE refresh_tokens RENAME COLUMN "UserId" TO user_id;

ALTER TABLE refresh_tokens RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE refresh_tokens RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE refresh_tokens RENAME COLUMN "RevokedBy" TO revoked_by;

ALTER TABLE refresh_tokens RENAME COLUMN "RevokedAt" TO revoked_at;

ALTER TABLE refresh_tokens RENAME COLUMN "IsRevoked" TO is_revoked;

ALTER TABLE refresh_tokens RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE refresh_tokens RENAME COLUMN "ExpiresAt" TO expires_at;

ALTER TABLE refresh_tokens RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE refresh_tokens RENAME COLUMN "CreateBy" TO create_by;

ALTER INDEX "IX_RefreshTokens_UserId" RENAME TO ix_refresh_tokens_user_id;

ALTER INDEX "IX_RefreshTokens_Token" RENAME TO ix_refresh_tokens_token;

ALTER INDEX "IX_RefreshTokens_Id" RENAME TO ix_refresh_tokens_id;

ALTER TABLE o_auth_clients RENAME COLUMN "Type" TO type;

ALTER TABLE o_auth_clients RENAME COLUMN "Platform" TO platform;

ALTER TABLE o_auth_clients RENAME COLUMN "Name" TO name;

ALTER TABLE o_auth_clients RENAME COLUMN "Description" TO description;

ALTER TABLE o_auth_clients RENAME COLUMN "Id" TO id;

ALTER TABLE o_auth_clients RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE o_auth_clients RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE o_auth_clients RENAME COLUMN "RequirePkce" TO require_pkce;

ALTER TABLE o_auth_clients RENAME COLUMN "RefreshTokenLifetime" TO refresh_token_lifetime;

ALTER TABLE o_auth_clients RENAME COLUMN "RedirectUris" TO redirect_uris;

ALTER TABLE o_auth_clients RENAME COLUMN "PostLogoutRedirectUris" TO post_logout_redirect_uris;

ALTER TABLE o_auth_clients RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE o_auth_clients RENAME COLUMN "IsActive" TO is_active;

ALTER TABLE o_auth_clients RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE o_auth_clients RENAME COLUMN "CreateBy" TO create_by;

ALTER TABLE o_auth_clients RENAME COLUMN "ClientSecretHash" TO client_secret_hash;

ALTER TABLE o_auth_clients RENAME COLUMN "ClientId" TO client_id;

ALTER TABLE o_auth_clients RENAME COLUMN "ApplicationUrl" TO application_url;

ALTER TABLE o_auth_clients RENAME COLUMN "AllowedScopes" TO allowed_scopes;

ALTER TABLE o_auth_clients RENAME COLUMN "AllowRefreshTokens" TO allow_refresh_tokens;

ALTER TABLE o_auth_clients RENAME COLUMN "AccessTokenLifetime" TO access_token_lifetime;

ALTER INDEX "IX_OAuthClients_Id" RENAME TO ix_o_auth_clients_id;

ALTER INDEX "IX_OAuthClients_ClientId" RENAME TO ix_o_auth_clients_client_id;

ALTER TABLE api_keys RENAME COLUMN "Status" TO status;

ALTER TABLE api_keys RENAME COLUMN "Scopes" TO scopes;

ALTER TABLE api_keys RENAME COLUMN "Name" TO name;

ALTER TABLE api_keys RENAME COLUMN "Id" TO id;

ALTER TABLE api_keys RENAME COLUMN "UserId" TO user_id;

ALTER TABLE api_keys RENAME COLUMN "UsageCount" TO usage_count;

ALTER TABLE api_keys RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE api_keys RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE api_keys RENAME COLUMN "LastUsedAt" TO last_used_at;

ALTER TABLE api_keys RENAME COLUMN "KeyHash" TO key_hash;

ALTER TABLE api_keys RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE api_keys RENAME COLUMN "ExpiresAt" TO expires_at;

ALTER TABLE api_keys RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE api_keys RENAME COLUMN "CreateBy" TO create_by;

ALTER INDEX "IX_ApiKeys_UserId" RENAME TO ix_api_keys_user_id;

ALTER INDEX "IX_ApiKeys_KeyHash" RENAME TO ix_api_keys_key_hash;

ALTER INDEX "IX_ApiKeys_Id" RENAME TO ix_api_keys_id;

ALTER TABLE users ADD name character varying(200) NOT NULL DEFAULT '';

ALTER TABLE users ADD picture_url character varying(500);

ALTER TABLE api_keys ADD description character varying(500);

ALTER TABLE api_keys ADD key_prefix character varying(32) NOT NULL DEFAULT '';

ALTER TABLE users ADD CONSTRAINT pk_users PRIMARY KEY (id);

ALTER TABLE roles ADD CONSTRAINT pk_roles PRIMARY KEY (id);

ALTER TABLE "OpenIddictTokens" ADD CONSTRAINT pk_open_iddict_tokens PRIMARY KEY (id);

ALTER TABLE "OpenIddictScopes" ADD CONSTRAINT pk_open_iddict_scopes PRIMARY KEY (id);

ALTER TABLE "OpenIddictAuthorizations" ADD CONSTRAINT pk_open_iddict_authorizations PRIMARY KEY (id);

ALTER TABLE "OpenIddictApplications" ADD CONSTRAINT pk_open_iddict_applications PRIMARY KEY (id);

ALTER TABLE user_roles ADD CONSTRAINT pk_user_roles PRIMARY KEY (id);

ALTER TABLE refresh_tokens ADD CONSTRAINT pk_refresh_tokens PRIMARY KEY (id);

ALTER TABLE o_auth_clients ADD CONSTRAINT pk_o_auth_clients PRIMARY KEY (id);

ALTER TABLE api_keys ADD CONSTRAINT pk_api_keys PRIMARY KEY (id);

CREATE TABLE user_logins (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    provider character varying(50) NOT NULL,
    provider_user_id character varying(100) NOT NULL,
    provider_display_name character varying(200),
    last_login_at timestamp with time zone,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_user_logins PRIMARY KEY (id),
    CONSTRAINT fk_user_logins_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE INDEX ix_api_keys_key_prefix ON api_keys (key_prefix);

CREATE INDEX ix_user_logins_id ON user_logins (id);

CREATE UNIQUE INDEX ix_user_logins_provider_provider_user_id ON user_logins (provider, provider_user_id);

CREATE INDEX ix_user_logins_user_id ON user_logins (user_id);

ALTER TABLE api_keys ADD CONSTRAINT fk_api_keys_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE;

ALTER TABLE "OpenIddictAuthorizations" ADD CONSTRAINT fk_open_iddict_authorizations_open_iddict_applications_application FOREIGN KEY (application_id) REFERENCES "OpenIddictApplications" (id);

ALTER TABLE "OpenIddictTokens" ADD CONSTRAINT fk_open_iddict_tokens_open_iddict_applications_application_id FOREIGN KEY (application_id) REFERENCES "OpenIddictApplications" (id);

ALTER TABLE "OpenIddictTokens" ADD CONSTRAINT fk_open_iddict_tokens_open_iddict_authorizations_authorization_id FOREIGN KEY (authorization_id) REFERENCES "OpenIddictAuthorizations" (id);

ALTER TABLE refresh_tokens ADD CONSTRAINT fk_refresh_tokens_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE;

ALTER TABLE user_roles ADD CONSTRAINT fk_user_roles_roles_role_id FOREIGN KEY (role_id) REFERENCES roles (id) ON DELETE CASCADE;

ALTER TABLE user_roles ADD CONSTRAINT fk_user_roles_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250622153945_ConsolidateDbContextAndAddUserLogin', '10.0.12');

COMMIT;

