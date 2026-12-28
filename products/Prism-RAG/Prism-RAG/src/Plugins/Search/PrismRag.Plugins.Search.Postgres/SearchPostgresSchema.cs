using PrismRag.Plugins.Sdk;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// What the migrator installs for the plugin (design document 02, section 5.1): the <c>vector</c> extension, the
/// register of collections, the functions the generated columns call, and the two functions through which a host
/// creates and drops collections. Those two run as their owner, the migrating role, and accept only a validated
/// description of a collection, so the hosts' role, which cannot change the schema, can still add a collection
/// for a new vector dimension, and nothing else.
/// </summary>
public static class SearchPostgresSchema
{
    /// <summary>The name the scripts are recorded under.</summary>
    public const string Component = "search_postgres";

    /// <summary>The register of collections and their fields.</summary>
    public const string CollectionsTable = "search_collections";

    /// <summary>The function that creates a collection or adds fields to it.</summary>
    public const string EnsureFunction = "prismrag_search_ensure_collection";

    /// <summary>The function that drops a collection.</summary>
    public const string DropFunction = "prismrag_search_drop_collection";

    /// <summary>The scripts, oldest first.</summary>
    public static PluginSchema Schema { get; } = new(
        Component,
        [new("20261127_initial", Initial()), new("20261130_pre_analysed", PreAnalysed()), new("20261227_tenant", Tenant())]);

    /// <summary>The key of a record's fields under which the plugin writes the pre-analysed tokens of its text fields.</summary>
    public const string TokensKey = "_prismrag_tokens";

    /// <summary>The setting that holds the tenant of a transaction, the same as the platform's (C6.1).</summary>
    internal const string TenantSetting = "prism.tenant_id";

    /// <summary>The setting that says a transaction runs in the system scope, the same as the platform's (C6.1).</summary>
    internal const string ScopeSetting = "prism.system_scope";

    /// <summary>
    /// The row-level security predicate of every collection from the third script on, the same as the platform's tables
    /// have (C6.1): the tenant is text, compared as written. A transaction that set no tenant sees no row.
    /// </summary>
    internal const string RowLevelSecurityPredicate =
        "(tenant_id = NULLIF(current_setting('" + TenantSetting + "', true), '') OR current_setting('" + ScopeSetting + "', true) = 'system')";

    // The collections as the first two scripts made them, keyed by a workspace's uuid. A released script is never
    // changed, so they keep this text; the third script moves the collections to the tenant.
    private static CollectionShape WorkspaceShape => new(
        "workspace_id",
        "uuid",
        "workspace_isolation",
        "(workspace_id = NULLIF(current_setting('prismrag.workspace_id', true), '')::uuid OR current_setting('prismrag.scope', true) = 'system')");

    // The collections from the third script on (C6.1), keyed by the tenant's string.
    private static CollectionShape TenantShape => new(
        "tenant_id",
        "character varying(64) COLLATE \"C\"",
        "tenant_isolation",
        RowLevelSecurityPredicate);

