-- V1 baseline for identity: full schema of a database EF-migrated up to 20261005142618_UpgradeOpenIddictTokenType.
-- Generated 2026-12-10 with pg_dump 17.6 --schema-only --no-owner --no-privileges --no-comments, then cleaned
-- (psql meta-commands, SET, search_path, version header). Runs only on an empty database; live databases
-- are baselined at version 1 by cutover.sh instead. Do not edit after it has been applied anywhere.

--
-- Name: OpenIddictApplications; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public."OpenIddictApplications" (
    id text NOT NULL,
    application_type character varying(50),
    client_id character varying(100),
    client_secret text,
    client_type character varying(50),
    concurrency_token character varying(50),
    consent_type character varying(50),
    display_name text,
    display_names text,
    json_web_key_set text,
    permissions text,
    post_logout_redirect_uris text,
    properties text,
    redirect_uris text,
    requirements text,
    settings text
);

--
-- Name: OpenIddictAuthorizations; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public."OpenIddictAuthorizations" (
    id text NOT NULL,
    application_id text,
    concurrency_token character varying(50),
    creation_date timestamp with time zone,
    properties text,
    scopes text,
    status character varying(50),
    subject character varying(400),
    type character varying(50)
);

--
-- Name: OpenIddictScopes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public."OpenIddictScopes" (
    id text NOT NULL,
    concurrency_token character varying(50),
    description text,
    descriptions text,
    display_name text,
    display_names text,
    name character varying(200),
    properties text,
    resources text
);

--
-- Name: OpenIddictTokens; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public."OpenIddictTokens" (
    id text NOT NULL,
    application_id text,
    authorization_id text,
    concurrency_token character varying(50),
    creation_date timestamp with time zone,
    expiration_date timestamp with time zone,
    payload text,
    properties text,
    redemption_date timestamp with time zone,
    reference_id character varying(100),
    status character varying(50),
    subject character varying(400),
    type character varying(150)
);

