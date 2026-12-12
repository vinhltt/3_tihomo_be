START TRANSACTION;
DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250813053354_RemoveUserIdFromEntities';

COMMIT;