    private static string Initial() => $$$"""
        CREATE EXTENSION IF NOT EXISTS vector;

        CREATE TABLE {{{CollectionsTable}}} (
            name varchar(63) PRIMARY KEY,
            fields jsonb NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );

        -- The text of a field: a string as it is, the strings of an array joined by line breaks.
        CREATE FUNCTION prismrag_search_text(value jsonb) RETURNS text
        LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $text$
            SELECT CASE jsonb_typeof(value)
                WHEN 'string' THEN value #>> '{}'
                WHEN 'array' THEN (SELECT string_agg(element #>> '{}', E'\n') FROM jsonb_array_elements(value) AS element WHERE jsonb_typeof(element) = 'string')
            END
        $text$;

        -- The values of a field as an array: an array as it is, a value as an array of one, nothing as none.
        CREATE FUNCTION prismrag_search_values(value jsonb) RETURNS jsonb
        LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $values$
            SELECT CASE
                WHEN value IS NULL OR value = 'null'::jsonb THEN '[]'::jsonb
                WHEN jsonb_typeof(value) = 'array' THEN value
                ELSE jsonb_build_array(value)
            END
        $values$;

        -- The text-search configuration of a language code (TextSearchConfigResolver).
        CREATE FUNCTION prismrag_search_config(language text) RETURNS regconfig
        LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $config$
            SELECT CASE lower(split_part(coalesce(language, ''), '-', 1))
        {{{TextSearchConfigResolver.SqlCases()}}}        ELSE 'simple'::regconfig
            END
        $config$;

        {{{EnsureFunctionSql("CREATE FUNCTION", InitialTextColumn, WorkspaceShape)}}}

        CREATE FUNCTION {{{DropFunction}}}(collection text)
        RETURNS void
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = public, pg_temp
        AS $drop$
        BEGIN
            PERFORM pg_advisory_xact_lock(hashtext('prismrag_search:' || collection));
            -- Only a registered collection: the function cannot drop any other table.
            IF EXISTS (SELECT FROM {{{CollectionsTable}}} AS c WHERE c.name = collection) THEN
                EXECUTE format('DROP TABLE IF EXISTS %I', collection);
                DELETE FROM {{{CollectionsTable}}} AS c WHERE c.name = collection;
            END IF;
        END
        $drop$;

        REVOKE ALL ON FUNCTION {{{EnsureFunction}}}(text, jsonb, integer, integer, integer) FROM PUBLIC;
        REVOKE ALL ON FUNCTION {{{DropFunction}}}(text) FROM PUBLIC;

        DO $grants$
        BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'prism_rag_app') THEN
                GRANT EXECUTE ON FUNCTION {{{EnsureFunction}}}(text, jsonb, integer, integer, integer) TO prism_rag_app;
                GRANT EXECUTE ON FUNCTION {{{DropFunction}}}(text) TO prism_rag_app;
                REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON TABLE {{{CollectionsTable}}} FROM prism_rag_app;
                GRANT SELECT ON TABLE {{{CollectionsTable}}} TO prism_rag_app;
            END IF;
        END
        $grants$;
        """;

    // The column of a text field as the first script made it: the field's text, analysed with the record's configuration.
    private const string InitialTextColumn = "'ALTER TABLE %I ADD COLUMN %I tsvector GENERATED ALWAYS AS (to_tsvector(prismrag_search_config(fields ->> %L), coalesce(prismrag_search_text(fields -> %L), %L))) STORED',\n                        collection, 'tsv_' || field_name, 'lang', field_name, '');";

    // The column of a text field from the second script on: the field's pre-analysed tokens where the plugin wrote them.
    private const string TokenTextColumn = "'ALTER TABLE %I ADD COLUMN %I tsvector GENERATED ALWAYS AS (to_tsvector(prismrag_search_config(fields ->> %L), prismrag_search_tokens(fields, %L))) STORED',\n                        collection, 'tsv_' || field_name, 'lang', field_name);";

    /// <summary>
    /// The second step (WP-5.14): a text field reads the tokens an analyser made of it, which the plugin writes under
    /// <c>_prismrag_tokens</c> for a language PostgreSQL has no configuration for, such as Chinese; the function that
    /// makes collections makes such columns; and the text columns of the collections there are made again.
    /// </summary>
    private static string PreAnalysed() => $$$"""
        -- The text a field is analysed as: its pre-analysed tokens when the plugin wrote them, its own text otherwise.
        CREATE FUNCTION prismrag_search_tokens(fields jsonb, field text) RETURNS text
        LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $tokens$
            SELECT coalesce(prismrag_search_text(fields -> '{{{TokensKey}}}' -> field), prismrag_search_text(fields -> field), '')
        $tokens$;

        {{{EnsureFunctionSql("CREATE OR REPLACE FUNCTION", TokenTextColumn, WorkspaceShape)}}}

        DO $columns$
        DECLARE
            collection record;
            field jsonb;
        BEGIN
            FOR collection IN SELECT name, fields FROM {{{CollectionsTable}}} LOOP
                FOR field IN SELECT value FROM jsonb_array_elements(collection.fields) WHERE value ->> 'type' = 'text' LOOP
                    EXECUTE format('ALTER TABLE %I DROP COLUMN %I', collection.name, 'tsv_' || (field ->> 'name'));
                    EXECUTE format(
                        'ALTER TABLE %I ADD COLUMN %I tsvector GENERATED ALWAYS AS (to_tsvector(prismrag_search_config(fields ->> %L), prismrag_search_tokens(fields, %L))) STORED',
                        collection.name, 'tsv_' || (field ->> 'name'), 'lang', field ->> 'name');
                    EXECUTE format('CREATE INDEX %I ON %I USING gin (%I)', 'ix_' || substr(md5(collection.name || ':tsv:' || (field ->> 'name')), 1, 24), collection.name, 'tsv_' || (field ->> 'name'));
                END LOOP;
            END LOOP;
        END
        $columns$;
        """;

