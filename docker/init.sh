#!/bin/sh
set -eu
mkdir -p /var/lib/postgresql/data/space
APP_SECRET="$(cat /run/secrets/app)"
test -n "$APP_SECRET"
export APP_SECRET
psql -X -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SET log_statement = 'none';
SET log_min_error_statement = 'panic';
\getenv app_secret APP_SECRET
CREATE ROLE research_app LOGIN PASSWORD :'app_secret';
REVOKE ALL ON DATABASE research FROM PUBLIC;
GRANT CONNECT ON DATABASE research TO research_app;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
SQL
unset APP_SECRET
