START TRANSACTION;
ALTER TABLE transactions ALTER COLUMN updated_at DROP NOT NULL;

ALTER TABLE transactions ALTER COLUMN created_at DROP NOT NULL;

ALTER TABLE recurring_transaction_templates ALTER COLUMN updated_at DROP NOT NULL;

ALTER TABLE recurring_transaction_templates ALTER COLUMN created_at DROP NOT NULL;

ALTER TABLE expected_transactions ALTER COLUMN updated_at DROP NOT NULL;

ALTER TABLE expected_transactions ALTER COLUMN created_at DROP NOT NULL;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250813034500_FixUserIdMappingAndPendingChanges', '10.0.12');

COMMIT;

