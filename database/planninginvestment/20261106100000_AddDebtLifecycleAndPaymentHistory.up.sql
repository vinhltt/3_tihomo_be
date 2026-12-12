START TRANSACTION;
ALTER TABLE debts RENAME COLUMN creditor TO counterparty;

ALTER TABLE debts ADD direction integer NOT NULL DEFAULT 0;

ALTER TABLE debts ADD disbursement_origin integer;

ALTER TABLE debts ADD disbursement_transaction_id uuid;

ALTER TABLE debts ADD initial_balance numeric(18,2) NOT NULL DEFAULT 0.0;

ALTER TABLE debts ADD labels_sync_pending boolean NOT NULL DEFAULT FALSE;

ALTER TABLE debts ADD pending_disbursement_request jsonb;

ALTER TABLE debts ADD pending_operation integer NOT NULL DEFAULT 0;

ALTER TABLE debts ADD pending_schedule_request jsonb;

ALTER TABLE debts ADD schedule_method integer;

ALTER TABLE debts ADD schedule_version integer NOT NULL DEFAULT 0;

ALTER TABLE debts ADD start_date date NOT NULL DEFAULT DATE '-infinity';

ALTER TABLE debts ADD status integer NOT NULL DEFAULT 0;

UPDATE debts
SET initial_balance = current_balance,
    start_date = (COALESCE(created_at, now()) AT TIME ZONE INTERVAL '7 hours')::date,
    status = CASE WHEN is_active THEN 1 ELSE 3 END;
ALTER TABLE debts
    ALTER COLUMN direction DROP DEFAULT,
    ALTER COLUMN initial_balance DROP DEFAULT,
    ALTER COLUMN pending_operation DROP DEFAULT,
    ALTER COLUMN schedule_version DROP DEFAULT,
    ALTER COLUMN start_date DROP DEFAULT,
    ALTER COLUMN status DROP DEFAULT;

CREATE TABLE debt_payments (
    id uuid NOT NULL,
    debt_id uuid NOT NULL,
    principal numeric(18,2) NOT NULL,
    interest numeric(18,2) NOT NULL,
    payment_date date,
    status integer NOT NULL,
    counted_in_initial_balance boolean NOT NULL,
    transaction_id uuid,
    expected_transaction_id uuid,
    account_id uuid,
    client_idempotency_key uuid NOT NULL,
    pending_operation integer,
    cancelled_from_status integer,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    user_id uuid,
    CONSTRAINT pk_debt_payments PRIMARY KEY (id),
    CONSTRAINT fk_debt_payments_debts_debt_id FOREIGN KEY (debt_id) REFERENCES debts (id) ON DELETE RESTRICT
);

CREATE INDEX ix_debt_payments_debt_status ON debt_payments (debt_id, status);

CREATE INDEX ix_debt_payments_id ON debt_payments (id);

CREATE UNIQUE INDEX ux_debt_payments_user_client_key ON debt_payments (user_id, client_idempotency_key);

CREATE UNIQUE INDEX ux_debt_payments_user_expected_transaction ON debt_payments (user_id, expected_transaction_id) WHERE status <> 3;

CREATE UNIQUE INDEX ux_debt_payments_user_transaction ON debt_payments (user_id, transaction_id) WHERE status <> 3;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261106100000_AddDebtLifecycleAndPaymentHistory', '10.0.12');

COMMIT;

