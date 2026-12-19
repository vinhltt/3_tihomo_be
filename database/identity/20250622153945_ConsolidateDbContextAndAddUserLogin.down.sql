START TRANSACTION;
ALTER TABLE api_keys DROP CONSTRAINT fk_api_keys_users_user_id;

ALTER TABLE "OpenIddictAuthorizations" DROP CONSTRAINT fk_open_iddict_authorizations_open_iddict_applications_application;

ALTER TABLE "OpenIddictTokens" DROP CONSTRAINT fk_open_iddict_tokens_open_iddict_applications_application_id;

ALTER TABLE "OpenIddictTokens" DROP CONSTRAINT fk_open_iddict_tokens_open_iddict_authorizations_authorization_id;

ALTER TABLE refresh_tokens DROP CONSTRAINT fk_refresh_tokens_users_user_id;

ALTER TABLE user_roles DROP CONSTRAINT fk_user_roles_roles_role_id;

ALTER TABLE user_roles DROP CONSTRAINT fk_user_roles_users_user_id;

DROP TABLE user_logins;

ALTER TABLE users DROP CONSTRAINT pk_users;

ALTER TABLE roles DROP CONSTRAINT pk_roles;

ALTER TABLE "OpenIddictTokens" DROP CONSTRAINT pk_open_iddict_tokens;

ALTER TABLE "OpenIddictScopes" DROP CONSTRAINT pk_open_iddict_scopes;

ALTER TABLE "OpenIddictAuthorizations" DROP CONSTRAINT pk_open_iddict_authorizations;

ALTER TABLE "OpenIddictApplications" DROP CONSTRAINT pk_open_iddict_applications;

ALTER TABLE user_roles DROP CONSTRAINT pk_user_roles;

ALTER TABLE refresh_tokens DROP CONSTRAINT pk_refresh_tokens;

ALTER TABLE o_auth_clients DROP CONSTRAINT pk_o_auth_clients;

ALTER TABLE api_keys DROP CONSTRAINT pk_api_keys;

DROP INDEX ix_api_keys_key_prefix;

ALTER TABLE users DROP COLUMN name;

ALTER TABLE users DROP COLUMN picture_url;

ALTER TABLE api_keys DROP COLUMN description;

ALTER TABLE api_keys DROP COLUMN key_prefix;

ALTER TABLE users RENAME TO "Users";

ALTER TABLE roles RENAME TO "Roles";

ALTER TABLE user_roles RENAME TO "UserRoles";

ALTER TABLE refresh_tokens RENAME TO "RefreshTokens";

ALTER TABLE o_auth_clients RENAME TO "OAuthClients";

ALTER TABLE api_keys RENAME TO "ApiKeys";

ALTER TABLE "Users" RENAME COLUMN username TO "Username";

ALTER TABLE "Users" RENAME COLUMN email TO "Email";

ALTER TABLE "Users" RENAME COLUMN id TO "Id";

ALTER TABLE "Users" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "Users" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "Users" RENAME COLUMN password_hash TO "PasswordHash";

ALTER TABLE "Users" RENAME COLUMN last_login_at TO "LastLoginAt";

ALTER TABLE "Users" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "Users" RENAME COLUMN is_active TO "IsActive";

ALTER TABLE "Users" RENAME COLUMN google_id TO "GoogleId";

ALTER TABLE "Users" RENAME COLUMN full_name TO "FullName";

ALTER TABLE "Users" RENAME COLUMN email_confirmed TO "EmailConfirmed";

ALTER TABLE "Users" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "Users" RENAME COLUMN create_by TO "CreateBy";

ALTER TABLE "Users" RENAME COLUMN avatar_url TO "AvatarUrl";

ALTER INDEX ix_users_username RENAME TO "IX_Users_Username";

ALTER INDEX ix_users_id RENAME TO "IX_Users_Id";

ALTER INDEX ix_users_email RENAME TO "IX_Users_Email";

ALTER INDEX ix_users_google_id RENAME TO "IX_Users_GoogleId";

ALTER TABLE "Roles" RENAME COLUMN permissions TO "Permissions";

ALTER TABLE "Roles" RENAME COLUMN name TO "Name";

ALTER TABLE "Roles" RENAME COLUMN description TO "Description";

ALTER TABLE "Roles" RENAME COLUMN id TO "Id";

ALTER TABLE "Roles" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "Roles" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "Roles" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "Roles" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "Roles" RENAME COLUMN create_by TO "CreateBy";

ALTER INDEX ix_roles_name RENAME TO "IX_Roles_Name";

ALTER INDEX ix_roles_id RENAME TO "IX_Roles_Id";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN type TO "Type";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN subject TO "Subject";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN status TO "Status";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN properties TO "Properties";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN payload TO "Payload";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN id TO "Id";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN reference_id TO "ReferenceId";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN redemption_date TO "RedemptionDate";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN expiration_date TO "ExpirationDate";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN creation_date TO "CreationDate";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN concurrency_token TO "ConcurrencyToken";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN authorization_id TO "AuthorizationId";

ALTER TABLE "OpenIddictTokens" RENAME COLUMN application_id TO "ApplicationId";

