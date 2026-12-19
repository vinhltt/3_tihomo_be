START TRANSACTION;
ALTER TABLE debts DROP CONSTRAINT pk_debts;

ALTER TABLE debts RENAME COLUMN notes TO "Notes";

ALTER TABLE debts RENAME COLUMN name TO "Name";

ALTER TABLE debts RENAME COLUMN description TO "Description";

ALTER TABLE debts RENAME COLUMN creditor TO "Creditor";

ALTER TABLE debts RENAME COLUMN user_id TO "UserId";

ALTER TABLE debts RENAME COLUMN target_payoff_date TO "TargetPayoffDate";

ALTER TABLE debts RENAME COLUMN original_amount TO "OriginalAmount";

ALTER TABLE debts RENAME COLUMN minimum_payment TO "MinimumPayment";

ALTER TABLE debts RENAME COLUMN is_active TO "IsActive";

ALTER TABLE debts RENAME COLUMN interest_rate TO "InterestRate";

ALTER TABLE debts RENAME COLUMN due_date TO "DueDate";

ALTER TABLE debts RENAME COLUMN debt_type TO "DebtType";

ALTER TABLE debts RENAME COLUMN current_balance TO "CurrentBalance";

ALTER TABLE debts RENAME COLUMN account_number TO "AccountNumber";

ALTER INDEX ix_debts_id RENAME TO "IX_debts_id";

ALTER TABLE debts ADD CONSTRAINT "PK_debts" PRIMARY KEY (id);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250623004615_UpdatePendingChanges', '10.0.12');

COMMIT;

