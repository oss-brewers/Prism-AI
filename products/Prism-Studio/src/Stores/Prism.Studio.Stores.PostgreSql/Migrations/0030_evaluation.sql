-- 0030_evaluation (T11.5; design 09, section 1.4; L02, section 7; L11, section 3): evaluation sets in the form of PrismAI.Agents.Evaluation, their
-- cases, the runs of a set against a version or a draft, and each case's result. A set evaluates one design; a case keeps the component's input,
-- conversation, tags and expectations as the component writes them, so that a set exported as JSON Lines reads back unchanged. A run is the job
-- evaluation-run: its results are written case by case, so that a run taken up again after a restart repeats no finished case. The gate of an
-- app's live version reads the latest finished run of a named set against the version. A run keeps the cases it was started with, so that a case
-- added while it goes is not run by it.

CREATE TABLE prism_studio.evaluation_sets (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL,
    solution_slug text NOT NULL,
    design_id uuid NOT NULL,
    design_slug text NOT NULL,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 60),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 200),
    agent text CHECK (agent IS NULL OR length(agent) <= 200),
    graders text[] NOT NULL DEFAULT '{}',
    pass_rule jsonb NOT NULL DEFAULT '{"minPassRate":1.0}',
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
CREATE INDEX ix_evalsets_design ON prism_studio.evaluation_sets (workspace_id, design_id);
SELECT prism_studio.enable_tenant_isolation('prism_studio.evaluation_sets');

CREATE TABLE prism_studio.evaluation_cases (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    set_id uuid NOT NULL REFERENCES prism_studio.evaluation_sets(id) ON DELETE CASCADE,
    ordinal integer NOT NULL,
    key text NOT NULL CHECK (length(key) BETWEEN 1 AND 200),
    input text NOT NULL CHECK (length(input) <= 100000),
    history jsonb NOT NULL DEFAULT '[]',
    tags text[] NOT NULL DEFAULT '{}',
    expect jsonb,
    enabled boolean NOT NULL DEFAULT true,
    source_run text,
    created_at timestamptz NOT NULL,
    UNIQUE (set_id, key));
CREATE INDEX ix_evalcases_set ON prism_studio.evaluation_cases (set_id, ordinal);
SELECT prism_studio.enable_tenant_isolation('prism_studio.evaluation_cases');

CREATE TABLE prism_studio.evaluation_runs (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    set_id uuid NOT NULL REFERENCES prism_studio.evaluation_sets(id) ON DELETE CASCADE,
    design_version_id uuid,
    version integer CHECK (version IS NULL OR version > 0),
    document_hash text,
    entry jsonb NOT NULL,
    min_pass_rate numeric(5, 4) NOT NULL CHECK (min_pass_rate BETWEEN 0 AND 1),
    state text NOT NULL CHECK (state IN ('queued', 'running', 'passed', 'failed', 'cancelled')),
    passed integer NOT NULL DEFAULT 0,
    failed integer NOT NULL DEFAULT 0,
    not_graded integer NOT NULL DEFAULT 0,
    total integer NOT NULL CHECK (total >= 0),
    case_ids uuid[] NOT NULL,
    cost numeric(18, 6),
    cancel_requested boolean NOT NULL DEFAULT false,
    error text CHECK (error IS NULL OR length(error) <= 1000),
    started_by text NOT NULL,
    started_at timestamptz NOT NULL,
    finished_at timestamptz,
    CHECK ((version IS NULL) = (design_version_id IS NULL)),
    CHECK (version IS NOT NULL OR document_hash IS NOT NULL));
CREATE INDEX ix_evalruns_gate ON prism_studio.evaluation_runs (set_id, version, finished_at DESC) WHERE state IN ('passed', 'failed');
CREATE INDEX ix_evalruns_set ON prism_studio.evaluation_runs (workspace_id, set_id, started_at DESC);
SELECT prism_studio.enable_tenant_isolation('prism_studio.evaluation_runs');

CREATE TABLE prism_studio.evaluation_results (
    run_id uuid NOT NULL REFERENCES prism_studio.evaluation_runs(id) ON DELETE CASCADE,
    case_id uuid NOT NULL,
    workspace_id text NOT NULL,
    case_key text NOT NULL,
    input text NOT NULL,
    outcome text NOT NULL CHECK (outcome IN ('passed', 'failed', 'not_graded', 'error')),
    checks jsonb NOT NULL,
    output text CHECK (output IS NULL OR length(output) <= 4000),
    component_run_id text,
    cost numeric(18, 6),
    duration_ms integer,
    finished_at timestamptz NOT NULL,
    PRIMARY KEY (run_id, case_id));
SELECT prism_studio.enable_tenant_isolation('prism_studio.evaluation_results');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.evaluation_sets, prism_studio.evaluation_cases, prism_studio.evaluation_runs,
    prism_studio.evaluation_results TO prism_studio_app;