ALTER INDEX ix_open_iddict_tokens_reference_id RENAME TO "IX_OpenIddictTokens_ReferenceId";

ALTER INDEX ix_open_iddict_tokens_authorization_id RENAME TO "IX_OpenIddictTokens_AuthorizationId";

ALTER INDEX ix_open_iddict_tokens_application_id_status_subject_type RENAME TO "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN resources TO "Resources";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN properties TO "Properties";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN name TO "Name";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN descriptions TO "Descriptions";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN description TO "Description";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN id TO "Id";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN display_names TO "DisplayNames";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN display_name TO "DisplayName";

ALTER TABLE "OpenIddictScopes" RENAME COLUMN concurrency_token TO "ConcurrencyToken";

ALTER INDEX ix_open_iddict_scopes_name RENAME TO "IX_OpenIddictScopes_Name";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN type TO "Type";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN subject TO "Subject";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN status TO "Status";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN scopes TO "Scopes";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN properties TO "Properties";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN id TO "Id";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN creation_date TO "CreationDate";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN concurrency_token TO "ConcurrencyToken";

ALTER TABLE "OpenIddictAuthorizations" RENAME COLUMN application_id TO "ApplicationId";

ALTER INDEX ix_open_iddict_authorizations_application_id_status_subject_type RENAME TO "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN settings TO "Settings";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN requirements TO "Requirements";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN properties TO "Properties";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN permissions TO "Permissions";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN id TO "Id";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN redirect_uris TO "RedirectUris";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN post_logout_redirect_uris TO "PostLogoutRedirectUris";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN json_web_key_set TO "JsonWebKeySet";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN display_names TO "DisplayNames";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN display_name TO "DisplayName";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN consent_type TO "ConsentType";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN concurrency_token TO "ConcurrencyToken";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN client_type TO "ClientType";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN client_secret TO "ClientSecret";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN client_id TO "ClientId";

ALTER TABLE "OpenIddictApplications" RENAME COLUMN application_type TO "ApplicationType";

ALTER INDEX ix_open_iddict_applications_client_id RENAME TO "IX_OpenIddictApplications_ClientId";

ALTER TABLE "UserRoles" RENAME COLUMN id TO "Id";

ALTER TABLE "UserRoles" RENAME COLUMN user_id TO "UserId";

ALTER TABLE "UserRoles" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "UserRoles" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "UserRoles" RENAME COLUMN role_id TO "RoleId";

ALTER TABLE "UserRoles" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "UserRoles" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "UserRoles" RENAME COLUMN create_by TO "CreateBy";

ALTER TABLE "UserRoles" RENAME COLUMN assigned_by TO "AssignedBy";

ALTER TABLE "UserRoles" RENAME COLUMN assigned_at TO "AssignedAt";

ALTER INDEX ix_user_roles_user_id_role_id RENAME TO "IX_UserRoles_UserId_RoleId";

ALTER INDEX ix_user_roles_role_id RENAME TO "IX_UserRoles_RoleId";

ALTER INDEX ix_user_roles_id RENAME TO "IX_UserRoles_Id";

ALTER TABLE "RefreshTokens" RENAME COLUMN token TO "Token";

ALTER TABLE "RefreshTokens" RENAME COLUMN id TO "Id";

ALTER TABLE "RefreshTokens" RENAME COLUMN user_id TO "UserId";

ALTER TABLE "RefreshTokens" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "RefreshTokens" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "RefreshTokens" RENAME COLUMN revoked_by TO "RevokedBy";

ALTER TABLE "RefreshTokens" RENAME COLUMN revoked_at TO "RevokedAt";

ALTER TABLE "RefreshTokens" RENAME COLUMN is_revoked TO "IsRevoked";

ALTER TABLE "RefreshTokens" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "RefreshTokens" RENAME COLUMN expires_at TO "ExpiresAt";

ALTER TABLE "RefreshTokens" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "RefreshTokens" RENAME COLUMN create_by TO "CreateBy";

ALTER INDEX ix_refresh_tokens_user_id RENAME TO "IX_RefreshTokens_UserId";

ALTER INDEX ix_refresh_tokens_token RENAME TO "IX_RefreshTokens_Token";

ALTER INDEX ix_refresh_tokens_id RENAME TO "IX_RefreshTokens_Id";

ALTER TABLE "OAuthClients" RENAME COLUMN type TO "Type";

ALTER TABLE "OAuthClients" RENAME COLUMN platform TO "Platform";

ALTER TABLE "OAuthClients" RENAME COLUMN name TO "Name";

ALTER TABLE "OAuthClients" RENAME COLUMN description TO "Description";

ALTER TABLE "OAuthClients" RENAME COLUMN id TO "Id";

ALTER TABLE "OAuthClients" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "OAuthClients" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "OAuthClients" RENAME COLUMN require_pkce TO "RequirePkce";

ALTER TABLE "OAuthClients" RENAME COLUMN refresh_token_lifetime TO "RefreshTokenLifetime";

ALTER TABLE "OAuthClients" RENAME COLUMN redirect_uris TO "RedirectUris";

