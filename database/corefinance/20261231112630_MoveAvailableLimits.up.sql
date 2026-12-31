START TRANSACTION;
LOCK TABLE transactions, account_balance_states IN ACCESS EXCLUSIVE MODE;

LOCK TABLE accounts IN SHARE ROW EXCLUSIVE MODE;

DO $$
DECLARE
    negative bigint;
    locked_rows bigint;
BEGIN
    SELECT count(*) INTO negative FROM accounts WHERE type = 2 AND available_limit < 0;
    IF negative > 0 THEN
        RAISE EXCEPTION 'credit card accounts with a negative available_limit: %', negative;
    END IF;
    SELECT count(*) INTO locked_rows
    FROM transactions t
    JOIN accounts a ON a.id = t.account_id
    WHERE a.type = 2 AND t.is_balance_locked AND t.available_limit IS NOT NULL;
    IF locked_rows > 0 THEN
        RAISE EXCEPTION 'locked credit card transactions with an old available_limit: %', locked_rows;
    END IF;
END $$;

UPDATE accounts
SET credit_limit = coalesce(credit_limit, available_limit),
    available_limit = NULL
WHERE type = 2 AND available_limit IS NOT NULL;

UPDATE transactions t
SET available_limit_manual = coalesce(t.available_limit_manual, t.available_limit),
    available_limit = NULL
FROM accounts a
WHERE a.id = t.account_id AND a.type = 2 AND t.available_limit IS NOT NULL;

INSERT INTO account_balance_states (id, account_id, user_id, status, recalculate_from, due_at, failure_count)
SELECT gen_random_uuid(), id, user_id, 1, NULL, now() AT TIME ZONE 'UTC' + interval '1 hour', 0
FROM accounts
WHERE type = 2 AND user_id IS NOT NULL AND user_id <> '00000000-0000-0000-0000-000000000000'
ON CONFLICT (account_id) DO UPDATE
SET user_id = excluded.user_id,
    status = excluded.status,
    recalculate_from = excluded.recalculate_from,
    due_at = excluded.due_at,
    failure_count = excluded.failure_count;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261231112630_MoveAvailableLimits', '10.0.12');

COMMIT;

