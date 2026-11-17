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
compose_clean() {
  env -u POSTGRES_PASSWORD -u POSTGRES_DB -u POSTGRES_USER \
    -u SEQ_ADMIN_PASSWORD_HASH \
    -u POSTGRES_BIND_ADDRESS -u POSTGRES_HOST_PORT \
    -u SEQ_BIND_ADDRESS -u SEQ_HOST_PORT \
    -u APPDATA docker compose --env-file "$tmp_env" "$@"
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

: > "$tmp_env"
cat > "$tmp_env" <<'EOF'
SEQ_ADMIN_PASSWORD_HASH='TestOnly-dummy-Seq-hash-value'
EOF
expect_missing_secret_failure POSTGRES_PASSWORD

cat > "$tmp_env" <<'EOF'
POSTGRES_PASSWORD=TestOnly-dummy-PG-password-0123456789
EOF
expect_missing_secret_failure SEQ_ADMIN_PASSWORD_HASH

cat > "$tmp_env" <<'EOF'
POSTGRES_PASSWORD=TestOnly-dummy-PG-password-0123456789
SEQ_ADMIN_PASSWORD_HASH='TestOnly-$dummy-Seq-hash-value'
EOF
pg_password='TestOnly-dummy-PG-password-0123456789'
seq_hash='TestOnly-$dummy-Seq-hash-value'
seq_compose_hash="${seq_hash//\$/\$\$}"
expected_connection="Host=postgres;Port=5432;Database=clean-architecture-template;Username=postgres;Password=$pg_password;Include Error Detail=false"
rendered="$(compose_clean config --format json)"
jq -e '
  (.services.postgres.ports | length == 1 and .[0].published == "5432" and .[0].host_ip == "127.0.0.1") and
  (.services.seq.ports | length == 1 and .[0].published == "8081" and .[0].host_ip == "127.0.0.1")
' <<< "$rendered" >/dev/null
jq -e --arg pg_password "$pg_password" --arg seq_hash "$seq_compose_hash" --arg expected_connection "$expected_connection" '
  .services.postgres.environment.POSTGRES_PASSWORD == $pg_password and
  .services.seq.image == "datalust/seq:2026.1.17526" and
  .services.seq.environment.SEQ_FIRSTRUN_ADMINPASSWORDHASH == $seq_hash and
  (.services.seq.environment | has("SEQ_FIRSTRUN_NOAUTHENTICATION") | not) and
  .services["web-api"].environment.ConnectionStrings__Database == $expected_connection
' <<< "$rendered" >/dev/null

overrides="$(env -u POSTGRES_PASSWORD -u POSTGRES_DB -u POSTGRES_USER \
  -u SEQ_ADMIN_PASSWORD_HASH -u POSTGRES_BIND_ADDRESS -u POSTGRES_HOST_PORT \
  -u SEQ_BIND_ADDRESS -u SEQ_HOST_PORT -u APPDATA \
  POSTGRES_BIND_ADDRESS=0.0.0.0 POSTGRES_HOST_PORT=15432 \
  SEQ_BIND_ADDRESS=0.0.0.0 SEQ_HOST_PORT=18081 \
  docker compose --env-file "$tmp_env" config --format json)"
jq -e '
  (.services.postgres.ports | length == 1 and .[0].host_ip == "0.0.0.0" and .[0].published == "15432") and
  (.services.seq.ports | length == 1 and .[0].host_ip == "0.0.0.0" and .[0].published == "18081")
' <<< "$overrides" >/dev/null

echo "Operational security configuration checks passed."
