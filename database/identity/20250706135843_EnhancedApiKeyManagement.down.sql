START TRANSACTION;
DROP TABLE api_key_usage_logs;

DROP INDEX ix_api_keys_expires_at;

DROP INDEX ix_api_keys_status;

ALTER TABLE api_keys DROP COLUMN daily_usage_quota;

ALTER TABLE api_keys DROP COLUMN ip_whitelist;

ALTER TABLE api_keys DROP COLUMN last_reset_date;

ALTER TABLE api_keys DROP COLUMN rate_limit_per_minute;

ALTER TABLE api_keys DROP COLUMN revoked_at;

ALTER TABLE api_keys DROP COLUMN security_settings;

ALTER TABLE api_keys DROP COLUMN today_usage_count;

ALTER TABLE api_keys ALTER COLUMN usage_count TYPE integer;
ALTER TABLE api_keys ALTER COLUMN usage_count DROP DEFAULT;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250706135843_EnhancedApiKeyManagement';

COMMIT;