    /// <summary>
    /// The third step (C6.1): the tenant becomes a string. The function that makes collections keys them by a
    /// <c>tenant_id</c> of text under the platform's policy and settings, and every collection still keyed by a uuid
    /// (<c>workspace_id</c>, or a <c>tenant_id</c> of type uuid) is made again with its fields, partitions and HNSW
    /// parameters, and its rows copied across with the uuid's text as the tenant. The tenant is the key a collection is
    /// partitioned by, whose type PostgreSQL cannot change in place, so the table is rebuilt rather than altered. A
    /// collection already keyed by text is left alone, so the script can run again.
    /// </summary>
    private static string Tenant() => $$$"""
        {{{EnsureFunctionSql("CREATE OR REPLACE FUNCTION", TokenTextColumn, TenantShape)}}}

        DO $tenant$
        DECLARE
            moved record;
            table_id regclass;
            partitions integer;
            vector_options text[];
            hnsw_m integer;
            hnsw_ef_construction integer;
            vector_column text;
        BEGIN
            FOR moved IN
                SELECT c.name, c.fields, a.attname AS column_name
                FROM {{{CollectionsTable}}} AS c
                JOIN pg_attribute AS a ON a.attrelid = to_regclass(format('%I', c.name)) AND a.attnum > 0 AND NOT a.attisdropped
                WHERE a.attname = 'workspace_id' OR (a.attname = 'tenant_id' AND a.atttypid = 'uuid'::regtype)
                ORDER BY c.name
            LOOP
                table_id := to_regclass(format('%I', moved.name));
                SELECT count(*) INTO partitions FROM pg_inherits WHERE inhparent = table_id;
                SELECT i.reloptions INTO vector_options
                FROM pg_index AS x JOIN pg_class AS i ON i.oid = x.indexrelid
                WHERE x.indrelid = table_id AND i.relname = 'ix_' || substr(md5(moved.name || ':vector'), 1, 24);
                hnsw_m := coalesce((SELECT split_part(o, '=', 2)::integer FROM unnest(vector_options) AS o WHERE o LIKE 'm=%'), 16);
                hnsw_ef_construction := coalesce((SELECT split_part(o, '=', 2)::integer FROM unnest(vector_options) AS o WHERE o LIKE 'ef_construction=%'), 64);
                vector_column := CASE WHEN EXISTS (SELECT FROM pg_attribute WHERE attrelid = table_id AND attname = 'embedding' AND NOT attisdropped) THEN ', embedding' ELSE '' END;

                EXECUTE format('CREATE TEMPORARY TABLE prismrag_search_moving AS SELECT %I::text AS tenant_id, id, dataset_id, document_id, generation, fields%s FROM %I',
                    moved.column_name, vector_column, moved.name);
                EXECUTE format('DROP TABLE %I', moved.name);
                DELETE FROM {{{CollectionsTable}}} AS c WHERE c.name = moved.name;
                PERFORM {{{EnsureFunction}}}(moved.name, moved.fields, greatest(partitions, 1), hnsw_m, hnsw_ef_construction);
                EXECUTE format('INSERT INTO %I (tenant_id, id, dataset_id, document_id, generation, fields%s) SELECT tenant_id, id, dataset_id, document_id, generation, fields%s FROM prismrag_search_moving',
                    moved.name, vector_column, vector_column);
                DROP TABLE prismrag_search_moving;
            END LOOP;
        END
        $tenant$;
        """;

