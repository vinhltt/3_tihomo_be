START TRANSACTION;
ALTER TABLE debts DROP CONSTRAINT "PK_debts";

ALTER TABLE debts RENAME COLUMN "Notes" TO notes;

ALTER TABLE debts RENAME COLUMN "Name" TO name;

ALTER TABLE debts RENAME COLUMN "Description" TO description;

ALTER TABLE debts RENAME COLUMN "Creditor" TO creditor;

ALTER TABLE debts RENAME COLUMN "UserId" TO user_id;

ALTER TABLE debts RENAME COLUMN "TargetPayoffDate" TO target_payoff_date;

ALTER TABLE debts RENAME COLUMN "OriginalAmount" TO original_amount;

ALTER TABLE debts RENAME COLUMN "MinimumPayment" TO minimum_payment;

ALTER TABLE debts RENAME COLUMN "IsActive" TO is_active;

ALTER TABLE debts RENAME COLUMN "InterestRate" TO interest_rate;

ALTER TABLE debts RENAME COLUMN "DueDate" TO due_date;

ALTER TABLE debts RENAME COLUMN "DebtType" TO debt_type;

ALTER TABLE debts RENAME COLUMN "CurrentBalance" TO current_balance;

ALTER TABLE debts RENAME COLUMN "AccountNumber" TO account_number;

ALTER INDEX "IX_debts_id" RENAME TO ix_debts_id;

ALTER TABLE debts ADD CONSTRAINT pk_debts PRIMARY KEY (id);

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250623004833_AddSnakeCaseNamingConvention', '10.0.12');

COMMIT;

