START TRANSACTION;
ALTER TABLE api_keys ALTER COLUMN usage_count TYPE bigint;
ALTER TABLE api_keys ALTER COLUMN usage_count SET DEFAULT 0;

ALTER TABLE api_keys ADD daily_usage_quota integer NOT NULL DEFAULT 10000;

ALTER TABLE api_keys ADD ip_whitelist text NOT NULL DEFAULT '';

ALTER TABLE api_keys ADD last_reset_date timestamp with time zone;

ALTER TABLE api_keys ADD rate_limit_per_minute integer NOT NULL DEFAULT 100;

ALTER TABLE api_keys ADD revoked_at timestamp with time zone;

ALTER TABLE api_keys ADD security_settings text NOT NULL DEFAULT '';

ALTER TABLE api_keys ADD today_usage_count integer NOT NULL DEFAULT 0;

CREATE TABLE api_key_usage_logs (
    id uuid NOT NULL,
    api_key_id uuid NOT NULL,
    timestamp timestamp with time zone NOT NULL,
    method character varying(10) NOT NULL,
    endpoint character varying(500) NOT NULL,
    status_code integer NOT NULL,
    response_time integer NOT NULL DEFAULT 0,
    ip_address character varying(45) NOT NULL,
    user_agent character varying(1000),
    request_size bigint NOT NULL DEFAULT 0,
    response_size bigint NOT NULL DEFAULT 0,
    error_message character varying(1000),
    request_id character varying(100),
    scopes_used text NOT NULL,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    CONSTRAINT pk_api_key_usage_logs PRIMARY KEY (id),
    CONSTRAINT fk_api_key_usage_logs_api_keys_api_key_id FOREIGN KEY (api_key_id) REFERENCES api_keys (id) ON DELETE CASCADE
);

CREATE INDEX ix_api_keys_expires_at ON api_keys (expires_at);

CREATE INDEX ix_api_keys_status ON api_keys (status);

CREATE INDEX ix_api_key_usage_logs_api_key_id ON api_key_usage_logs (api_key_id);

CREATE INDEX ix_api_key_usage_logs_api_key_id_timestamp ON api_key_usage_logs (api_key_id, timestamp);

CREATE INDEX ix_api_key_usage_logs_id ON api_key_usage_logs (id);

CREATE INDEX ix_api_key_usage_logs_ip_address ON api_key_usage_logs (ip_address);

CREATE INDEX ix_api_key_usage_logs_method ON api_key_usage_logs (method);

CREATE INDEX ix_api_key_usage_logs_status_code ON api_key_usage_logs (status_code);

CREATE INDEX ix_api_key_usage_logs_timestamp ON api_key_usage_logs (timestamp);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250706135843_EnhancedApiKeyManagement', '10.0.12');

COMMIT;

