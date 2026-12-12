START TRANSACTION;
ALTER TABLE accounts ADD code character varying(50);

CREATE UNIQUE INDEX ix_accounts_code ON accounts (code) WHERE code IS NOT NULL;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20251011085703_AddCodeToAccount', '10.0.12');

COMMIT;

