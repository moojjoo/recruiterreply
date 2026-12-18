#!/usr/bin/env bash
# Start only a fresh PostgreSQL cluster. Never use a configured application database.
set -euo pipefail
cd "$(dirname "$0")/../.."
export PATH="/usr/lib/postgresql/16/bin:$PATH"
# Vite proxies /api to localhost:5002. Refuse to target an existing process.
if curl -s --noproxy '*' --max-time 2 http://localhost:5002/api/health >/dev/null; then
  echo "Port 5002 must be free for the integration API." >&2
  exit 1
fi
unset PGHOSTADDR PGSERVICE PGSERVICEFILE PGDATABASE PGOPTIONS
work=$(mktemp -d /tmp/rr-integration.XXXXXXXX)
cleanup() {
  if [[ -f "$work/data/postmaster.pid" ]]; then
    pg_ctl -D "$work/data" -m fast -w stop
  fi
  rm -rf -- "$work"
}
trap cleanup EXIT

export PGHOST=127.0.0.1 PGUSER=rr_ci
PGPORT=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
PGPASSWORD=$(openssl rand -hex 24)
export PGPORT PGPASSWORD
initdb -D "$work/data" -U "$PGUSER" --auth=scram-sha-256 --pwfile=<(printf '%s\n' "$PGPASSWORD") --encoding=UTF8 --locale=C >/dev/null
pg_ctl -D "$work/data" -l "$work/postgres.log" -o "-h $PGHOST -p $PGPORT -k $work" -w start
bash scripts/ci/postgres-tests.sh

createdb -w rr_browser
# A clean content root keeps developer appsettings and .env files out of the API.
api="$PWD/backend/bin/Release/net10.0/RecruiterReply.dll"
mkdir -p "$work/app/root"
(
  cd "$work/app/root"
  exec env -i PATH="$PATH" HOME="$work" ASPNETCORE_URLS=http://localhost:5002 \
    Database__AutoMigrate=true PGPASSWORD="$PGPASSWORD" \
    ConnectionStrings__DefaultConnection="Host=$PGHOST;Port=$PGPORT;Username=$PGUSER;Database=rr_browser" \
    dotnet "$api"
) >"$work/api.log" 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null || true; wait "$pid" || true; cleanup' EXIT
for attempt in {1..60}; do
  if ! kill -0 "$pid" || [[ "$attempt" == 60 ]]; then
    tail -30 "$work/api.log" >&2
    exit 1
  fi
  if curl -fs http://127.0.0.1:5002/api/health >/dev/null; then break; fi
  sleep 1
done
export PLAYWRIGHT_JSON_OUTPUT_FILE="$work/browser.json"
npx --no-install playwright test --config tests/integration/playwright.config.ts consent.spec.ts
# Playwright exits zero for a skipped test. Require an actual Chromium pass.
node - "$work/browser.json" <<'NODE'
const { stats } = require(process.argv[2]);
if (stats.expected !== 1 || stats.skipped || stats.flaky || stats.unexpected) {
  throw new Error('Expected one passing consent integration test');
}
NODE
