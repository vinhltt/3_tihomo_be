START TRANSACTION;
ALTER TABLE shared_expense_participants DROP CONSTRAINT fk_shared_expense_participants_shared_expenses_shared_expense_;

ALTER TABLE jars DROP CONSTRAINT pk_jars;

ALTER TABLE budgets DROP CONSTRAINT pk_budgets;

ALTER TABLE shared_expenses DROP CONSTRAINT pk_shared_expenses;

ALTER TABLE shared_expense_participants DROP CONSTRAINT pk_shared_expense_participants;

ALTER TABLE jars RENAME TO "Jars";

ALTER TABLE budgets RENAME TO "Budgets";

ALTER TABLE shared_expenses RENAME TO "SharedExpenses";

ALTER TABLE shared_expense_participants RENAME TO "SharedExpenseParticipants";

ALTER TABLE "Jars" RENAME COLUMN notes TO "Notes";

ALTER TABLE "Jars" RENAME COLUMN name TO "Name";

ALTER TABLE "Jars" RENAME COLUMN description TO "Description";

ALTER TABLE "Jars" RENAME COLUMN balance TO "Balance";

ALTER TABLE "Jars" RENAME COLUMN id TO "Id";

ALTER TABLE "Jars" RENAME COLUMN user_id TO "UserId";

ALTER TABLE "Jars" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "Jars" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "Jars" RENAME COLUMN target_amount TO "TargetAmount";

ALTER TABLE "Jars" RENAME COLUMN jar_type TO "JarType";

ALTER TABLE "Jars" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "Jars" RENAME COLUMN is_active TO "IsActive";

ALTER TABLE "Jars" RENAME COLUMN icon_name TO "IconName";

ALTER TABLE "Jars" RENAME COLUMN display_order TO "DisplayOrder";

ALTER TABLE "Jars" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "Jars" RENAME COLUMN create_by TO "CreateBy";

ALTER TABLE "Jars" RENAME COLUMN color_code TO "ColorCode";

ALTER TABLE "Jars" RENAME COLUMN allocation_percentage TO "AllocationPercentage";

ALTER INDEX ix_jars_id RENAME TO "IX_Jars_Id";

ALTER TABLE "Budgets" RENAME COLUMN status TO "Status";

ALTER TABLE "Budgets" RENAME COLUMN period TO "Period";

ALTER TABLE "Budgets" RENAME COLUMN notes TO "Notes";

ALTER TABLE "Budgets" RENAME COLUMN name TO "Name";

ALTER TABLE "Budgets" RENAME COLUMN description TO "Description";

ALTER TABLE "Budgets" RENAME COLUMN category TO "Category";

ALTER TABLE "Budgets" RENAME COLUMN id TO "Id";

ALTER TABLE "Budgets" RENAME COLUMN user_id TO "UserId";

ALTER TABLE "Budgets" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "Budgets" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "Budgets" RENAME COLUMN start_date TO "StartDate";

ALTER TABLE "Budgets" RENAME COLUMN spent_amount TO "SpentAmount";

ALTER TABLE "Budgets" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "Budgets" RENAME COLUMN end_date TO "EndDate";

ALTER TABLE "Budgets" RENAME COLUMN enable_notifications TO "EnableNotifications";

ALTER TABLE "Budgets" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "Budgets" RENAME COLUMN create_by TO "CreateBy";

ALTER TABLE "Budgets" RENAME COLUMN budget_amount TO "BudgetAmount";

ALTER TABLE "Budgets" RENAME COLUMN alert_threshold TO "AlertThreshold";

ALTER INDEX ix_budgets_id RENAME TO "IX_Budgets_Id";

ALTER TABLE "SharedExpenses" RENAME COLUMN title TO "Title";

ALTER TABLE "SharedExpenses" RENAME COLUMN status TO "Status";

ALTER TABLE "SharedExpenses" RENAME COLUMN notes TO "Notes";

ALTER TABLE "SharedExpenses" RENAME COLUMN description TO "Description";

ALTER TABLE "SharedExpenses" RENAME COLUMN category TO "Category";

ALTER TABLE "SharedExpenses" RENAME COLUMN id TO "Id";

ALTER TABLE "SharedExpenses" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "SharedExpenses" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "SharedExpenses" RENAME COLUMN total_amount TO "TotalAmount";

ALTER TABLE "SharedExpenses" RENAME COLUMN settled_amount TO "SettledAmount";

ALTER TABLE "SharedExpenses" RENAME COLUMN receipt_image_url TO "ReceiptImageUrl";

ALTER TABLE "SharedExpenses" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "SharedExpenses" RENAME COLUMN group_name TO "GroupName";

ALTER TABLE "SharedExpenses" RENAME COLUMN expense_date TO "ExpenseDate";

ALTER TABLE "SharedExpenses" RENAME COLUMN currency_code TO "CurrencyCode";

ALTER TABLE "SharedExpenses" RENAME COLUMN created_by_user_id TO "CreatedByUserId";

ALTER TABLE "SharedExpenses" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "SharedExpenses" RENAME COLUMN create_by TO "CreateBy";

ALTER INDEX ix_shared_expenses_id RENAME TO "IX_SharedExpenses_Id";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN notes TO "Notes";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN email TO "Email";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN id TO "Id";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN user_id TO "UserId";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN updated_at TO "UpdatedAt";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN update_by TO "UpdateBy";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN shared_expense_id TO "SharedExpenseId";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN share_amount TO "ShareAmount";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN settled_date TO "SettledDate";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN phone_number TO "PhoneNumber";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN payment_method TO "PaymentMethod";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN participant_name TO "ParticipantName";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN paid_amount TO "PaidAmount";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN is_deleted TO "IsDeleted";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN created_at TO "CreatedAt";

ALTER TABLE "SharedExpenseParticipants" RENAME COLUMN create_by TO "CreateBy";

ALTER INDEX ix_shared_expense_participants_id RENAME TO "IX_SharedExpenseParticipants_Id";

ALTER TABLE "Jars" ADD CONSTRAINT "PK_Jars" PRIMARY KEY ("Id");

ALTER TABLE "Budgets" ADD CONSTRAINT "PK_Budgets" PRIMARY KEY ("Id");

ALTER TABLE "SharedExpenses" ADD CONSTRAINT "PK_SharedExpenses" PRIMARY KEY ("Id");

ALTER TABLE "SharedExpenseParticipants" ADD CONSTRAINT "PK_SharedExpenseParticipants" PRIMARY KEY ("Id");

ALTER TABLE "SharedExpenseParticipants" ADD CONSTRAINT "FK_SharedExpenseParticipants_SharedExpenses_SharedExpenseId" FOREIGN KEY ("SharedExpenseId") REFERENCES "SharedExpenses" ("Id") ON DELETE CASCADE;

DELETE FROM "__EFMigrationsHistory"
WHERE migration_id = '20250623002246_UpdatePendingChanges';

COMMIT;

