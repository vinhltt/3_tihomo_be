START TRANSACTION;
DROP TABLE expected_transactions;

DROP TABLE recurring_transaction_templates;

DROP TABLE transactions;

DROP TABLE accounts;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250622083626_InitialCreate';

COMMIT;

