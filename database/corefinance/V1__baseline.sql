-- V1 baseline for corefinance: full schema of a database EF-migrated up to 20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions.
-- Generated 2026-12-10 with pg_dump 17.6 --schema-only --no-owner --no-privileges --no-comments, then cleaned
-- (psql meta-commands, SET, search_path, version header). Runs only on an empty database; live databases
-- are baselined at version 1 by cutover.sh instead. Do not edit after it has been applied anywhere.

--
-- Name: accounts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.accounts (
    id uuid NOT NULL,
    user_id uuid,
    name character varying(100) NOT NULL,
    type integer NOT NULL,
    card_number character varying(32),
    currency character varying(10) NOT NULL,
    initial_balance numeric(18,2) NOT NULL,
    current_balance numeric(18,2) NOT NULL,
    available_limit numeric(18,2),
    is_active boolean NOT NULL,
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text,
    code character varying(50),
    last_sync_transaction_id uuid,
    no double precision
);

--
-- Name: expected_transactions; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.expected_transactions (
    id uuid NOT NULL,
    recurring_transaction_template_id uuid,
    user_id uuid,
    account_id uuid,
    actual_transaction_id uuid,
    expected_date timestamp without time zone NOT NULL,
    expected_amount numeric(18,2) NOT NULL,
    description character varying(500),
    transaction_type integer NOT NULL,
    category character varying(100),
    status integer NOT NULL,
    is_adjusted boolean NOT NULL,
    original_amount numeric(18,2),
    adjustment_reason character varying(500),
    notes character varying(1000),
    generated_at timestamp without time zone NOT NULL,
    processed_at timestamp without time zone,
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text,
    cancelled_by_settlement boolean DEFAULT false NOT NULL,
    debt_counterparty character varying(200),
    debt_id uuid,
    debt_installment_no integer,
    debt_name character varying(200),
    debt_schedule_version integer,
    interest_amount numeric(18,2),
    original_interest_amount numeric(18,2),
    original_principal_amount numeric(18,2),
    principal_amount numeric(18,2)
);

