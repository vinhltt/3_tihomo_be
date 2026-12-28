START TRANSACTION;
DO $$ BEGIN RAISE EXCEPTION 'irreversible: 20261228135614_MoveBalancesToManual'; END $$;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261228135614_MoveBalancesToManual';

COMMIT;

