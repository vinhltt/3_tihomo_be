START TRANSACTION;
CREATE TABLE idempotency_records (
    id uuid NOT NULL,
    source integer NOT NULL,
    idempotency_key character varying(200) NOT NULL,
    account_id uuid NOT NULL,
    request_hash character varying(64) NOT NULL,
    transaction_ids uuid[] NOT NULL,
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text,
    user_id uuid,
    CONSTRAINT pk_idempotency_records PRIMARY KEY (id)
);

CREATE INDEX ix_idempotency_records_id ON idempotency_records (id);

CREATE UNIQUE INDEX ux_idempotency_records_user_source_key ON idempotency_records (user_id, source, idempotency_key);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261229104817_AddIdempotencyRecords', '10.0.12');

COMMIT;

