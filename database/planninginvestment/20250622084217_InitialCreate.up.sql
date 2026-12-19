CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;
CREATE TABLE debts (
    id uuid NOT NULL,
    user_id uuid,
    name character varying(200) NOT NULL,
    description character varying(500),
    debt_type integer NOT NULL,
    original_amount numeric(18,2) NOT NULL,
    current_balance numeric(18,2) NOT NULL,
    interest_rate numeric(5,2),
    minimum_payment numeric(18,2),
    due_date timestamp with time zone,
    creditor character varying(200),
    account_number character varying(100),
    target_payoff_date timestamp with time zone,
    is_active boolean NOT NULL,
    notes character varying(1000),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_debts PRIMARY KEY (id)
);

CREATE INDEX ix_debts_id ON debts (id);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250622084217_InitialCreate', '10.0.12');

COMMIT;

