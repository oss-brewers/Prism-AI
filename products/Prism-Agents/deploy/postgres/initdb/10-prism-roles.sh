#!/bin/sh
# Runs once, when the data volume is first initialised. It makes the roles of the two schemas, with the attributes their migrations give them
# (design 02, section 7; the schema prism_agents and Prism AI Workflow's prism_workflow), and a login for each use of them:
#   agents_owner       member of prism_agents_owner and prism_workflow_owner; runs `prism-agents migrate` and owns both schemas. Not a superuser.
#   agents_app         member of prism_agents_app and prism_workflow_app; the runtime's connection. Row-level security applies to it, and it
#                      cannot change the schema.
#   agents_management  member of prism_agents_management alone (WP-9.4, R-25): the reads across tenants of the background services and of an
#                      operator. It may set the scope across tenants, and write nothing.
# The migrations find the roles already there and grant each its privileges. None of the logins is a superuser or can bypass row-level security.
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v owner_password="$PRISM_OWNER_PASSWORD" -v app_password="$PRISM_APP_PASSWORD" -v management_password="$PRISM_MANAGEMENT_PASSWORD" \
  -v db="$POSTGRES_DB" <<'SQL'
CREATE ROLE prism_agents_owner NOLOGIN NOBYPASSRLS;
CREATE ROLE prism_agents_app NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
CREATE ROLE prism_agents_management NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
CREATE ROLE prism_workflow_owner NOLOGIN;
CREATE ROLE prism_workflow_app NOLOGIN;
CREATE ROLE agents_owner LOGIN PASSWORD :'owner_password' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE IN ROLE prism_agents_owner, prism_workflow_owner;
CREATE ROLE agents_app LOGIN PASSWORD :'app_password' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE IN ROLE prism_agents_app, prism_workflow_app;
CREATE ROLE agents_management LOGIN PASSWORD :'management_password' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE IN ROLE prism_agents_management;
-- The owner role of prism_agents creates its schema (the migration runner checks this grant), and the owner's login creates prism_workflow,
-- which Prism AI Workflow's migrator makes with AUTHORIZATION prism_workflow_owner.
GRANT CREATE ON DATABASE :"db" TO prism_agents_owner;
GRANT CONNECT, CREATE ON DATABASE :"db" TO agents_owner;
GRANT CONNECT ON DATABASE :"db" TO agents_app, agents_management;
REVOKE ALL ON DATABASE :"db" FROM PUBLIC;
SQL
