START TRANSACTION;
ALTER TABLE "OpenIddictTokens" ALTER COLUMN type TYPE character varying(150);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261005142618_UpgradeOpenIddictTokenType', '10.0.12');

COMMIT;

