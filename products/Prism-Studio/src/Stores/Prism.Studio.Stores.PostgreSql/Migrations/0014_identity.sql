-- 0014_identity (T4.1; L08, section 1; L02, section 9): the Identity module's tables, received from Prism-RAG's Identity module and written as
-- its EF Core configurations map them. None has a workspace column: a person's account, sessions, second factors and directory groups belong
-- to the deployment, so no row-level security applies. The foreign keys from workspaces and their members to users come with T4.2, which
-- creates workspaces for signed-in people.

CREATE EXTENSION IF NOT EXISTS citext;

CREATE TABLE prism_studio.users (
    id uuid PRIMARY KEY,
    email citext NOT NULL,
    display_name varchar(100) NOT NULL,
    password_hash varchar(500),
    status varchar(20) NOT NULL CHECK (status IN ('Active', 'Disabled', 'Deleted')),
    is_operator boolean NOT NULL DEFAULT false,
    email_confirmed boolean NOT NULL,
    locale varchar(35) NOT NULL,
    time_zone varchar(64) NOT NULL,
    theme varchar(10) NOT NULL,
    avatar_blob varchar(1024),
    failed_sign_ins integer NOT NULL,
    failures_since timestamptz,
    locked_until timestamptz,
    created_at timestamptz NOT NULL,
    last_sign_in_at timestamptz,
    mfa_state jsonb NOT NULL);
CREATE UNIQUE INDEX ux_users_email ON prism_studio.users (email);

-- External sign-in: the identity provider's subject for an account.
CREATE TABLE prism_studio.user_logins (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES prism_studio.users(id) ON DELETE CASCADE,
    provider varchar(100) NOT NULL,
    provider_subject varchar(300) NOT NULL);
CREATE UNIQUE INDEX ux_user_logins_subject ON prism_studio.user_logins (provider, provider_subject);
CREATE INDEX ix_user_logins_user ON prism_studio.user_logins (user_id);

-- Tokens sent by email (password reset, email confirmation), kept as their SHA-256.
CREATE TABLE prism_studio.user_tokens (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES prism_studio.users(id) ON DELETE CASCADE,
    purpose varchar(30) NOT NULL,
    token_hash varchar(64) NOT NULL,
    expires_at timestamptz NOT NULL,
    used_at timestamptz);
CREATE UNIQUE INDEX ux_user_tokens_hash ON prism_studio.user_tokens (token_hash);
CREATE INDEX ix_user_tokens_user ON prism_studio.user_tokens (user_id);

-- Sessions (L08, section 1.1): the key is the SHA-256 of the cookie's session key, with the agent and address the session was opened from.
CREATE TABLE prism_studio.user_sessions (
    id varchar(64) PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES prism_studio.users(id) ON DELETE CASCADE,
    ticket bytea NOT NULL,
    created_at timestamptz NOT NULL,
    last_seen_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    absolute_expires_at timestamptz NOT NULL,
    revoked_at timestamptz,
    agent varchar(300),
    address varchar(45));
CREATE INDEX ix_user_sessions_user ON prism_studio.user_sessions (user_id);
CREATE INDEX ix_user_sessions_expiry ON prism_studio.user_sessions (absolute_expires_at);

-- Passkeys (WebAuthn).
CREATE TABLE prism_studio.user_passkeys (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES prism_studio.users(id) ON DELETE CASCADE,
    credential_id bytea NOT NULL,
    public_key bytea NOT NULL,
    name varchar(100) NOT NULL,
    created_at timestamptz NOT NULL,
    sign_count bigint NOT NULL,
    transports text[],
    is_user_verified boolean NOT NULL,
    is_backup_eligible boolean NOT NULL,
    is_backed_up boolean NOT NULL,
    attestation_object bytea NOT NULL,
    client_data_json bytea NOT NULL,
    last_used_at timestamptz);
CREATE UNIQUE INDEX ux_user_passkeys_credential ON prism_studio.user_passkeys (credential_id);
CREATE INDEX ix_user_passkeys_user ON prism_studio.user_passkeys (user_id);

-- Provisioning over SCIM: the identity providers' tokens, the accounts they provisioned, and their groups.
CREATE TABLE prism_studio.scim_tokens (
    id uuid PRIMARY KEY,
    name varchar(100) NOT NULL,
    prefix varchar(12) NOT NULL,
    token_hash varchar(64) NOT NULL,
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL,
    expires_at timestamptz,
    last_used_at timestamptz,
    revoked_at timestamptz);
CREATE UNIQUE INDEX ux_scim_tokens_prefix ON prism_studio.scim_tokens (prefix);

CREATE TABLE prism_studio.scim_users (
    user_id uuid PRIMARY KEY REFERENCES prism_studio.users(id) ON DELETE CASCADE,
    user_name varchar(300) NOT NULL,
    external_id varchar(300),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL);
CREATE INDEX ix_scim_users_external ON prism_studio.scim_users (external_id);

CREATE TABLE prism_studio.groups (
    id uuid PRIMARY KEY,
    display_name varchar(256) NOT NULL,
    external_id varchar(300),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL);
CREATE INDEX ix_groups_display_name ON prism_studio.groups (display_name);
CREATE INDEX ix_groups_external ON prism_studio.groups (external_id);

CREATE TABLE prism_studio.group_members (
    group_id uuid NOT NULL REFERENCES prism_studio.groups(id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES prism_studio.users(id) ON DELETE CASCADE,
    PRIMARY KEY (group_id, user_id));
CREATE INDEX ix_group_members_user ON prism_studio.group_members (user_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.users, prism_studio.user_logins, prism_studio.user_tokens, prism_studio.user_sessions,
    prism_studio.user_passkeys, prism_studio.scim_tokens, prism_studio.scim_users, prism_studio.groups, prism_studio.group_members TO prism_studio_app;
