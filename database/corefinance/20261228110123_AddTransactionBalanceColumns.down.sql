START TRANSACTION;
DROP TABLE account_balance_states;

ALTER TABLE transactions DROP COLUMN balance_bank;

ALTER TABLE transactions DROP COLUMN balance_manual;

ALTER TABLE transactions ALTER COLUMN balance SET NOT NULL;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261228110123_AddTransactionBalanceColumns';

COMMIT;

