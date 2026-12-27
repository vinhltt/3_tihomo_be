START TRANSACTION;
ALTER TABLE accounts ADD init_date date;

DO $$
DECLARE
    offending_rows bigint;
BEGIN
    SELECT count(*) INTO offending_rows
    FROM transactions AS t
    LEFT JOIN accounts AS a ON a.id = t.account_id
    WHERE t.is_deleted IS NULL
      AND (t.user_id IS NULL OR a.id IS NULL OR a.user_id IS DISTINCT FROM t.user_id);

    IF offending_rows > 0 THEN
        RAISE EXCEPTION 'AddAccountInitDate aborted: % live transaction row(s) have a missing owner, a missing account or an owner other than the account owner', offending_rows;
    END IF;
END $$;

UPDATE transactions AS t
SET no = numbered.new_no
FROM (
    SELECT id,
           coalesce(floor(max(no) OVER (PARTITION BY account_id, (transaction_date + interval '7 hours')::date)), 0)
           + row_number() OVER (PARTITION BY account_id, (transaction_date + interval '7 hours')::date, no IS NULL
                                ORDER BY transaction_date, created_at, id) AS new_no
    FROM transactions
) AS numbered
WHERE numbered.id = t.id AND t.no IS NULL;

UPDATE accounts AS a
SET init_date = coalesce(
    least(
        (SELECT (min(t.transaction_date) + interval '7 hours')::date
         FROM transactions AS t
         WHERE t.account_id = a.id AND t.is_deleted IS NULL),
        (a.created_at + interval '7 hours')::date),
    (now() AT TIME ZONE 'UTC' + interval '7 hours')::date);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20261227114414_AddAccountInitDate', '10.0.12');

COMMIT;

