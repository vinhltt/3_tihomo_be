START TRANSACTION;
DROP TABLE debt_payments;

ALTER TABLE debts DROP COLUMN direction;

ALTER TABLE debts DROP COLUMN disbursement_origin;

ALTER TABLE debts DROP COLUMN disbursement_transaction_id;

ALTER TABLE debts DROP COLUMN initial_balance;

ALTER TABLE debts DROP COLUMN labels_sync_pending;

ALTER TABLE debts DROP COLUMN pending_disbursement_request;

ALTER TABLE debts DROP COLUMN pending_operation;

ALTER TABLE debts DROP COLUMN pending_schedule_request;

ALTER TABLE debts DROP COLUMN schedule_method;

ALTER TABLE debts DROP COLUMN schedule_version;

ALTER TABLE debts DROP COLUMN start_date;

ALTER TABLE debts DROP COLUMN status;

ALTER TABLE debts RENAME COLUMN counterparty TO creditor;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261106100000_AddDebtLifecycleAndPaymentHistory';

COMMIT;

