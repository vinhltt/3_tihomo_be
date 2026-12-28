START TRANSACTION;
ALTER TABLE transactions ALTER COLUMN balance DROP NOT NULL;

ALTER TABLE transactions ADD balance_bank numeric(18,2);

ALTER TABLE transactions ADD balance_manual numeric(18,2);

CREATE TABLE account_balance_states (
    id uuid NOT NULL,
    account_id uuid NOT NULL,
    status integer NOT NULL,
    recalculate_from timestamp without time zone,
    due_at timestamp without time zone NOT NULL,
    failure_count integer NOT NULL,
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text,
    user_id uuid,
    CONSTRAINT pk_account_balance_states PRIMARY KEY (id),
    CONSTRAINT fk_account_balance_states_accounts_account_id FOREIGN KEY (account_id) REFERENCES accounts (id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX ix_account_balance_states_account_id ON account_balance_states (account_id);

CREATE INDEX ix_account_balance_states_id ON account_balance_states (id);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261228110123_AddTransactionBalanceColumns', '10.0.12');

COMMIT;

