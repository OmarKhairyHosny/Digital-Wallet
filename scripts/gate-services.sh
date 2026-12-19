#!/usr/bin/env bash
# scripts/gate-services.sh
# Starts the database the tests need on a GitHub machine (verify.yml and agent.yml run
# it). Never run it on your own PC: it installs PostgreSQL and replaces its access rules.
#
# It reads "services.postgres" in scripts/gate.config.json. Without it, it does nothing.
#   "services": {
#     "postgres": {
#       "version": "18",
#       "user": "app",
#       "database": "app",
#       "env": "ConnectionStrings__Default",
#       "connectionString": "Host={host};Port={port};Username={user};Database={database}"
#     }
#   }
# It installs that PostgreSQL version, starts it on port 5432, creates the user (it may
# create databases and roles, but is not a superuser) and the database it owns, and puts
# the connection string into the variable named by "env" for the next steps of the job.
#
# The connection goes through PostgreSQL's local socket folder ({host} becomes
# /var/run/postgresql), with no password. That is on purpose:
#   - In the Cloud lane the agent's commands run in a sandbox without network. A local
#     socket is a file, and the sandbox allows those (allowAllUnixSockets).
#   - Claude Code's environment scrub removes a variable whose value holds a password,
#     so a string with a password would never reach the agent's tests.
# So the access rules trust local connections. That is only acceptable because this
# machine exists for one job and nothing else runs on it.
set -euo pipefail

config="scripts/gate.config.json"
if [ ! -f "$config" ]; then
  echo "gate-services: $config not found (run this from the repository root)." >&2
  exit 2
fi
if ! jq -e '.services.postgres' "$config" >/dev/null 2>&1; then
  echo "gate-services: no database in $config (services.postgres). Nothing to start."
  exit 0
fi

read_setting() { jq -r --arg key "$1" --arg default "$2" '.services.postgres[$key] // $default | tostring' "$config"; }
version="$(read_setting version 18)"
user="$(read_setting user app)"
database="$(read_setting database app)"
env_name="$(read_setting env '')"
template="$(read_setting connectionString 'Host={host};Port={port};Username={user};Database={database}')"
port=5432
socket_dir=/var/run/postgresql

fail() { echo "::error::gate-services: $1" >&2; exit 2; }
[[ "$version" =~ ^[0-9]{2}$ ]] || fail "services.postgres.version must be a major version like \"18\", not '$version'"
[[ "$user" =~ ^[a-z_][a-z0-9_]{0,62}$ ]] || fail "services.postgres.user must be a plain lower-case name, not '$user'"
[[ "$database" =~ ^[a-z_][a-z0-9_]{0,62}$ ]] || fail "services.postgres.database must be a plain lower-case name, not '$database'"
[[ "$env_name" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] || fail "services.postgres.env must name the variable your tests read, for example ConnectionStrings__Default"
[ "$user" != "postgres" ] || fail "services.postgres.user must not be postgres (the tests get a user that is not a superuser)"
[[ "$template" != *$'\n'* ]] || fail "services.postgres.connectionString must be one line"

as_root=()
if [ "$(id -u)" -ne 0 ]; then as_root=(sudo -n); fi
as_postgres() { if [ "$(id -u)" -eq 0 ]; then runuser -u postgres -- "$@"; else sudo -n -u postgres "$@"; fi; }

echo "::group::Install PostgreSQL $version"
if [ ! -x "/usr/lib/postgresql/$version/bin/postgres" ]; then
  export DEBIAN_FRONTEND=noninteractive
  "${as_root[@]}" apt-get update -qq
  "${as_root[@]}" apt-get install -y -qq --no-install-recommends postgresql-common
  # The PostgreSQL project's own package source has every current version.
  "${as_root[@]}" /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh -y >/dev/null
  "${as_root[@]}" apt-get install -y -qq --no-install-recommends "postgresql-$version"
fi
"/usr/lib/postgresql/$version/bin/postgres" --version
echo "::endgroup::"

echo "::group::Start PostgreSQL $version on port $port"
# One cluster only: an image may come with another version on the same port.
while read -r cluster_version cluster_name _; do
  [ -n "${cluster_version:-}" ] || continue
  if [ "$cluster_version" != "$version" ] || [ "$cluster_name" != "main" ]; then
    "${as_root[@]}" pg_dropcluster --stop "$cluster_version" "$cluster_name"
  fi
done < <(pg_lsclusters -h)
if ! pg_lsclusters -h | grep -q "^$version main "; then
  "${as_root[@]}" pg_createcluster "$version" main >/dev/null
fi
"${as_root[@]}" pg_conftool "$version" main set port "$port"
"${as_root[@]}" pg_conftool "$version" main set listen_addresses localhost
hba="$(pg_conftool -s "$version" main show hba_file)"
printf '%s\n' \
  '# Written by scripts/gate-services.sh for a one-job CI machine. Never use this elsewhere.' \
  'local all postgres peer' \
  'local all all trust' \
  'host all all 127.0.0.1/32 trust' \
  'host all all ::1/128 trust' | "${as_root[@]}" tee "$hba" >/dev/null
"${as_root[@]}" pg_ctlcluster "$version" main restart
for _ in $(seq 1 30); do
  if pg_isready -q -h "$socket_dir" -p "$port"; then break; fi
  sleep 1
done
pg_isready -h "$socket_dir" -p "$port" || fail "PostgreSQL did not start"
echo "::endgroup::"

echo "::group::Create the user '$user' and the database '$database'"
as_postgres psql -v ON_ERROR_STOP=1 -q -h "$socket_dir" -p "$port" -d postgres \
  -v user="$user" -v database="$database" <<'SQL'
SELECT format('CREATE ROLE %I LOGIN CREATEDB CREATEROLE', :'user')
  WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = :'user') \gexec
SELECT format('CREATE DATABASE %I OWNER %I', :'database', :'user')
  WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = :'database') \gexec
SQL
psql -v ON_ERROR_STOP=1 -q -h "$socket_dir" -p "$port" -U "$user" -d "$database" -c 'SELECT 1' >/dev/null
echo "::endgroup::"

value="${template//\{host\}/$socket_dir}"
value="${value//\{port\}/$port}"
value="${value//\{user\}/$user}"
value="${value//\{database\}/$database}"
if [ -n "${GITHUB_ENV:-}" ]; then
  echo "$env_name=$value" >> "$GITHUB_ENV"
fi
echo "gate-services: PostgreSQL $version is ready. $env_name=$value"