--
-- Name: api_key_usage_logs; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.api_key_usage_logs (
    id uuid NOT NULL,
    api_key_id uuid NOT NULL,
    "timestamp" timestamp with time zone NOT NULL,
    method character varying(10) NOT NULL,
    endpoint character varying(500) NOT NULL,
    status_code integer NOT NULL,
    response_time integer DEFAULT 0 NOT NULL,
    ip_address character varying(45) NOT NULL,
    user_agent character varying(1000),
    request_size bigint DEFAULT 0 NOT NULL,
    response_size bigint DEFAULT 0 NOT NULL,
    error_message character varying(1000),
    request_id character varying(100),
    scopes_used text NOT NULL,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: api_keys; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.api_keys (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    name character varying(100) NOT NULL,
    key_hash character varying(255) NOT NULL,
    scopes text NOT NULL,
    status integer NOT NULL,
    expires_at timestamp with time zone,
    last_used_at timestamp with time zone,
    usage_count bigint DEFAULT 0 NOT NULL,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    description character varying(500),
    key_prefix character varying(32) DEFAULT ''::character varying NOT NULL,
    daily_usage_quota integer DEFAULT 10000 NOT NULL,
    ip_whitelist text DEFAULT ''::text NOT NULL,
    last_reset_date timestamp with time zone,
    rate_limit_per_minute integer DEFAULT 100 NOT NULL,
    revoked_at timestamp with time zone,
    security_settings text DEFAULT ''::text NOT NULL,
    today_usage_count integer DEFAULT 0 NOT NULL
);

--
-- Name: o_auth_clients; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.o_auth_clients (
    id uuid NOT NULL,
    client_id character varying(100) NOT NULL,
    client_secret_hash character varying(255),
    name character varying(200) NOT NULL,
    description character varying(500),
    type integer NOT NULL,
    platform integer NOT NULL,
    redirect_uris character varying(2000) NOT NULL,
    post_logout_redirect_uris character varying(2000),
    allowed_scopes character varying(1000) NOT NULL,
    is_active boolean NOT NULL,
    access_token_lifetime integer NOT NULL,
    refresh_token_lifetime integer NOT NULL,
    allow_refresh_tokens boolean NOT NULL,
    require_pkce boolean NOT NULL,
    application_url character varying(500),
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: refresh_tokens; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.refresh_tokens (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    token character varying(255) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    is_revoked boolean NOT NULL,
    revoked_by character varying(100),
    revoked_at timestamp with time zone,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: roles; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.roles (
    id uuid NOT NULL,
    name character varying(50) NOT NULL,
    description character varying(200) NOT NULL,
    permissions text NOT NULL,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: user_logins; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.user_logins (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    provider character varying(50) NOT NULL,
    provider_user_id character varying(100) NOT NULL,
    provider_display_name character varying(200),
    last_login_at timestamp with time zone,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: user_roles; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.user_roles (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    role_id uuid NOT NULL,
    assigned_at timestamp with time zone NOT NULL,
    assigned_by uuid,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text
);

--
-- Name: users; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.users (
    id uuid NOT NULL,
    email character varying(256) NOT NULL,
    username character varying(50) NOT NULL,
    password_hash character varying(255) NOT NULL,
    full_name character varying(200) NOT NULL,
    avatar_url character varying(500),
    is_active boolean NOT NULL,
    email_confirmed boolean DEFAULT false NOT NULL,
    google_id character varying(100),
    last_login_at timestamp with time zone,
    created_at timestamp with time zone,
    updated_at timestamp with time zone,
    create_by text,
    update_by text,
    is_deleted text,
    name character varying(200) DEFAULT ''::character varying NOT NULL,
    picture_url character varying(500)
);

--
-- Name: api_key_usage_logs pk_api_key_usage_logs; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.api_key_usage_logs
    ADD CONSTRAINT pk_api_key_usage_logs PRIMARY KEY (id);

--
-- Name: api_keys pk_api_keys; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.api_keys
    ADD CONSTRAINT pk_api_keys PRIMARY KEY (id);

--
-- Name: o_auth_clients pk_o_auth_clients; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.o_auth_clients
    ADD CONSTRAINT pk_o_auth_clients PRIMARY KEY (id);

--
-- Name: OpenIddictApplications pk_open_iddict_applications; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictApplications"
    ADD CONSTRAINT pk_open_iddict_applications PRIMARY KEY (id);

--
-- Name: OpenIddictAuthorizations pk_open_iddict_authorizations; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictAuthorizations"
    ADD CONSTRAINT pk_open_iddict_authorizations PRIMARY KEY (id);

--
-- Name: OpenIddictScopes pk_open_iddict_scopes; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictScopes"
    ADD CONSTRAINT pk_open_iddict_scopes PRIMARY KEY (id);

--
-- Name: OpenIddictTokens pk_open_iddict_tokens; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictTokens"
    ADD CONSTRAINT pk_open_iddict_tokens PRIMARY KEY (id);

--
-- Name: refresh_tokens pk_refresh_tokens; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.refresh_tokens
    ADD CONSTRAINT pk_refresh_tokens PRIMARY KEY (id);

--
-- Name: roles pk_roles; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.roles
    ADD CONSTRAINT pk_roles PRIMARY KEY (id);

--
-- Name: user_logins pk_user_logins; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.user_logins
    ADD CONSTRAINT pk_user_logins PRIMARY KEY (id);

--
-- Name: user_roles pk_user_roles; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.user_roles
    ADD CONSTRAINT pk_user_roles PRIMARY KEY (id);

--
-- Name: users pk_users; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.users
    ADD CONSTRAINT pk_users PRIMARY KEY (id);

--
-- Name: ix_api_key_usage_logs_api_key_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_api_key_id ON public.api_key_usage_logs USING btree (api_key_id);

--
-- Name: ix_api_key_usage_logs_api_key_id_timestamp; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_api_key_id_timestamp ON public.api_key_usage_logs USING btree (api_key_id, "timestamp");

--
-- Name: ix_api_key_usage_logs_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_id ON public.api_key_usage_logs USING btree (id);

--
-- Name: ix_api_key_usage_logs_ip_address; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_ip_address ON public.api_key_usage_logs USING btree (ip_address);

--
-- Name: ix_api_key_usage_logs_method; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_method ON public.api_key_usage_logs USING btree (method);

--
-- Name: ix_api_key_usage_logs_status_code; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_status_code ON public.api_key_usage_logs USING btree (status_code);

--
-- Name: ix_api_key_usage_logs_timestamp; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_key_usage_logs_timestamp ON public.api_key_usage_logs USING btree ("timestamp");

--
-- Name: ix_api_keys_expires_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_keys_expires_at ON public.api_keys USING btree (expires_at);

--
-- Name: ix_api_keys_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_keys_id ON public.api_keys USING btree (id);

--
-- Name: ix_api_keys_key_hash; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_api_keys_key_hash ON public.api_keys USING btree (key_hash);

--
-- Name: ix_api_keys_key_prefix; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_keys_key_prefix ON public.api_keys USING btree (key_prefix);

--
-- Name: ix_api_keys_status; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_keys_status ON public.api_keys USING btree (status);

--
-- Name: ix_api_keys_user_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_api_keys_user_id ON public.api_keys USING btree (user_id);

--
-- Name: ix_o_auth_clients_client_id; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_o_auth_clients_client_id ON public.o_auth_clients USING btree (client_id);

--
-- Name: ix_o_auth_clients_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_o_auth_clients_id ON public.o_auth_clients USING btree (id);

--
-- Name: ix_open_iddict_applications_client_id; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_open_iddict_applications_client_id ON public."OpenIddictApplications" USING btree (client_id);

--
-- Name: ix_open_iddict_authorizations_application_id_status_subject_typ; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_open_iddict_authorizations_application_id_status_subject_typ ON public."OpenIddictAuthorizations" USING btree (application_id, status, subject, type);

--
-- Name: ix_open_iddict_scopes_name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_open_iddict_scopes_name ON public."OpenIddictScopes" USING btree (name);

--
-- Name: ix_open_iddict_tokens_application_id_status_subject_type; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_open_iddict_tokens_application_id_status_subject_type ON public."OpenIddictTokens" USING btree (application_id, status, subject, type);

--
-- Name: ix_open_iddict_tokens_authorization_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_open_iddict_tokens_authorization_id ON public."OpenIddictTokens" USING btree (authorization_id);

--
-- Name: ix_open_iddict_tokens_reference_id; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_open_iddict_tokens_reference_id ON public."OpenIddictTokens" USING btree (reference_id);

--
-- Name: ix_refresh_tokens_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_refresh_tokens_id ON public.refresh_tokens USING btree (id);

--
-- Name: ix_refresh_tokens_token; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_refresh_tokens_token ON public.refresh_tokens USING btree (token);

--
-- Name: ix_refresh_tokens_user_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_refresh_tokens_user_id ON public.refresh_tokens USING btree (user_id);

--
-- Name: ix_roles_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_roles_id ON public.roles USING btree (id);

--
-- Name: ix_roles_name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_roles_name ON public.roles USING btree (name);

--
-- Name: ix_user_logins_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_user_logins_id ON public.user_logins USING btree (id);

--
-- Name: ix_user_logins_provider_provider_user_id; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_user_logins_provider_provider_user_id ON public.user_logins USING btree (provider, provider_user_id);

--
-- Name: ix_user_logins_user_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_user_logins_user_id ON public.user_logins USING btree (user_id);

--
-- Name: ix_user_roles_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_user_roles_id ON public.user_roles USING btree (id);

--
-- Name: ix_user_roles_role_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_user_roles_role_id ON public.user_roles USING btree (role_id);

--
-- Name: ix_user_roles_user_id_role_id; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_user_roles_user_id_role_id ON public.user_roles USING btree (user_id, role_id);

--
-- Name: ix_users_email; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_users_email ON public.users USING btree (email);

--
-- Name: ix_users_google_id; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_users_google_id ON public.users USING btree (google_id);

--
-- Name: ix_users_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_users_id ON public.users USING btree (id);

--
-- Name: ix_users_username; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ix_users_username ON public.users USING btree (username);

--
-- Name: api_key_usage_logs fk_api_key_usage_logs_api_keys_api_key_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.api_key_usage_logs
    ADD CONSTRAINT fk_api_key_usage_logs_api_keys_api_key_id FOREIGN KEY (api_key_id) REFERENCES public.api_keys(id) ON DELETE CASCADE;

--
-- Name: api_keys fk_api_keys_users_user_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.api_keys
    ADD CONSTRAINT fk_api_keys_users_user_id FOREIGN KEY (user_id) REFERENCES public.users(id) ON DELETE CASCADE;

--
-- Name: OpenIddictAuthorizations fk_open_iddict_authorizations_open_iddict_applications_applicat; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictAuthorizations"
    ADD CONSTRAINT fk_open_iddict_authorizations_open_iddict_applications_applicat FOREIGN KEY (application_id) REFERENCES public."OpenIddictApplications"(id);

--
-- Name: OpenIddictTokens fk_open_iddict_tokens_open_iddict_applications_application_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictTokens"
    ADD CONSTRAINT fk_open_iddict_tokens_open_iddict_applications_application_id FOREIGN KEY (application_id) REFERENCES public."OpenIddictApplications"(id);

--
-- Name: OpenIddictTokens fk_open_iddict_tokens_open_iddict_authorizations_authorization_; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."OpenIddictTokens"
    ADD CONSTRAINT fk_open_iddict_tokens_open_iddict_authorizations_authorization_ FOREIGN KEY (authorization_id) REFERENCES public."OpenIddictAuthorizations"(id);

--
-- Name: refresh_tokens fk_refresh_tokens_users_user_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.refresh_tokens
    ADD CONSTRAINT fk_refresh_tokens_users_user_id FOREIGN KEY (user_id) REFERENCES public.users(id) ON DELETE CASCADE;

--
-- Name: user_logins fk_user_logins_users_user_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.user_logins
    ADD CONSTRAINT fk_user_logins_users_user_id FOREIGN KEY (user_id) REFERENCES public.users(id) ON DELETE CASCADE;

--
-- Name: user_roles fk_user_roles_roles_role_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.user_roles
    ADD CONSTRAINT fk_user_roles_roles_role_id FOREIGN KEY (role_id) REFERENCES public.roles(id) ON DELETE CASCADE;

--
-- Name: user_roles fk_user_roles_users_user_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.user_roles
    ADD CONSTRAINT fk_user_roles_users_user_id FOREIGN KEY (user_id) REFERENCES public.users(id) ON DELETE CASCADE;

--
-- Seed data (EF HasData in IdentityDbContext): roles, o_auth_clients
--

INSERT INTO public.o_auth_clients (id, client_id, client_secret_hash, name, description, type, platform, redirect_uris, post_logout_redirect_uris, allowed_scopes, is_active, access_token_lifetime, refresh_token_lifetime, allow_refresh_tokens, require_pkce, application_url, created_at, updated_at, create_by, update_by, is_deleted) VALUES ('44444444-4444-4444-4444-444444444444', 'tihomo-mobile-ios', NULL, 'TiHoMo iOS Application', 'iOS mobile application client', 0, 1, 'tihomo://auth/callback,tihomo-ios://auth/callback', 'tihomo://logout,tihomo-ios://logout', 'openid,profile,email,offline_access', true, 3600, 2592000, true, true, NULL, '2024-01-01 00:00:00+00', '2024-01-01 00:00:00+00', NULL, NULL, NULL);
INSERT INTO public.o_auth_clients (id, client_id, client_secret_hash, name, description, type, platform, redirect_uris, post_logout_redirect_uris, allowed_scopes, is_active, access_token_lifetime, refresh_token_lifetime, allow_refresh_tokens, require_pkce, application_url, created_at, updated_at, create_by, update_by, is_deleted) VALUES ('55555555-5555-5555-5555-555555555555', 'tihomo-mobile-android', NULL, 'TiHoMo Android Application', 'Android mobile application client', 0, 2, 'tihomo://auth/callback,tihomo-android://auth/callback', 'tihomo://logout,tihomo-android://logout', 'openid,profile,email,offline_access', true, 3600, 2592000, true, true, NULL, '2024-01-01 00:00:00+00', '2024-01-01 00:00:00+00', NULL, NULL, NULL);
INSERT INTO public.o_auth_clients (id, client_id, client_secret_hash, name, description, type, platform, redirect_uris, post_logout_redirect_uris, allowed_scopes, is_active, access_token_lifetime, refresh_token_lifetime, allow_refresh_tokens, require_pkce, application_url, created_at, updated_at, create_by, update_by, is_deleted) VALUES ('33333333-3333-3333-3333-333333333333', 'tihomo-web-client', NULL, 'TiHoMo Web Application', 'Nuxt.js web application client', 0, 0, 'http://localhost:3500/auth/callback,https://app.tihomo.vn/auth/callback', 'http://localhost:3500,https://app.tihomo.vn', 'openid,profile,email,offline_access', true, 3600, 2592000, true, true, 'https://app.tihomo.vn', '2024-01-01 00:00:00+00', '2024-01-01 00:00:00+00', NULL, NULL, NULL);
INSERT INTO public.roles (id, name, description, permissions, created_at, updated_at, create_by, update_by, is_deleted) VALUES ('11111111-1111-1111-1111-111111111111', 'User', 'Standard user role', '["read:profile","update:profile"]', '2024-01-01 00:00:00+00', '2024-01-01 00:00:00+00', NULL, NULL, NULL);
INSERT INTO public.roles (id, name, description, permissions, created_at, updated_at, create_by, update_by, is_deleted) VALUES ('22222222-2222-2222-2222-222222222222', 'Admin', 'Administrator role', '["*"]', '2024-01-01 00:00:00+00', '2024-01-01 00:00:00+00', NULL, NULL, NULL);
