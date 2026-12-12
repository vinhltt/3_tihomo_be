START TRANSACTION;
DROP INDEX ix_expected_transactions_actual_transaction_id;

CREATE UNIQUE INDEX ux_expected_actual_transaction ON expected_transactions (actual_transaction_id) WHERE actual_transaction_id IS NOT NULL;

CREATE UNIQUE INDEX ux_expected_template_day ON expected_transactions (recurring_transaction_template_id, ((expected_date)::date)) WHERE recurring_transaction_template_id IS NOT NULL;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261007120000_EnforceExpectedTransactionIntegrity', '10.0.12');

COMMIT;

