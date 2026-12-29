START TRANSACTION;
DROP TABLE idempotency_records;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261229104817_AddIdempotencyRecords';

COMMIT;

