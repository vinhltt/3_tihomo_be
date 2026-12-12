START TRANSACTION;
DROP INDEX ix_transactions_user_debt;

DROP INDEX ux_transactions_user_debt_creation_ref;

DROP INDEX ux_transactions_user_debt_link;

DROP INDEX ux_expected_user_debt_version_installment;

ALTER TABLE transactions DROP COLUMN debt_creation_ref;

ALTER TABLE transactions DROP COLUMN debt_id;

ALTER TABLE transactions DROP COLUMN debt_link_id;

ALTER TABLE transactions DROP COLUMN debt_link_kind;

ALTER TABLE transactions DROP COLUMN debt_link_permanent;

ALTER TABLE expected_transactions DROP COLUMN cancelled_by_settlement;

ALTER TABLE expected_transactions DROP COLUMN debt_counterparty;

ALTER TABLE expected_transactions DROP COLUMN debt_id;

ALTER TABLE expected_transactions DROP COLUMN debt_installment_no;

ALTER TABLE expected_transactions DROP COLUMN debt_name;

ALTER TABLE expected_transactions DROP COLUMN debt_schedule_version;

ALTER TABLE expected_transactions DROP COLUMN interest_amount;

ALTER TABLE expected_transactions DROP COLUMN original_interest_amount;

ALTER TABLE expected_transactions DROP COLUMN original_principal_amount;

ALTER TABLE expected_transactions DROP COLUMN principal_amount;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions';

COMMIT;

