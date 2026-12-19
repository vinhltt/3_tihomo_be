START TRANSACTION;
DROP INDEX ix_accounts_code;

ALTER TABLE accounts DROP COLUMN code;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20251011085703_AddCodeToAccount';

COMMIT;

