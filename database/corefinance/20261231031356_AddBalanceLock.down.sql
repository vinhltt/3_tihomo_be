START TRANSACTION;
DROP TRIGGER balance_lock_insert ON transactions;
DROP TRIGGER balance_lock_update ON transactions;
DROP TRIGGER balance_lock_delete ON transactions;
DROP TRIGGER balance_lock_insert ON accounts;
DROP TRIGGER balance_lock_update ON accounts;
DROP TRIGGER balance_lock_delete ON accounts;
DROP FUNCTION guard_transaction_balance_lock();
DROP FUNCTION guard_account_balance_lock();
DROP FUNCTION balance_lock_date(uuid);

ALTER TABLE transactions DROP COLUMN is_balance_locked;

ALTER TABLE accounts DROP COLUMN last_locked_transaction_id;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261231031356_AddBalanceLock';

COMMIT;