--
-- Name: recurring_transaction_templates; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.recurring_transaction_templates (
    id uuid NOT NULL,
    user_id uuid,
    account_id uuid,
    name character varying(200) NOT NULL,
    description character varying(500),
    amount numeric(18,2) NOT NULL,
    transaction_type integer NOT NULL,
    category character varying(100),
    frequency integer NOT NULL,
    custom_interval_days integer,
    next_execution_date timestamp without time zone NOT NULL,
    start_date timestamp without time zone NOT NULL,
    end_date timestamp without time zone,
    cron_expression character varying(100),
    is_active boolean NOT NULL,
    auto_generate boolean NOT NULL,
    days_in_advance integer NOT NULL,
    notes character varying(1000),
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: transactions; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.transactions (
    id uuid NOT NULL,
    account_id uuid,
    user_id uuid,
    transaction_date timestamp without time zone NOT NULL,
    revenue_amount numeric(18,2) NOT NULL,
    spent_amount numeric(18,2) NOT NULL,
    description character varying(500),
    balance numeric(18,2) NOT NULL,
    balance_compare numeric(18,2),
    available_limit numeric(18,2),
    available_limit_compare numeric(18,2),
    transaction_code character varying(50),
    sync_misa boolean NOT NULL,
    sync_sms boolean NOT NULL,
    vn boolean NOT NULL,
    category_summary character varying(200),
    note character varying(1000),
    import_from character varying(100),
    increase_credit_limit numeric(18,2),
    used_percent numeric(5,2),
    category_type integer NOT NULL,
    "group" character varying(100),
    created_at timestamp without time zone,
    updated_at timestamp without time zone,
    create_by text,
    update_by text,
    is_deleted text,
    no double precision,
    debt_creation_ref uuid,
    debt_id uuid,
    debt_link_id uuid,
    debt_link_kind integer,
    debt_link_permanent boolean DEFAULT false NOT NULL
);

--
-- Name: accounts pk_accounts; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.accounts
    ADD CONSTRAINT pk_accounts PRIMARY KEY (id);

--
-- Name: expected_transactions pk_expected_transactions; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.expected_transactions
    ADD CONSTRAINT pk_expected_transactions PRIMARY KEY (id);

--
-- Name: recurring_transaction_templates pk_recurring_transaction_templates; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.recurring_transaction_templates
    ADD CONSTRAINT pk_recurring_transaction_templates PRIMARY KEY (id);

--
-- Name: transactions pk_transactions; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.transactions
    ADD CONSTRAINT pk_transactions PRIMARY KEY (id);

--
-- Name: ix_accounts_code; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_accounts_code ON public.accounts USING btree (code) WHERE (code IS NOT NULL);

--
-- Name: ix_accounts_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_accounts_id ON public.accounts USING btree (id);

--
-- Name: ix_expected_transactions_account_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_expected_transactions_account_id ON public.expected_transactions USING btree (account_id);

--
-- Name: ix_expected_transactions_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_expected_transactions_id ON public.expected_transactions USING btree (id);

--
-- Name: ix_expected_transactions_recurring_transaction_template_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_expected_transactions_recurring_transaction_template_id ON public.expected_transactions USING btree (recurring_transaction_template_id);

--
-- Name: ix_recurring_transaction_templates_account_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_recurring_transaction_templates_account_id ON public.recurring_transaction_templates USING btree (account_id);

--
-- Name: ix_recurring_transaction_templates_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_recurring_transaction_templates_id ON public.recurring_transaction_templates USING btree (id);

--
-- Name: ix_transactions_account_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_transactions_account_id ON public.transactions USING btree (account_id);

--
-- Name: ix_transactions_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_transactions_id ON public.transactions USING btree (id);

--
-- Name: ix_transactions_user_debt; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_transactions_user_debt ON public.transactions USING btree (user_id, debt_id) WHERE (debt_id IS NOT NULL);

--
-- Name: ux_expected_actual_transaction; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_expected_actual_transaction ON public.expected_transactions USING btree (actual_transaction_id) WHERE (actual_transaction_id IS NOT NULL);

--
-- Name: ux_expected_template_day; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_expected_template_day ON public.expected_transactions USING btree (recurring_transaction_template_id, ((expected_date)::date)) WHERE (recurring_transaction_template_id IS NOT NULL);

--
-- Name: ux_expected_user_debt_version_installment; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_expected_user_debt_version_installment ON public.expected_transactions USING btree (user_id, debt_id, debt_schedule_version, debt_installment_no) WHERE (debt_id IS NOT NULL);

--
-- Name: ux_transactions_user_debt_creation_ref; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_transactions_user_debt_creation_ref ON public.transactions USING btree (user_id, debt_creation_ref) WHERE (debt_creation_ref IS NOT NULL);

--
-- Name: ux_transactions_user_debt_link; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_transactions_user_debt_link ON public.transactions USING btree (user_id, debt_link_id) WHERE (debt_link_id IS NOT NULL);

--
-- Name: expected_transactions fk_expected_transactions_accounts_account_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.expected_transactions
    ADD CONSTRAINT fk_expected_transactions_accounts_account_id FOREIGN KEY (account_id) REFERENCES public.accounts(id);

--
-- Name: expected_transactions fk_expected_transactions_recurring_transaction_templates_recur; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.expected_transactions
    ADD CONSTRAINT fk_expected_transactions_recurring_transaction_templates_recur FOREIGN KEY (recurring_transaction_template_id) REFERENCES public.recurring_transaction_templates(id);

--
-- Name: expected_transactions fk_expected_transactions_transactions_actual_transaction_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.expected_transactions
    ADD CONSTRAINT fk_expected_transactions_transactions_actual_transaction_id FOREIGN KEY (actual_transaction_id) REFERENCES public.transactions(id);

--
-- Name: recurring_transaction_templates fk_recurring_transaction_templates_accounts_account_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.recurring_transaction_templates
    ADD CONSTRAINT fk_recurring_transaction_templates_accounts_account_id FOREIGN KEY (account_id) REFERENCES public.accounts(id);

--
-- Name: transactions fk_transactions_accounts_account_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.transactions
    ADD CONSTRAINT fk_transactions_accounts_account_id FOREIGN KEY (account_id) REFERENCES public.accounts(id);
