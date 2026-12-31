START TRANSACTION;
ALTER TABLE transactions ADD is_balance_locked boolean NOT NULL DEFAULT FALSE;

ALTER TABLE accounts ADD last_locked_transaction_id uuid;

-- '-' only when the refused write concerns no marker at all.
CREATE FUNCTION balance_lock_date(marker uuid) RETURNS text LANGUAGE sql STABLE AS $$
    SELECT coalesce((SELECT to_char(transaction_date + interval '7 hours', 'YYYY-MM-DD')
                     FROM transactions WHERE id = marker), '-')
$$;

CREATE FUNCTION guard_transaction_balance_lock() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    marked boolean := current_setting('corefinance.balance_lock', true) IS NOT DISTINCT FROM 'on';
    editable text[] := ARRAY['description', 'debt_id', 'debt_link_id', 'debt_link_kind',
                             'debt_link_permanent', 'updated_at', 'update_by'];
    refused boolean;
    entering boolean := true;
    account uuid;
    marker uuid;
BEGIN
    IF TG_OP = 'DELETE' THEN
        -- Only locked rows reach a delete.
        account := OLD.account_id;
        refused := true;
    ELSIF TG_OP = 'UPDATE' AND (OLD.is_balance_locked OR (marked AND NEW.is_balance_locked)) THEN
        -- A locked row, or one being locked.
        account := OLD.account_id;
        IF marked THEN
            editable := editable || 'is_balance_locked'::text;
        END IF;
        -- Every other column, a future one included, keeps its value; null and '' are equal except
        -- in is_deleted.
        refused := EXISTS (
            SELECT FROM jsonb_each(to_jsonb(OLD) - editable) AS o
            JOIN jsonb_each(to_jsonb(NEW) - editable) AS n USING (key)
            WHERE o.value IS DISTINCT FROM n.value
              AND (key = 'is_deleted' OR o.value NOT IN ('null', '""') OR n.value NOT IN ('null', '""')));
    ELSE
        account := NEW.account_id;
        -- Only a lock sets the flag, and only on an existing row.
        refused := NEW.is_balance_locked;
        IF TG_OP = 'UPDATE' THEN
            entering := (NEW.account_id, NEW.transaction_date, NEW.no, NEW.id, NEW.is_deleted)
                IS DISTINCT FROM (OLD.account_id, OLD.transaction_date, OLD.no, OLD.id, OLD.is_deleted);
        END IF;
        IF NOT refused AND entering AND NEW.is_deleted IS NULL THEN
            -- FOR SHARE waits for a running lock or unlock, even when the writer holds no account lock.
            SELECT last_locked_transaction_id INTO marker FROM accounts WHERE id = account FOR SHARE;
            refused := EXISTS (
                SELECT FROM transactions m
                WHERE m.id = marker
                  AND (NEW.transaction_date, NEW.no IS NULL, coalesce(NEW.no, 0), NEW.id)
                      <= (m.transaction_date, m.no IS NULL, coalesce(m.no, 0), m.id));
        END IF;
    END IF;

    IF refused THEN
        SELECT last_locked_transaction_id INTO marker FROM accounts WHERE id = account;
        RAISE EXCEPTION USING ERRCODE = 'BL001', MESSAGE = balance_lock_date(marker);
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER balance_lock_insert BEFORE INSERT ON transactions
    FOR EACH ROW EXECUTE FUNCTION guard_transaction_balance_lock();

-- The filter keeps the recalculation of unlocked rows out of the function.
CREATE TRIGGER balance_lock_update BEFORE UPDATE ON transactions
    FOR EACH ROW
    WHEN (OLD.is_balance_locked OR NEW.is_balance_locked
          OR (NEW.account_id, NEW.transaction_date, NEW.no, NEW.id, NEW.is_deleted)
             IS DISTINCT FROM (OLD.account_id, OLD.transaction_date, OLD.no, OLD.id, OLD.is_deleted))
    EXECUTE FUNCTION guard_transaction_balance_lock();

CREATE TRIGGER balance_lock_delete BEFORE DELETE ON transactions
    FOR EACH ROW WHEN (OLD.is_balance_locked) EXECUTE FUNCTION guard_transaction_balance_lock();

CREATE FUNCTION guard_account_balance_lock() RETURNS trigger LANGUAGE plpgsql AS $$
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

CREATE TRIGGER balance_lock_insert BEFORE INSERT ON accounts
    FOR EACH ROW WHEN (NEW.last_locked_transaction_id IS NOT NULL)
    EXECUTE FUNCTION guard_account_balance_lock();

CREATE TRIGGER balance_lock_update BEFORE UPDATE ON accounts
    FOR EACH ROW
    WHEN (OLD.last_locked_transaction_id IS NOT NULL OR NEW.last_locked_transaction_id IS NOT NULL)
    EXECUTE FUNCTION guard_account_balance_lock();

CREATE TRIGGER balance_lock_delete BEFORE DELETE ON accounts
    FOR EACH ROW WHEN (OLD.last_locked_transaction_id IS NOT NULL)
    EXECUTE FUNCTION guard_account_balance_lock();

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261231031356_AddBalanceLock', '10.0.12');

COMMIT;

