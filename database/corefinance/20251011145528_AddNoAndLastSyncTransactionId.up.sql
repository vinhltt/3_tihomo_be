START TRANSACTION;
ALTER TABLE transactions ADD no double precision;

ALTER TABLE accounts ADD last_sync_transaction_id uuid;

ALTER TABLE accounts ADD no double precision;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20251011145528_AddNoAndLastSyncTransactionId', '10.0.12');

COMMIT;

