-- Prism-RAG's schema of the audit log, copied from Prism-RAG
-- src/BuildingBlocks/PrismRag.Infrastructure.Migrations.Postgres/Migrations/Platform/20261126171244_Initial.cs (the statements of
-- "The audit log (FR-ID-040)"), so that the lifted writer runs as it does in Prism-RAG. It is Prism-RAG's schema, not Prism-Agents' (whose
-- audit_records and audit_heads are WP-3.1's, in src/Prism.Agents.Stores.PostgreSql/Migrations/V0001__baseline.sql). The role prismrag_app is
-- made by the test harness, as Prism-RAG's migrator makes it before this migration.
-- Spike: workspace_id and actor are text, not uuid: TenantId and WP-0.3's UserId are strings, where Prism-RAG's ids are Guids.
-- Spike: the 24 monthly partitions of migrationBuilder.CreateMonthlyPartitions("audit_events", 24) are reduced to the default partition,
-- which holds every row; partitioning by month is Prism-RAG's retention (dropping whole months), which the chain does not depend on.
CREATE SEQUENCE audit_events_sequence;
CREATE TABLE audit_events (
    sequence bigint NOT NULL,
    at timestamp with time zone NOT NULL,
    workspace_id text NULL,
    actor text NULL,
    action character varying(100) NOT NULL,
    outcome character varying(10) NOT NULL,
    target_kind character varying(50) NULL,
    target_id character varying(200) NULL,
    source_ip character varying(64) NULL,
    details jsonb NOT NULL DEFAULT '{}'::jsonb,
    prev_hash character varying(64) NOT NULL,
    hash character varying(64) NOT NULL,
    CONSTRAINT pk_audit_events PRIMARY KEY (sequence, at)
) PARTITION BY RANGE (at);
CREATE TABLE audit_events_default PARTITION OF audit_events DEFAULT;
CREATE INDEX ix_audit_events_action_at ON audit_events (action, at);
CREATE INDEX ix_audit_events_workspace_id_at ON audit_events (workspace_id, at);
CREATE FUNCTION prismrag_audit_append_only() RETURNS trigger LANGUAGE plpgsql AS $audit$
BEGIN
    RAISE EXCEPTION 'The audit log is append-only: % is refused.', TG_OP USING ERRCODE = 'insufficient_privilege';
END
$audit$;
CREATE TRIGGER audit_events_append_only BEFORE UPDATE OR DELETE ON audit_events FOR EACH ROW EXECUTE FUNCTION prismrag_audit_append_only();
REVOKE UPDATE, DELETE, TRUNCATE ON TABLE audit_events FROM prismrag_app;
