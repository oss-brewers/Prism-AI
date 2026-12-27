-- 0021_mcp_servers (T8.3; L02, section 5): what accepting an MCP server's tools needs beyond the table of 0019. The list an administrator accepted is
-- kept beside the list last read, so that the difference between them can be shown and the accepted tools offered; with who accepted it and when,
-- and why the last read failed. A server's slug is the name Prism-Agents offers its tools under, <slug>__<tool>: a lower-case letter, then
-- lower-case letters, digits and single underscores, at most 32 characters, never ending with an underscore.

ALTER TABLE prism_studio.mcp_servers
    ADD COLUMN accepted_tools jsonb NOT NULL DEFAULT '[]',
    ADD COLUMN accepted_at timestamptz,
    ADD COLUMN accepted_by text,
    ADD COLUMN refresh_error text CHECK (refresh_error IS NULL OR length(refresh_error) <= 2000),
    DROP CONSTRAINT mcp_servers_slug_check,
    ADD CONSTRAINT mcp_servers_slug_check CHECK (slug ~ '^[a-z][a-z0-9_]{0,31}$' AND slug !~ '__' AND slug !~ '_$');
