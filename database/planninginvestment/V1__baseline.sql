-- V1 baseline for planninginvestment: full schema of a database EF-migrated up to 20261106100000_AddDebtLifecycleAndPaymentHistory.
-- Generated 2026-12-10 with pg_dump 17.6 --schema-only --no-owner --no-privileges --no-comments, then cleaned
-- (psql meta-commands, SET, search_path, version header). Runs only on an empty database; live databases
-- are baselined at version 1 by cutover.sh instead. Do not edit after it has been applied anywhere.

--
-- Name: debt_payments; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.debt_payments (
    id uuid NOT NULL,
    debt_id uuid NOT NULL,
    principal numeric(18,2) NOT NULL,
    interest numeric(18,2) NOT NULL,
    payment_date date,
    status integer NOT NULL,
    counted_in_initial_balance boolean NOT NULL,
    transaction_id uuid,
    expected_transaction_id uuid,
    account_id uuid,
    client_idempotency_key uuid NOT NULL,
    pending_operation integer,
    cancelled_from_status integer,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    user_id uuid
);

--
-- Name: debts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.debts (
    id uuid NOT NULL,
    user_id uuid,
    name character varying(200) NOT NULL,
    description character varying(500),
    debt_type integer NOT NULL,
    original_amount numeric(18,2) NOT NULL,
    current_balance numeric(18,2) NOT NULL,
    interest_rate numeric(5,2),
    minimum_payment numeric(18,2),
    due_date timestamp with time zone,
    counterparty character varying(200),
    account_number character varying(100),
    target_payoff_date timestamp with time zone,
    is_active boolean NOT NULL,
    notes character varying(1000),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    direction integer NOT NULL,
    disbursement_origin integer,
    disbursement_transaction_id uuid,
    initial_balance numeric(18,2) NOT NULL,
    labels_sync_pending boolean DEFAULT false NOT NULL,
    pending_disbursement_request jsonb,
    pending_operation integer NOT NULL,
    pending_schedule_request jsonb,
    schedule_method integer,
    schedule_version integer NOT NULL,
    start_date date NOT NULL,
    status integer NOT NULL
);

--
-- Name: debt_payments pk_debt_payments; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.debt_payments
    ADD CONSTRAINT pk_debt_payments PRIMARY KEY (id);

--
-- Name: debts pk_debts; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.debts
    ADD CONSTRAINT pk_debts PRIMARY KEY (id);

--
-- Name: ix_debt_payments_debt_status; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_debt_payments_debt_status ON public.debt_payments USING btree (debt_id, status);

--
-- Name: ix_debt_payments_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_debt_payments_id ON public.debt_payments USING btree (id);

--
-- Name: ix_debts_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_debts_id ON public.debts USING btree (id);

--
-- Name: ux_debt_payments_user_client_key; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_debt_payments_user_client_key ON public.debt_payments USING btree (user_id, client_idempotency_key);

--
-- Name: ux_debt_payments_user_expected_transaction; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_debt_payments_user_expected_transaction ON public.debt_payments USING btree (user_id, expected_transaction_id) WHERE (status <> 3);

--
-- Name: ux_debt_payments_user_transaction; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_debt_payments_user_transaction ON public.debt_payments USING btree (user_id, transaction_id) WHERE (status <> 3);

--
-- Name: debt_payments fk_debt_payments_debts_debt_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.debt_payments
    ADD CONSTRAINT fk_debt_payments_debts_debt_id FOREIGN KEY (debt_id) REFERENCES public.debts(id) ON DELETE RESTRICT;
