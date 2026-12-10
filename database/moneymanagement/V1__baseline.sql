-- V1 baseline for moneymanagement: full schema of a database EF-migrated up to 20250623002246_UpdatePendingChanges.
-- Generated 2026-12-10 with pg_dump 17.6 --schema-only --no-owner --no-privileges --no-comments, then cleaned
-- (psql meta-commands, SET, search_path, version header). Runs only on an empty database; live databases
-- are baselined at version 1 by cutover.sh instead. Do not edit after it has been applied anywhere.

--
-- Name: budgets; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.budgets (
    id uuid NOT NULL,
    user_id uuid,
    name character varying(200) NOT NULL,
    description character varying(500),
    category character varying(100),
    budget_amount numeric(18,2) NOT NULL,
    spent_amount numeric(18,2) NOT NULL,
    period integer NOT NULL,
    start_date timestamp with time zone NOT NULL,
    end_date timestamp with time zone NOT NULL,
    status integer NOT NULL,
    alert_threshold numeric,
    enable_notifications boolean NOT NULL,
    notes character varying(1000),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: jars; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.jars (
    id uuid NOT NULL,
    user_id uuid,
    name character varying(200) NOT NULL,
    description character varying(500),
    jar_type integer NOT NULL,
    balance numeric(18,2) NOT NULL,
    target_amount numeric(18,2),
    allocation_percentage numeric,
    is_active boolean NOT NULL,
    color_code character varying(7),
    icon_name character varying(50),
    display_order integer NOT NULL,
    notes character varying(1000),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: shared_expense_participants; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.shared_expense_participants (
    id uuid NOT NULL,
    shared_expense_id uuid,
    user_id uuid,
    participant_name character varying(200),
    email character varying(200),
    phone_number character varying(20),
    share_amount numeric(18,2) NOT NULL,
    paid_amount numeric(18,2) NOT NULL,
    settled_date timestamp with time zone,
    payment_method character varying(100),
    notes character varying(500),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: shared_expenses; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.shared_expenses (
    id uuid NOT NULL,
    created_by_user_id uuid,
    title character varying(200) NOT NULL,
    description character varying(500),
    total_amount numeric(18,2) NOT NULL,
    settled_amount numeric(18,2) NOT NULL,
    expense_date timestamp with time zone NOT NULL,
    category character varying(100),
    status integer NOT NULL,
    group_name character varying(200),
    currency_code character varying(3),
    receipt_image_url character varying(500),
    notes character varying(1000),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: budgets pk_budgets; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.budgets
    ADD CONSTRAINT pk_budgets PRIMARY KEY (id);

--
-- Name: jars pk_jars; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.jars
    ADD CONSTRAINT pk_jars PRIMARY KEY (id);

--
-- Name: shared_expense_participants pk_shared_expense_participants; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.shared_expense_participants
    ADD CONSTRAINT pk_shared_expense_participants PRIMARY KEY (id);

--
-- Name: shared_expenses pk_shared_expenses; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.shared_expenses
    ADD CONSTRAINT pk_shared_expenses PRIMARY KEY (id);

--
-- Name: IX_Budget_UserId_Period; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_Budget_UserId_Period" ON public.budgets USING btree (user_id, period);

--
-- Name: IX_Budget_UserId_Status; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_Budget_UserId_Status" ON public.budgets USING btree (user_id, status);

--
-- Name: IX_Jar_UserId_JarType; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_Jar_UserId_JarType" ON public.jars USING btree (user_id, jar_type);

--
-- Name: IX_SharedExpenseParticipant_SharedExpenseId_UserId; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_SharedExpenseParticipant_SharedExpenseId_UserId" ON public.shared_expense_participants USING btree (shared_expense_id, user_id);

--
-- Name: IX_SharedExpense_CreatedByUserId_Status; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_SharedExpense_CreatedByUserId_Status" ON public.shared_expenses USING btree (created_by_user_id, status);

--
-- Name: ix_budgets_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_budgets_id ON public.budgets USING btree (id);

--
-- Name: ix_jars_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_jars_id ON public.jars USING btree (id);

--
-- Name: ix_shared_expense_participants_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_shared_expense_participants_id ON public.shared_expense_participants USING btree (id);

--
-- Name: ix_shared_expenses_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_shared_expenses_id ON public.shared_expenses USING btree (id);

--
-- Name: shared_expense_participants fk_shared_expense_participants_shared_expenses_shared_expense_; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.shared_expense_participants
    ADD CONSTRAINT fk_shared_expense_participants_shared_expenses_shared_expense_ FOREIGN KEY (shared_expense_id) REFERENCES public.shared_expenses(id) ON DELETE CASCADE;