ALTER TABLE "OAuthClients" RENAME COLUMN post_logout_redirect_uris TO "PostLogoutRedirectUris";

ALTER TABLE "OAuthClients" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "OAuthClients" RENAME COLUMN is_active TO "IsActive";

ALTER TABLE "OAuthClients" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "OAuthClients" RENAME COLUMN create_by TO "CreateBy";

ALTER TABLE "OAuthClients" RENAME COLUMN client_secret_hash TO "ClientSecretHash";

ALTER TABLE "OAuthClients" RENAME COLUMN client_id TO "ClientId";

ALTER TABLE "OAuthClients" RENAME COLUMN application_url TO "ApplicationUrl";

ALTER TABLE "OAuthClients" RENAME COLUMN allowed_scopes TO "AllowedScopes";

ALTER TABLE "OAuthClients" RENAME COLUMN allow_refresh_tokens TO "AllowRefreshTokens";

ALTER TABLE "OAuthClients" RENAME COLUMN access_token_lifetime TO "AccessTokenLifetime";

ALTER INDEX ix_o_auth_clients_id RENAME TO "IX_OAuthClients_Id";

ALTER INDEX ix_o_auth_clients_client_id RENAME TO "IX_OAuthClients_ClientId";

ALTER TABLE "ApiKeys" RENAME COLUMN status TO "Status";

ALTER TABLE "ApiKeys" RENAME COLUMN scopes TO "Scopes";

ALTER TABLE "ApiKeys" RENAME COLUMN name TO "Name";

ALTER TABLE "ApiKeys" RENAME COLUMN id TO "Id";

ALTER TABLE "ApiKeys" RENAME COLUMN user_id TO "UserId";

ALTER TABLE "ApiKeys" RENAME COLUMN usage_count TO "UsageCount";

ALTER TABLE "ApiKeys" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "ApiKeys" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "ApiKeys" RENAME COLUMN last_used_at TO "LastUsedAt";

ALTER TABLE "ApiKeys" RENAME COLUMN key_hash TO "KeyHash";

ALTER TABLE "ApiKeys" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "ApiKeys" RENAME COLUMN expires_at TO "ExpiresAt";

ALTER TABLE "ApiKeys" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "ApiKeys" RENAME COLUMN create_by TO "CreateBy";

ALTER INDEX ix_api_keys_user_id RENAME TO "IX_ApiKeys_UserId";

ALTER INDEX ix_api_keys_key_hash RENAME TO "IX_ApiKeys_KeyHash";

ALTER INDEX ix_api_keys_id RENAME TO "IX_ApiKeys_Id";

ALTER TABLE "Users" ADD CONSTRAINT "PK_Users" PRIMARY KEY ("Id");

ALTER TABLE "Roles" ADD CONSTRAINT "PK_Roles" PRIMARY KEY ("Id");

ALTER TABLE "OpenIddictTokens" ADD CONSTRAINT "PK_OpenIddictTokens" PRIMARY KEY ("Id");

ALTER TABLE "OpenIddictScopes" ADD CONSTRAINT "PK_OpenIddictScopes" PRIMARY KEY ("Id");

ALTER TABLE "OpenIddictAuthorizations" ADD CONSTRAINT "PK_OpenIddictAuthorizations" PRIMARY KEY ("Id");

ALTER TABLE "OpenIddictApplications" ADD CONSTRAINT "PK_OpenIddictApplications" PRIMARY KEY ("Id");

ALTER TABLE "UserRoles" ADD CONSTRAINT "PK_UserRoles" PRIMARY KEY ("Id");

ALTER TABLE "RefreshTokens" ADD CONSTRAINT "PK_RefreshTokens" PRIMARY KEY ("Id");

ALTER TABLE "OAuthClients" ADD CONSTRAINT "PK_OAuthClients" PRIMARY KEY ("Id");

ALTER TABLE "ApiKeys" ADD CONSTRAINT "PK_ApiKeys" PRIMARY KEY ("Id");

ALTER TABLE "ApiKeys" ADD CONSTRAINT "FK_ApiKeys_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE;

ALTER TABLE "OpenIddictAuthorizations" ADD CONSTRAINT "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~" FOREIGN KEY ("ApplicationId") REFERENCES "OpenIddictApplications" ("Id");

ALTER TABLE "OpenIddictTokens" ADD CONSTRAINT "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId" FOREIGN KEY ("ApplicationId") REFERENCES "OpenIddictApplications" ("Id");

ALTER TABLE "OpenIddictTokens" ADD CONSTRAINT "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId" FOREIGN KEY ("AuthorizationId") REFERENCES "OpenIddictAuthorizations" ("Id");

ALTER TABLE "RefreshTokens" ADD CONSTRAINT "FK_RefreshTokens_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE;

ALTER TABLE "UserRoles" ADD CONSTRAINT "FK_UserRoles_Roles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "Roles" ("Id") ON DELETE CASCADE;

ALTER TABLE "UserRoles" ADD CONSTRAINT "FK_UserRoles_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250622153945_ConsolidateDbContextAndAddUserLogin';

COMMIT;

