START TRANSACTION;
ALTER TABLE transactions ADD debt_creation_ref uuid;

ALTER TABLE transactions ADD debt_id uuid;

ALTER TABLE transactions ADD debt_link_id uuid;

ALTER TABLE transactions ADD debt_link_kind integer;

ALTER TABLE transactions ADD debt_link_permanent boolean NOT NULL DEFAULT FALSE;

ALTER TABLE expected_transactions ADD cancelled_by_settlement boolean NOT NULL DEFAULT FALSE;

ALTER TABLE expected_transactions ADD debt_counterparty character varying(200);

ALTER TABLE expected_transactions ADD debt_id uuid;

ALTER TABLE expected_transactions ADD debt_installment_no integer;

ALTER TABLE expected_transactions ADD debt_name character varying(200);

ALTER TABLE expected_transactions ADD debt_schedule_version integer;

ALTER TABLE expected_transactions ADD interest_amount numeric(18,2);

ALTER TABLE expected_transactions ADD original_interest_amount numeric(18,2);

ALTER TABLE expected_transactions ADD original_principal_amount numeric(18,2);

ALTER TABLE expected_transactions ADD principal_amount numeric(18,2);

CREATE INDEX ix_transactions_user_debt ON transactions (user_id, debt_id) WHERE debt_id IS NOT NULL;

CREATE UNIQUE INDEX ux_transactions_user_debt_creation_ref ON transactions (user_id, debt_creation_ref) WHERE debt_creation_ref IS NOT NULL;

CREATE UNIQUE INDEX ux_transactions_user_debt_link ON transactions (user_id, debt_link_id) WHERE debt_link_id IS NOT NULL;

CREATE UNIQUE INDEX ux_expected_user_debt_version_installment ON expected_transactions (user_id, debt_id, debt_schedule_version, debt_installment_no) WHERE debt_id IS NOT NULL;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions', '10.0.12');

COMMIT;

