START TRANSACTION;
DROP TABLE "ApiKeys";

DROP TABLE "OAuthClients";

DROP TABLE "OpenIddictScopes";

DROP TABLE "OpenIddictTokens";

DROP TABLE "RefreshTokens";

DROP TABLE "UserRoles";

DROP TABLE "OpenIddictAuthorizations";

DROP TABLE "Roles";

DROP TABLE "Users";

DROP TABLE "OpenIddictApplications";

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250622090100_InitialCreate';

COMMIT;

