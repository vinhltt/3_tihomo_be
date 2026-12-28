START TRANSACTION;
LOCK TABLE transactions, account_balance_states IN ACCESS EXCLUSIVE MODE;

UPDATE transactions
SET balance_manual = coalesce(balance_manual, balance),
    balance_bank = coalesce(balance_bank, balance_compare),
    balance = NULL;

INSERT INTO account_balance_states (id, account_id, user_id, status, recalculate_from, due_at, failure_count)
SELECT gen_random_uuid(), id, user_id, 1, NULL, now() AT TIME ZONE 'UTC', 0
FROM accounts
WHERE user_id IS NOT NULL AND user_id <> '00000000-0000-0000-0000-000000000000'
ON CONFLICT (account_id) DO UPDATE
SET user_id = excluded.user_id,
    status = excluded.status,
    recalculate_from = excluded.recalculate_from,
    due_at = excluded.due_at,
    failure_count = excluded.failure_count;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261228135614_MoveBalancesToManual', '10.0.12');

COMMIT;

