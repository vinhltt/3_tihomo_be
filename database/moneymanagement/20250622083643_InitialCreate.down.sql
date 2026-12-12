START TRANSACTION;
DROP TABLE "Budgets";

DROP TABLE "Jars";

DROP TABLE "SharedExpenseParticipants";

DROP TABLE "SharedExpenses";

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250622083643_InitialCreate';

COMMIT;

