START TRANSACTION;
ALTER TABLE transactions DROP COLUMN no;

ALTER TABLE accounts DROP COLUMN last_sync_transaction_id;

ALTER TABLE accounts DROP COLUMN no;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20251011145528_AddNoAndLastSyncTransactionId';

COMMIT;

