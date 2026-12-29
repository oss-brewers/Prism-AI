-- 0025_triggers (T9.4; L02, section 6; L07, section 7): what starts a run besides a person. A schedule fires an app at the times of a cron
-- expression read in a time zone; a webhook is an app's address for another system, found by the first 12 characters of its path token and
-- checked by the SHA-256 of the whole; webhook_calls is its log and its replay store, whose unique index refuses a signature seen before. An app of
-- a flow that names a topic starts on a domain event, with the trigger 'event'. Outbound webhooks of a workspace: the subscriptions, and a
-- delivery for each event each subscription takes, with every attempt in its log. The plan named this migration 0013_triggers; that number was
-- taken by then.

ALTER TABLE prism_studio.run_links DROP CONSTRAINT run_links_trigger_check;
ALTER TABLE prism_studio.run_links ADD CONSTRAINT run_links_trigger_check
    CHECK (trigger IN ('chat', 'api', 'schedule', 'webhook', 'event', 'channel', 'editor', 'evaluation'));

CREATE TABLE prism_studio.schedules (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    cron text NOT NULL CHECK (length(cron) BETWEEN 1 AND 200),
    time_zone text NOT NULL CHECK (length(time_zone) BETWEEN 1 AND 100),
    input jsonb NOT NULL DEFAULT '{}',
    on_missed text NOT NULL DEFAULT 'run_once' CHECK (on_missed IN ('run_once', 'skip')),
    enabled boolean NOT NULL DEFAULT true,
    next_due_at timestamptz,
    last_fired_at timestamptz,
    last_run_id text,
    last_ended_run_id text,                             -- the last run whose end was counted, so that a follower's replay counts it once
    consecutive_failures integer NOT NULL DEFAULT 0,
    last_skipped_at timestamptz,
    last_error text,
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL);
CREATE INDEX ix_schedules_due ON prism_studio.schedules (next_due_at) WHERE enabled;
CREATE INDEX ix_schedules_app ON prism_studio.schedules (workspace_id, app_id, created_at);
CREATE INDEX ix_schedules_last_run ON prism_studio.schedules (workspace_id, last_run_id) WHERE last_run_id IS NOT NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.schedules');

-- A secret that was rotated stays valid until previous_expires_at, so that the other system can change over.
CREATE TABLE prism_studio.webhooks (
    app_id uuid PRIMARY KEY REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    workspace_id text NOT NULL,
    token_prefix text NOT NULL UNIQUE CHECK (length(token_prefix) = 12),
    token_hash text NOT NULL CHECK (length(token_hash) = 64),
    methods text[] NOT NULL DEFAULT '{POST}',
    security text NOT NULL CHECK (security IN ('none', 'token', 'basic', 'hmac', 'jwt')),
    secret_name text,
    previous_secret_name text,
    previous_expires_at timestamptz,
    header text,
    username text,
    issuer text,
    audience text,
    allowed_addresses cidr[] NOT NULL DEFAULT '{}',
    replay_window_seconds integer NOT NULL DEFAULT 300 CHECK (replay_window_seconds BETWEEN 1 AND 3600),
    respond text NOT NULL DEFAULT 'accepted' CHECK (respond IN ('accepted', 'result')),
    result_timeout_seconds integer NOT NULL DEFAULT 30 CHECK (result_timeout_seconds BETWEEN 1 AND 300),
    enabled boolean NOT NULL DEFAULT true,
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    rotated_at timestamptz NOT NULL);
SELECT prism_studio.enable_tenant_isolation('prism_studio.webhooks');

-- Kept 30 days (L02, section 8); within the replay window a row with a signature's hash is also the replay check.
CREATE TABLE prism_studio.webhook_calls (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    signature_hash text,
    received_at timestamptz NOT NULL,
    source_address inet,
    method text NOT NULL,
    status integer NOT NULL,
    outcome text NOT NULL,
    run_id text,
    UNIQUE (app_id, signature_hash));
CREATE INDEX ix_webhook_calls_app ON prism_studio.webhook_calls (workspace_id, app_id, received_at DESC);
CREATE INDEX ix_webhook_calls_received ON prism_studio.webhook_calls (received_at);
SELECT prism_studio.enable_tenant_isolation('prism_studio.webhook_calls');

-- Outbound webhooks of a workspace (moved unchanged by name from the Platform module, which has not arrived): the events a subscription takes,
-- its address, and its signing secret, the previous one also signing until it expires.
CREATE TABLE prism_studio.webhook_subscriptions (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    url text NOT NULL CHECK (length(url) BETWEEN 1 AND 2000),
    events text[] NOT NULL,
    description text CHECK (description IS NULL OR length(description) <= 500),
    secret_name text NOT NULL,
    previous_secret_name text,
    previous_expires_at timestamptz,
    enabled boolean NOT NULL DEFAULT true,
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL);
CREATE INDEX ix_webhook_subscriptions_workspace ON prism_studio.webhook_subscriptions (workspace_id, created_at);
SELECT prism_studio.enable_tenant_isolation('prism_studio.webhook_subscriptions');

-- One delivery of one event to one subscription; the unique index makes a redelivered event one delivery. Its log holds every attempt.
CREATE TABLE prism_studio.webhook_deliveries (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    subscription_id uuid NOT NULL REFERENCES prism_studio.webhook_subscriptions(id) ON DELETE CASCADE,
    event_id uuid NOT NULL,
    event_type text NOT NULL,
    payload jsonb NOT NULL,
    state text NOT NULL DEFAULT 'pending' CHECK (state IN ('pending', 'delivered', 'failed')),
    attempts integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL,
    log jsonb NOT NULL DEFAULT '[]',
    created_at timestamptz NOT NULL,
    delivered_at timestamptz,
    UNIQUE (subscription_id, event_id));
CREATE INDEX ix_webhook_deliveries_due ON prism_studio.webhook_deliveries (next_attempt_at) WHERE state = 'pending';
CREATE INDEX ix_webhook_deliveries_subscription ON prism_studio.webhook_deliveries (workspace_id, subscription_id, created_at DESC);
SELECT prism_studio.enable_tenant_isolation('prism_studio.webhook_deliveries');