    // The function that makes a collection or adds fields to it, with the statement that adds a text field's column and
    // the shape of the collections it makes.
    private static string EnsureFunctionSql(string create, string textColumn, CollectionShape shape) => $$$"""
        {{{create}}} {{{EnsureFunction}}}(collection text, spec jsonb, partitions integer, hnsw_m integer, hnsw_ef_construction integer)
        RETURNS void
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = public, pg_temp
        AS $ensure$
        DECLARE
            predicate constant text := $predicate${{{shape.Predicate}}}$predicate$;
            application_role boolean := EXISTS (SELECT FROM pg_roles WHERE rolname = 'prism_rag_app');
            registered jsonb;
            field jsonb;
            known jsonb;
            field_name text;
            field_type text;
            dimensions integer;
            operator_class text;
            partition_name text;
        BEGIN
            IF collection IS NULL OR collection !~ '^[a-z][a-z0-9_]{0,39}$' THEN
                RAISE EXCEPTION 'A collection name is a lower-case identifier of at most 40 characters, not "%".', collection USING ERRCODE = '22023';
            END IF;
            IF partitions IS NULL OR partitions NOT BETWEEN 1 AND 256 OR hnsw_m NOT BETWEEN 2 AND 100 OR hnsw_ef_construction NOT BETWEEN 4 AND 1000 THEN
                RAISE EXCEPTION 'The partitions or HNSW parameters of the collection "%" are out of range.', collection USING ERRCODE = '22023';
            END IF;
            IF jsonb_typeof(spec) IS DISTINCT FROM 'array' THEN
                RAISE EXCEPTION 'The fields of the collection "%" are not a list.', collection USING ERRCODE = '22023';
            END IF;

            FOR field IN SELECT value FROM jsonb_array_elements(spec) LOOP
                field_name := field ->> 'name';
                field_type := field ->> 'type';
                IF field_name IS NULL OR field_name !~ '^[a-z][a-z0-9_]{0,47}$' THEN
                    RAISE EXCEPTION 'A field name is a lower-case identifier of at most 48 characters, not "%".', field_name USING ERRCODE = '22023';
                END IF;
                IF field_type IS NULL OR field_type NOT IN ('keyword', 'text', 'integer', 'float', 'boolean', 'datetime', 'dense_vector', 'sparse_vector', 'json') THEN
                    RAISE EXCEPTION 'The field "%" has the type "%", which the store does not know.', field_name, field_type USING ERRCODE = '22023';
                END IF;
                IF field_type = 'dense_vector' AND (field_name <> 'vector' OR (field ->> 'dimensions')::integer NOT BETWEEN 1 AND 16000
                    OR coalesce(field ->> 'metric', '') NOT IN ('cosine', 'dot_product', 'euclidean')) THEN
                    RAISE EXCEPTION 'The store keeps one dense vector, named vector, of 1 to 16000 dimensions; the field "%" is not one.', field_name USING ERRCODE = '22023';
                END IF;
            END LOOP;

            -- Two hosts ensuring the same collection at once: the second waits, then finds it.
            PERFORM pg_advisory_xact_lock(hashtext('prismrag_search:' || collection));
            SELECT c.fields INTO registered FROM {{{CollectionsTable}}} AS c WHERE c.name = collection;

            IF registered IS NULL THEN
                IF to_regclass(format('%I', collection)) IS NOT NULL THEN
                    RAISE EXCEPTION 'A table named "%" exists and is not a search collection.', collection USING ERRCODE = '42P07';
                END IF;

                EXECUTE format($ddl$
                    CREATE TABLE %I (
                        {{{shape.Column}}} {{{shape.Type}}} NOT NULL,
                        id text COLLATE "C" NOT NULL,
                        dataset_id uuid NOT NULL,
                        document_id uuid NULL,
                        generation integer NOT NULL,
                        fields jsonb NOT NULL,
                        available boolean GENERATED ALWAYS AS (fields -> 'available' IS DISTINCT FROM 'false'::jsonb) STORED,
                        ts_config regconfig GENERATED ALWAYS AS (prismrag_search_config(fields ->> 'lang')) STORED,
                        PRIMARY KEY ({{{shape.Column}}}, id)
                    ) PARTITION BY HASH ({{{shape.Column}}})
                    $ddl$, collection);
                EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', collection);
                EXECUTE format('CREATE POLICY {{{shape.Policy}}} ON %I USING %s WITH CHECK %s', collection, predicate, predicate);

                -- A partition read directly is under the same policy as the table.
                FOR i IN 0 .. partitions - 1 LOOP
                    partition_name := collection || '_p' || i;
                    EXECUTE format('CREATE TABLE %I PARTITION OF %I FOR VALUES WITH (MODULUS %s, REMAINDER %s)', partition_name, collection, partitions, i);
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', partition_name);
                    EXECUTE format('CREATE POLICY {{{shape.Policy}}} ON %I USING %s WITH CHECK %s', partition_name, predicate, predicate);
                    IF application_role THEN
                        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE %I TO prism_rag_app', partition_name);
                    END IF;
                END LOOP;

                EXECUTE format('CREATE INDEX %I ON %I ({{{shape.Column}}}, dataset_id, document_id)', 'ix_' || substr(md5(collection || ':scope'), 1, 24), collection);
                EXECUTE format('CREATE INDEX %I ON %I USING gin (fields jsonb_path_ops)', 'ix_' || substr(md5(collection || ':fields'), 1, 24), collection);
                IF application_role THEN
                    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE %I TO prism_rag_app', collection);
                END IF;

                registered := '[]'::jsonb;
                INSERT INTO {{{CollectionsTable}}} (name, fields) VALUES (collection, registered);
            END IF;

            -- A field that exists must be the same; a new one is added. Only text and the vector need columns.
            FOR field IN SELECT value FROM jsonb_array_elements(spec) LOOP
                field_name := field ->> 'name';
                field_type := field ->> 'type';
                known := NULL;
                SELECT value INTO known FROM jsonb_array_elements(registered) WHERE value ->> 'name' = field_name;
                IF known IS NOT NULL THEN
                    IF known IS DISTINCT FROM field THEN
                        RAISE EXCEPTION 'The field "%" of the collection "%" exists with another definition. A collection changes only by gaining fields.', field_name, collection USING ERRCODE = '42P16';
                    END IF;
                    CONTINUE;
                END IF;

                IF field_type = 'text' THEN
                    EXECUTE format(
                        {{{textColumn}}}
                    EXECUTE format('CREATE INDEX %I ON %I USING gin (%I)', 'ix_' || substr(md5(collection || ':tsv:' || field_name), 1, 24), collection, 'tsv_' || field_name);
                ELSIF field_type = 'dense_vector' THEN
                    dimensions := (field ->> 'dimensions')::integer;
                    operator_class := CASE field ->> 'metric' WHEN 'cosine' THEN 'vector_cosine_ops' WHEN 'dot_product' THEN 'vector_ip_ops' ELSE 'vector_l2_ops' END;
                    EXECUTE format('ALTER TABLE %I ADD COLUMN embedding vector(%s) NULL', collection, dimensions);
                    EXECUTE format('CREATE INDEX %I ON %I USING hnsw (embedding %s) WITH (m = %s, ef_construction = %s)',
                        'ix_' || substr(md5(collection || ':vector'), 1, 24), collection, operator_class, hnsw_m, hnsw_ef_construction);
                END IF;

                registered := registered || jsonb_build_array(field);
            END LOOP;

            UPDATE {{{CollectionsTable}}} SET fields = registered WHERE name = collection;
        END
        $ensure$;
        """;

    // The tenant column of the collections a version of the function makes, its type, their policy and its predicate.
    private sealed record CollectionShape(string Column, string Type, string Policy, string Predicate);
}
