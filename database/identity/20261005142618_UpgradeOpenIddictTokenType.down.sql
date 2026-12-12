START TRANSACTION;
ALTER TABLE "OpenIddictTokens" ALTER COLUMN type TYPE character varying(50);

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261005142618_UpgradeOpenIddictTokenType';

COMMIT;

