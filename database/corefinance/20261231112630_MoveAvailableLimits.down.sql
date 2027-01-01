START TRANSACTION;
DO $$ BEGIN RAISE EXCEPTION 'irreversible: 20261231112630_MoveAvailableLimits'; END $$;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261231112630_MoveAvailableLimits';

COMMIT;

