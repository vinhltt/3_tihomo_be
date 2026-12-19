CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;
CREATE TABLE accounts (
    id uuid NOT NULL,
    user_id uuid,
    name character varying(100) NOT NULL,
    type integer NOT NULL,
    card_number character varying(32),
    currency character varying(10) NOT NULL,
    initial_balance numeric(18,2) NOT NULL,
    current_balance numeric(18,2) NOT NULL,
    available_limit numeric(18,2),
    is_active boolean NOT NULL,
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_accounts PRIMARY KEY (id)
);

CREATE TABLE recurring_transaction_templates (
    id uuid NOT NULL,
    user_id uuid,
    account_id uuid,
    name character varying(200) NOT NULL,
    description character varying(500),
    amount numeric(18,2) NOT NULL,
    transaction_type integer NOT NULL,
    category character varying(100),
    frequency integer NOT NULL,
    custom_interval_days integer,
    next_execution_date timestamp without time zone NOT NULL,
    start_date timestamp without time zone NOT NULL,
    end_date timestamp without time zone,
    cron_expression character varying(100),
    is_active boolean NOT NULL,
    auto_generate boolean NOT NULL,
    days_in_advance integer NOT NULL,
    notes character varying(1000),
    created_at timestamp without time zone NOT NULL,
    updated_at timestamp without time zone NOT NULL,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_recurring_transaction_templates PRIMARY KEY (id),
    CONSTRAINT fk_recurring_transaction_templates_accounts_account_id FOREIGN KEY (account_id) REFERENCES accounts (id)
);

CREATE TABLE transactions (
    id uuid NOT NULL,
    account_id uuid,
    user_id uuid,
    transaction_date timestamp without time zone NOT NULL,
    revenue_amount numeric(18,2) NOT NULL,
    spent_amount numeric(18,2) NOT NULL,
    description character varying(500),
    balance numeric(18,2) NOT NULL,
    balance_compare numeric(18,2),
    available_limit numeric(18,2),
    available_limit_compare numeric(18,2),
    transaction_code character varying(50),
    sync_misa boolean NOT NULL,
    sync_sms boolean NOT NULL,
    vn boolean NOT NULL,
    category_summary character varying(200),
    note character varying(1000),
    import_from character varying(100),
    increase_credit_limit numeric(18,2),
    used_percent numeric(5,2),
    category_type integer NOT NULL,
    "group" character varying(100),
    created_at timestamp without time zone NOT NULL,
    updated_at timestamp without time zone NOT NULL,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_transactions PRIMARY KEY (id),
    CONSTRAINT fk_transactions_accounts_account_id FOREIGN KEY (account_id) REFERENCES accounts (id)
);

CREATE TABLE expected_transactions (
    id uuid NOT NULL,
    recurring_transaction_template_id uuid,
    user_id uuid,
    account_id uuid,
    actual_transaction_id uuid,
    expected_date timestamp without time zone NOT NULL,
    expected_amount numeric(18,2) NOT NULL,
    description character varying(500),
    transaction_type integer NOT NULL,
    category character varying(100),
    status integer NOT NULL,
    is_adjusted boolean NOT NULL,
    original_amount numeric(18,2),
    adjustment_reason character varying(500),
    notes character varying(1000),
    generated_at timestamp without time zone NOT NULL,
    processed_at timestamp without time zone,
    created_at timestamp without time zone NOT NULL,
    updated_at timestamp without time zone NOT NULL,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_expected_transactions PRIMARY KEY (id),
    CONSTRAINT fk_expected_transactions_accounts_account_id FOREIGN KEY (account_id) REFERENCES accounts (id),
    CONSTRAINT fk_expected_transactions_recurring_transaction_templates_recur FOREIGN KEY (recurring_transaction_template_id) REFERENCES recurring_transaction_templates (id),
    CONSTRAINT fk_expected_transactions_transactions_actual_transaction_id FOREIGN KEY (actual_transaction_id) REFERENCES transactions (id)
);

CREATE INDEX ix_accounts_id ON accounts (id);

CREATE INDEX ix_expected_transactions_account_id ON expected_transactions (account_id);

CREATE INDEX ix_expected_transactions_actual_transaction_id ON expected_transactions (actual_transaction_id);

CREATE INDEX ix_expected_transactions_id ON expected_transactions (id);

CREATE INDEX ix_expected_transactions_recurring_transaction_template_id ON expected_transactions (recurring_transaction_template_id);

CREATE INDEX ix_recurring_transaction_templates_account_id ON recurring_transaction_templates (account_id);

CREATE INDEX ix_recurring_transaction_templates_id ON recurring_transaction_templates (id);

CREATE INDEX ix_transactions_account_id ON transactions (account_id);

CREATE INDEX ix_transactions_id ON transactions (id);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250622083626_InitialCreate', '10.0.12');

COMMIT;

