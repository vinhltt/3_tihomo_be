START TRANSACTION;
ALTER TABLE transactions ADD available_limit_bank numeric(18,2);

ALTER TABLE transactions ADD available_limit_manual numeric(18,2);

ALTER TABLE accounts ADD credit_limit numeric(18,2);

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
        -- A stored credit limit is fixed, its first entry is not; the type may not move into or out of
        -- credit card (2).
        IF OLD.last_locked_transaction_id IS NULL
           OR ((NEW.initial_balance, NEW.init_date, NEW.is_deleted)
               IS NOT DISTINCT FROM (OLD.initial_balance, OLD.init_date, OLD.is_deleted)
               AND (OLD.credit_limit IS NULL OR NEW.credit_limit IS NOT DISTINCT FROM OLD.credit_limit)
               AND (NEW.type = 2) = (OLD.type = 2)) THEN
            RETURN NEW;
        END IF;
    END IF;
    RAISE EXCEPTION USING ERRCODE = 'BL002',
        MESSAGE = balance_lock_date(OLD.last_locked_transaction_id);
END $$;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261231100311_AddCreditLimit', '10.0.12');

COMMIT;

