#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

for command in docker jq grep sed; do
  command -v "$command" >/dev/null || {
    echo "Required command not found: $command" >&2
    exit 1
  }
done
docker compose version >/dev/null

sdk_version="$(jq -r '.sdk.version' global.json)"
ci_version="$(sed -n 's/^  DOTNET_VERSION: "\([^"]*\)"$/\1/p' .github/workflows/build.yml)"
[[ "$sdk_version" == "10.0.403" && "$ci_version" == "$sdk_version" ]] || {
  echo "global.json and CI must both pin the approved SDK 10.0.403 (found $sdk_version / $ci_version)" >&2
  exit 1
}
grep -Eq 'dotnet/sdk:10\.0\.403' src/Web.Api/Dockerfile
grep -Eq 'dotnet/aspnet:10\.0\.14' src/Web.Api/Dockerfile

tmp_env="$(mktemp)"
trap 'rm -f "$tmp_env"' EXIT

# Variables the Compose file requires. Compose reports only the first missing
# variable, so every required variable is verified in isolation: the variable
# under test is omitted while all other required variables are supplied as
# placeholders.
required_secret_names=(POSTGRES_PASSWORD SEQ_ADMIN_PASSWORD_HASH JWT_SECRET BOOTSTRAP_ADMIN_PASSWORD)

pg_password='TestOnly-dummy-PG-password-0123456789'
seq_hash='TestOnly-$dummy-Seq-hash-value'
jwt_secret='TestOnly-dummy-JWT-signing-secret-0123456789'
bootstrap_password='TestOnly-Dummy-Bootstrap-Pw-0123456789!'

# Shell variables would win over the --env-file, so every variable the Compose
# file interpolates is removed from the environment before rendering.
compose_unsets=(
  -u POSTGRES_PASSWORD -u POSTGRES_DB -u POSTGRES_USER
  -u SEQ_ADMIN_PASSWORD_HASH
  -u POSTGRES_BIND_ADDRESS -u POSTGRES_HOST_PORT
  -u SEQ_BIND_ADDRESS -u SEQ_HOST_PORT
  -u API_BIND_ADDRESS
  -u ASPNETCORE_ENVIRONMENT -u ALLOWED_HOSTS
  -u JWT_SECRET -u JWT_ISSUER -u JWT_AUDIENCE -u JWT_EXPIRATION_IN_MINUTES
  -u JWT_REQUIRE_HTTPS_METADATA
  -u DATABASE_MIGRATIONS_APPLY_ON_STARTUP
  -u BOOTSTRAP_ADMIN_ENABLED -u BOOTSTRAP_ADMIN_EMAIL -u BOOTSTRAP_ADMIN_USERNAME
  -u BOOTSTRAP_ADMIN_FIRST_NAME -u BOOTSTRAP_ADMIN_LAST_NAME -u BOOTSTRAP_ADMIN_PASSWORD
  -u APPDATA
)

compose_clean() {
  env "${compose_unsets[@]}" docker compose --env-file "$tmp_env" "$@"
}

# Writes the temporary env file with every required variable except the one
# named by the argument.
write_env_without() {
  local omitted="$1"
  local name
  : > "$tmp_env"
  for name in "${required_secret_names[@]}"; do
    if [[ "$name" == "$omitted" ]]; then
      continue
    fi
    case "$name" in
      POSTGRES_PASSWORD) printf "%s='%s'\n" "$name" "$pg_password" >> "$tmp_env" ;;
      SEQ_ADMIN_PASSWORD_HASH) printf "%s='%s'\n" "$name" "$seq_hash" >> "$tmp_env" ;;
      JWT_SECRET) printf "%s='%s'\n" "$name" "$jwt_secret" >> "$tmp_env" ;;
      BOOTSTRAP_ADMIN_PASSWORD) printf "%s='%s'\n" "$name" "$bootstrap_password" >> "$tmp_env" ;;
      *) echo "Unhandled required variable: $name" >&2; exit 1 ;;
    esac
  done
}

expect_missing_secret_failure() {
  local required_name="$1"
  local output_file
  output_file="$(mktemp)"
  if compose_clean config --format json >"$output_file" 2>&1; then
    rm -f "$output_file"
    echo "Compose unexpectedly accepted missing $required_name" >&2
    exit 1
  fi
  if ! grep -Fq "Set $required_name in .env" "$output_file"; then
    sed -n '1,12p' "$output_file" >&2
    rm -f "$output_file"
    echo "Compose failed for a reason other than the expected missing $required_name" >&2
    exit 1
  fi
  rm -f "$output_file"
}

for required_name in "${required_secret_names[@]}"; do
  write_env_without "$required_name"
  expect_missing_secret_failure "$required_name"
done

