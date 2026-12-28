START TRANSACTION;
ALTER TABLE accounts DROP COLUMN init_date;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261227114414_AddAccountInitDate';

COMMIT;

