START TRANSACTION;
UPDATE transactions SET updated_at = TIMESTAMP '-infinity' WHERE updated_at IS NULL;
ALTER TABLE transactions ALTER COLUMN updated_at SET NOT NULL;
ALTER TABLE transactions ALTER COLUMN updated_at SET DEFAULT TIMESTAMP '-infinity';

UPDATE transactions SET created_at = TIMESTAMP '-infinity' WHERE created_at IS NULL;
ALTER TABLE transactions ALTER COLUMN created_at SET NOT NULL;
ALTER TABLE transactions ALTER COLUMN created_at SET DEFAULT TIMESTAMP '-infinity';

UPDATE recurring_transaction_templates SET updated_at = TIMESTAMP '-infinity' WHERE updated_at IS NULL;
ALTER TABLE recurring_transaction_templates ALTER COLUMN updated_at SET NOT NULL;
ALTER TABLE recurring_transaction_templates ALTER COLUMN updated_at SET DEFAULT TIMESTAMP '-infinity';

UPDATE recurring_transaction_templates SET created_at = TIMESTAMP '-infinity' WHERE created_at IS NULL;
ALTER TABLE recurring_transaction_templates ALTER COLUMN created_at SET NOT NULL;
ALTER TABLE recurring_transaction_templates ALTER COLUMN created_at SET DEFAULT TIMESTAMP '-infinity';

UPDATE expected_transactions SET updated_at = TIMESTAMP '-infinity' WHERE updated_at IS NULL;
ALTER TABLE expected_transactions ALTER COLUMN updated_at SET NOT NULL;
ALTER TABLE expected_transactions ALTER COLUMN updated_at SET DEFAULT TIMESTAMP '-infinity';

UPDATE expected_transactions SET created_at = TIMESTAMP '-infinity' WHERE created_at IS NULL;
ALTER TABLE expected_transactions ALTER COLUMN created_at SET NOT NULL;
ALTER TABLE expected_transactions ALTER COLUMN created_at SET DEFAULT TIMESTAMP '-infinity';

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250813034500_FixUserIdMappingAndPendingChanges';

COMMIT;

