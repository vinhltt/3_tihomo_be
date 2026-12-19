CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;
CREATE TABLE "Budgets" (
    "Id" uuid NOT NULL,
    "UserId" uuid,
    "Name" character varying(200) NOT NULL,
    "Description" character varying(500),
    "Category" character varying(100),
    "BudgetAmount" numeric(18,2) NOT NULL,
    "SpentAmount" numeric(18,2) NOT NULL,
    "Period" integer NOT NULL,
    "StartDate" timestamp with time zone NOT NULL,
    "EndDate" timestamp with time zone NOT NULL,
    "Status" integer NOT NULL,
    "AlertThreshold" numeric,
    "EnableNotifications" boolean NOT NULL,
    "Notes" character varying(1000),
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_Budgets" PRIMARY KEY ("Id")
);

CREATE TABLE "Jars" (
    "Id" uuid NOT NULL,
    "UserId" uuid,
    "Name" character varying(200) NOT NULL,
    "Description" character varying(500),
    "JarType" integer NOT NULL,
    "Balance" numeric(18,2) NOT NULL,
    "TargetAmount" numeric(18,2),
    "AllocationPercentage" numeric,
    "IsActive" boolean NOT NULL,
    "ColorCode" character varying(7),
    "IconName" character varying(50),
    "DisplayOrder" integer NOT NULL,
    "Notes" character varying(1000),
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_Jars" PRIMARY KEY ("Id")
);

CREATE TABLE "SharedExpenses" (
    "Id" uuid NOT NULL,
    "CreatedByUserId" uuid,
    "Title" character varying(200) NOT NULL,
    "Description" character varying(500),
    "TotalAmount" numeric(18,2) NOT NULL,
    "SettledAmount" numeric(18,2) NOT NULL,
    "ExpenseDate" timestamp with time zone NOT NULL,
    "Category" character varying(100),
    "Status" integer NOT NULL,
    "GroupName" character varying(200),
    "CurrencyCode" character varying(3),
    "ReceiptImageUrl" character varying(500),
    "Notes" character varying(1000),
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_SharedExpenses" PRIMARY KEY ("Id")
);

CREATE TABLE "SharedExpenseParticipants" (
    "Id" uuid NOT NULL,
    "SharedExpenseId" uuid,
    "UserId" uuid,
    "ParticipantName" character varying(200),
    "Email" character varying(200),
    "PhoneNumber" character varying(20),
    "ShareAmount" numeric(18,2) NOT NULL,
    "PaidAmount" numeric(18,2) NOT NULL,
    "SettledDate" timestamp with time zone,
    "PaymentMethod" character varying(100),
    "Notes" character varying(500),
    "CreatedAt" timestamp with time zone,
    "UpdatedAt" timestamp with time zone,
    "CreateBy" text,
    "UpdateBy" text,
    "IsDeleted" text,
    CONSTRAINT "PK_SharedExpenseParticipants" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_SharedExpenseParticipants_SharedExpenses_SharedExpenseId" FOREIGN KEY ("SharedExpenseId") REFERENCES "SharedExpenses" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_Budget_UserId_Period" ON "Budgets" ("UserId", "Period");

CREATE INDEX "IX_Budget_UserId_Status" ON "Budgets" ("UserId", "Status");

CREATE INDEX "IX_Budgets_Id" ON "Budgets" ("Id");

CREATE INDEX "IX_Jar_UserId_JarType" ON "Jars" ("UserId", "JarType");

CREATE INDEX "IX_Jars_Id" ON "Jars" ("Id");

CREATE INDEX "IX_SharedExpenseParticipant_SharedExpenseId_UserId" ON "SharedExpenseParticipants" ("SharedExpenseId", "UserId");

CREATE INDEX "IX_SharedExpenseParticipants_Id" ON "SharedExpenseParticipants" ("Id");

CREATE INDEX "IX_SharedExpense_CreatedByUserId_Status" ON "SharedExpenses" ("CreatedByUserId", "Status");

CREATE INDEX "IX_SharedExpenses_Id" ON "SharedExpenses" ("Id");

INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
VALUES ('20250622083643_InitialCreate', '10.0.12');

COMMIT;

