#!/bin/sh
# Only invoked in a disposable, network-disabled bootstrap container.
set -eu
root=/var/lib/postgresql/data
test -z "$(ls -A "$root")" || exit 12
mkdir "$root/space" "$root/bootstrap"
chown postgres:postgres "$root/space" "$root/bootstrap"
gosu postgres sh -eu <<'BOOT'
export PGDATA=/var/lib/postgresql/data/bootstrap
initdb --auth-local=trust --auth-host=scram-sha-256 --encoding=UTF8 --locale=C >/dev/null
echo 'host all all all scram-sha-256' >> "$PGDATA/pg_hba.conf"
pg_ctl -s -o "-c listen_addresses='' -c log_statement=none -c log_min_error_statement=panic -c log_min_messages=panic" -w start
trap 'pg_ctl -s -m fast -w stop' EXIT
psql -Xq -v ON_ERROR_STOP=1 -d postgres <<'SQL'
DO $init$
DECLARE
    owner_data jsonb := pg_read_file('/run/secrets/owner')::jsonb;
    app_data jsonb := pg_read_file('/run/secrets/app')::jsonb;
BEGIN
    IF owner_data->>'Username' = app_data->>'Username' OR
        owner_data->>'Password' = app_data->>'Password' THEN
        RAISE EXCEPTION 'Invalid role pair';
    END IF;
    EXECUTE format('CREATE ROLE %I LOGIN SUPERUSER PASSWORD %L', owner_data->>'Username', owner_data->>'Password');
    EXECUTE format('CREATE ROLE %I LOGIN PASSWORD %L', app_data->>'Username', app_data->>'Password');
    IF app_data->>'Username' <> 'research_app' THEN
        -- Existing migrations grant to this group.
        CREATE ROLE research_app NOLOGIN;
        EXECUTE format('GRANT research_app TO %I', app_data->>'Username');
    END IF;
END
$init$;
SELECT format('CREATE DATABASE research OWNER %I', pg_read_file('/run/secrets/owner')::jsonb->>'Username') \gexec
REVOKE ALL ON DATABASE research FROM PUBLIC;
GRANT CONNECT ON DATABASE research TO research_app;
\connect research
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
ALTER ROLE postgres NOLOGIN;
SQL
pg_ctl -s -m fast -w stop
trap - EXIT
BOOT
mv "$root/bootstrap" "$root/cluster"
