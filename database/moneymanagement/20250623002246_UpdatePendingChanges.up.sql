START TRANSACTION;
ALTER TABLE "SharedExpenseParticipants" DROP CONSTRAINT "FK_SharedExpenseParticipants_SharedExpenses_SharedExpenseId";

ALTER TABLE "Jars" DROP CONSTRAINT "PK_Jars";

ALTER TABLE "Budgets" DROP CONSTRAINT "PK_Budgets";

ALTER TABLE "SharedExpenses" DROP CONSTRAINT "PK_SharedExpenses";

ALTER TABLE "SharedExpenseParticipants" DROP CONSTRAINT "PK_SharedExpenseParticipants";

ALTER TABLE "Jars" RENAME TO jars;

ALTER TABLE "Budgets" RENAME TO budgets;

ALTER TABLE "SharedExpenses" RENAME TO shared_expenses;

ALTER TABLE "SharedExpenseParticipants" RENAME TO shared_expense_participants;

ALTER TABLE jars RENAME COLUMN "Notes" TO notes;

ALTER TABLE jars RENAME COLUMN "Name" TO name;

ALTER TABLE jars RENAME COLUMN "Description" TO description;

ALTER TABLE jars RENAME COLUMN "Balance" TO balance;

ALTER TABLE jars RENAME COLUMN "Id" TO id;

ALTER TABLE jars RENAME COLUMN "UserId" TO user_id;

ALTER TABLE jars RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE jars RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE jars RENAME COLUMN "TargetAmount" TO target_amount;

ALTER TABLE jars RENAME COLUMN "JarType" TO jar_type;

ALTER TABLE jars RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE jars RENAME COLUMN "IsActive" TO is_active;

ALTER TABLE jars RENAME COLUMN "IconName" TO icon_name;

ALTER TABLE jars RENAME COLUMN "DisplayOrder" TO display_order;

ALTER TABLE jars RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE jars RENAME COLUMN "CreateBy" TO create_by;

ALTER TABLE jars RENAME COLUMN "ColorCode" TO color_code;

ALTER TABLE jars RENAME COLUMN "AllocationPercentage" TO allocation_percentage;

ALTER INDEX "IX_Jars_Id" RENAME TO ix_jars_id;

ALTER TABLE budgets RENAME COLUMN "Status" TO status;

ALTER TABLE budgets RENAME COLUMN "Period" TO period;

ALTER TABLE budgets RENAME COLUMN "Notes" TO notes;

ALTER TABLE budgets RENAME COLUMN "Name" TO name;

ALTER TABLE budgets RENAME COLUMN "Description" TO description;

ALTER TABLE budgets RENAME COLUMN "Category" TO category;

ALTER TABLE budgets RENAME COLUMN "Id" TO id;

ALTER TABLE budgets RENAME COLUMN "UserId" TO user_id;

ALTER TABLE budgets RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE budgets RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE budgets RENAME COLUMN "StartDate" TO start_date;

ALTER TABLE budgets RENAME COLUMN "SpentAmount" TO spent_amount;

ALTER TABLE budgets RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE budgets RENAME COLUMN "EndDate" TO end_date;

ALTER TABLE budgets RENAME COLUMN "EnableNotifications" TO enable_notifications;

ALTER TABLE budgets RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE budgets RENAME COLUMN "CreateBy" TO create_by;

ALTER TABLE budgets RENAME COLUMN "BudgetAmount" TO budget_amount;

ALTER TABLE budgets RENAME COLUMN "AlertThreshold" TO alert_threshold;

ALTER INDEX "IX_Budgets_Id" RENAME TO ix_budgets_id;

ALTER TABLE shared_expenses RENAME COLUMN "Title" TO title;

ALTER TABLE shared_expenses RENAME COLUMN "Status" TO status;

ALTER TABLE shared_expenses RENAME COLUMN "Notes" TO notes;

ALTER TABLE shared_expenses RENAME COLUMN "Description" TO description;

ALTER TABLE shared_expenses RENAME COLUMN "Category" TO category;

ALTER TABLE shared_expenses RENAME COLUMN "Id" TO id;

ALTER TABLE shared_expenses RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE shared_expenses RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE shared_expenses RENAME COLUMN "TotalAmount" TO total_amount;

ALTER TABLE shared_expenses RENAME COLUMN "SettledAmount" TO settled_amount;

ALTER TABLE shared_expenses RENAME COLUMN "ReceiptImageUrl" TO receipt_image_url;

ALTER TABLE shared_expenses RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE shared_expenses RENAME COLUMN "GroupName" TO group_name;

ALTER TABLE shared_expenses RENAME COLUMN "ExpenseDate" TO expense_date;

ALTER TABLE shared_expenses RENAME COLUMN "CurrencyCode" TO currency_code;

ALTER TABLE shared_expenses RENAME COLUMN "CreatedByUserId" TO created_by_user_id;

ALTER TABLE shared_expenses RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE shared_expenses RENAME COLUMN "CreateBy" TO create_by;

ALTER INDEX "IX_SharedExpenses_Id" RENAME TO ix_shared_expenses_id;

ALTER TABLE shared_expense_participants RENAME COLUMN "Notes" TO notes;

ALTER TABLE shared_expense_participants RENAME COLUMN "Email" TO email;

ALTER TABLE shared_expense_participants RENAME COLUMN "Id" TO id;

ALTER TABLE shared_expense_participants RENAME COLUMN "UserId" TO user_id;

ALTER TABLE shared_expense_participants RENAME COLUMN "UpdatedAt" TO updated_at;

ALTER TABLE shared_expense_participants RENAME COLUMN "UpdateBy" TO update_by;

ALTER TABLE shared_expense_participants RENAME COLUMN "SharedExpenseId" TO shared_expense_id;

ALTER TABLE shared_expense_participants RENAME COLUMN "ShareAmount" TO share_amount;

ALTER TABLE shared_expense_participants RENAME COLUMN "SettledDate" TO settled_date;

ALTER TABLE shared_expense_participants RENAME COLUMN "PhoneNumber" TO phone_number;

ALTER TABLE shared_expense_participants RENAME COLUMN "PaymentMethod" TO payment_method;

ALTER TABLE shared_expense_participants RENAME COLUMN "ParticipantName" TO participant_name;

ALTER TABLE shared_expense_participants RENAME COLUMN "PaidAmount" TO paid_amount;

ALTER TABLE shared_expense_participants RENAME COLUMN "IsDeleted" TO is_deleted;

ALTER TABLE shared_expense_participants RENAME COLUMN "CreatedAt" TO created_at;

ALTER TABLE shared_expense_participants RENAME COLUMN "CreateBy" TO create_by;

ALTER INDEX "IX_SharedExpenseParticipants_Id" RENAME TO ix_shared_expense_participants_id;

ALTER TABLE jars ADD CONSTRAINT pk_jars PRIMARY KEY (id);

ALTER TABLE budgets ADD CONSTRAINT pk_budgets PRIMARY KEY (id);

ALTER TABLE shared_expenses ADD CONSTRAINT pk_shared_expenses PRIMARY KEY (id);

ALTER TABLE shared_expense_participants ADD CONSTRAINT pk_shared_expense_participants PRIMARY KEY (id);

ALTER TABLE shared_expense_participants ADD CONSTRAINT fk_shared_expense_participants_shared_expenses_shared_expense_ FOREIGN KEY (shared_expense_id) REFERENCES shared_expenses (id) ON DELETE CASCADE;

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250623002246_UpdatePendingChanges', '10.0.12');

COMMIT;

