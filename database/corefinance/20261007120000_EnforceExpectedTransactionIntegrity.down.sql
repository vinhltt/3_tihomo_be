START TRANSACTION;
DROP INDEX ux_expected_template_day;

DROP INDEX ux_expected_actual_transaction;

CREATE INDEX ix_expected_transactions_actual_transaction_id ON expected_transactions (actual_transaction_id);

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261007120000_EnforceExpectedTransactionIntegrity';

COMMIT;