cat > "$tmp_env" <<'EOF'
POSTGRES_PASSWORD=TestOnly-dummy-PG-password-0123456789
SEQ_ADMIN_PASSWORD_HASH='TestOnly-$dummy-Seq-hash-value'
JWT_SECRET=TestOnly-dummy-JWT-signing-secret-0123456789
BOOTSTRAP_ADMIN_PASSWORD=TestOnly-Dummy-Bootstrap-Pw-0123456789!
EOF
seq_compose_hash="${seq_hash//\$/\$\$}"
expected_connection="Host=postgres;Port=5432;Database=clean-architecture-template;Username=postgres;Password=$pg_password;Include Error Detail=false"
rendered="$(compose_clean config --format json)"
jq -e '
  (.services.postgres.ports | length == 1 and .[0].published == "5432" and .[0].host_ip == "127.0.0.1") and
  (.services.seq.ports | length == 1 and .[0].published == "8081" and .[0].host_ip == "127.0.0.1") and
  ([.services["web-api"].ports[] | select(.published == "5000" or .published == "5001")] | length == 2) and
  all(.services["web-api"].ports[] | select(.published == "5000" or .published == "5001"); .host_ip == "127.0.0.1")
' <<< "$rendered" >/dev/null
jq -e --arg pg_password "$pg_password" --arg seq_hash "$seq_compose_hash" --arg expected_connection "$expected_connection" '
  .services.postgres.environment.POSTGRES_PASSWORD == $pg_password and
  .services.seq.image == "datalust/seq:2026.1.17526" and
  .services.seq.environment.SEQ_FIRSTRUN_ADMINPASSWORDHASH == $seq_hash and
  (.services.seq.environment | has("SEQ_FIRSTRUN_NOAUTHENTICATION") | not) and
  .services["web-api"].environment.ConnectionStrings__Database == $expected_connection
' <<< "$rendered" >/dev/null

# The API container must receive everything it needs to start: an explicit
# AllowedHosts entry, a JWT signing secret, issuer/audience, migrations on
# startup and a bootstrap administrator.
jq -e --arg jwt_secret "$jwt_secret" --arg bootstrap_password "$bootstrap_password" '
  .services["web-api"].environment.ASPNETCORE_ENVIRONMENT == "Development" and
  .services["web-api"].environment.AllowedHosts == "localhost" and
  .services["web-api"].environment.Jwt__Secret == $jwt_secret and
  .services["web-api"].environment.Jwt__Issuer == "CleanArchitecture.Api" and
  .services["web-api"].environment.Jwt__Audience == "CleanArchitecture.Client" and
  .services["web-api"].environment.Jwt__ExpirationInMinutes == "60" and
  .services["web-api"].environment.Jwt__RequireHttpsMetadata == "false" and
  .services["web-api"].environment.DatabaseMigrations__ApplyOnStartup == "true" and
  .services["web-api"].environment.BootstrapAdministrator__Enabled == "true" and
  .services["web-api"].environment.BootstrapAdministrator__Email == "admin@example.invalid" and
  .services["web-api"].environment.BootstrapAdministrator__Username == "admin" and
  .services["web-api"].environment.BootstrapAdministrator__FirstName == "Local" and
  .services["web-api"].environment.BootstrapAdministrator__LastName == "Administrator" and
  .services["web-api"].environment.BootstrapAdministrator__Password == $bootstrap_password and
  (.services["web-api"].environment | has("Cors__AllowedOrigins") | not) and
  (.services["web-api"].environment | has("Authentication__RefreshTokenTransport__AllowedCookieOrigins") | not)
' <<< "$rendered" >/dev/null

# Overriding the environment to Production must still leave an explicit
# AllowedHosts entry, otherwise the production host guard rejects the API.
# The base Compose file is rendered on its own (-f docker-compose.yml): the
# local docker-compose.override.yml pins Development for the Visual Studio
# workflow and would mask the deployment path.
production_rendered="$(env "${compose_unsets[@]}" ASPNETCORE_ENVIRONMENT=Production \
  docker compose --env-file "$tmp_env" -f docker-compose.yml config --format json)"
jq -e '
  .services["web-api"].environment.ASPNETCORE_ENVIRONMENT == "Production" and
  .services["web-api"].environment.AllowedHosts == "localhost" and
  (.services["web-api"].environment.AllowedHosts | contains("*") | not) and
  (.services["web-api"].ports | length == 2) and
  all(.services["web-api"].ports[]; .host_ip == "127.0.0.1")
' <<< "$production_rendered" >/dev/null

overrides="$(env "${compose_unsets[@]}" \
  POSTGRES_BIND_ADDRESS=0.0.0.0 POSTGRES_HOST_PORT=15432 \
  SEQ_BIND_ADDRESS=0.0.0.0 SEQ_HOST_PORT=18081 \
  API_BIND_ADDRESS=0.0.0.0 \
  docker compose --env-file "$tmp_env" config --format json)"
jq -e '
  (.services.postgres.ports | length == 1 and .[0].host_ip == "0.0.0.0" and .[0].published == "15432") and
  (.services.seq.ports | length == 1 and .[0].host_ip == "0.0.0.0" and .[0].published == "18081") and
  ([.services["web-api"].ports[] | select(.published == "5000" or .published == "5001")] | length == 2) and
  all(.services["web-api"].ports[] | select(.published == "5000" or .published == "5001"); .host_ip == "0.0.0.0")
' <<< "$overrides" >/dev/null

echo "Operational security configuration checks passed."
