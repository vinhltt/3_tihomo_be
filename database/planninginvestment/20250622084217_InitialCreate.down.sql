START TRANSACTION;
DROP TABLE debts;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250622084217_InitialCreate';

COMMIT;

