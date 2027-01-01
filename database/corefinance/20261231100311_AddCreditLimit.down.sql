START TRANSACTION;
CREATE OR REPLACE FUNCTION guard_account_balance_lock() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'DELETE' THEN
        -- Even a lock only sets a marker that is a locked row of the account: a marker whose row is
        -- gone would leave the region open. A new account has no such row.
        IF NEW.last_locked_transaction_id IS DISTINCT FROM OLD.last_locked_transaction_id
           AND (current_setting('corefinance.balance_lock', true) IS DISTINCT FROM 'on'
                OR (NEW.last_locked_transaction_id IS NOT NULL AND NOT EXISTS (
                    SELECT FROM transactions
                    WHERE id = NEW.last_locked_transaction_id AND account_id = NEW.id
                      AND is_balance_locked))) THEN
            RAISE EXCEPTION USING ERRCODE = 'BL001', MESSAGE = balance_lock_date(
                coalesce(OLD.last_locked_transaction_id, NEW.last_locked_transaction_id));
        END IF;
        IF OLD.last_locked_transaction_id IS NULL
           OR (NEW.initial_balance, NEW.init_date, NEW.is_deleted)
              IS NOT DISTINCT FROM (OLD.initial_balance, OLD.init_date, OLD.is_deleted) THEN
            RETURN NEW;
        END IF;
    END IF;
    RAISE EXCEPTION USING ERRCODE = 'BL002',
        MESSAGE = balance_lock_date(OLD.last_locked_transaction_id);
END $$;

ALTER TABLE transactions DROP COLUMN available_limit_bank;

ALTER TABLE transactions DROP COLUMN available_limit_manual;

ALTER TABLE accounts DROP COLUMN credit_limit;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20261231100311_AddCreditLimit';

COMMIT;

