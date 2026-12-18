#!/usr/bin/env bash
# Run only against a fresh, disposable local cluster. These tests roll migrations back.
set -euo pipefail

: "${PGPASSWORD:?Set a disposable PostgreSQL password}"
if [[ ${PGHOST:-} != 127.0.0.1 || ! ${PGPORT:-} =~ ^[0-9]+$ || ! ${PGUSER:-} =~ ^[a-zA-Z0-9_]+$ ]]; then
  echo "Expected PGHOST=127.0.0.1, a numeric PGPORT and a simple PGUSER" >&2
  exit 1
fi

unset PGHOSTADDR PGSERVICE PGSERVICEFILE

# Never reuse an existing database, even if a previous run failed.
for database in rr_test_billing rr_test_identity rr_test_career; do
  createdb -w "$database"
done

# Npgsql reads PGPASSWORD directly. Keep credentials out of command arguments.
server="Host=$PGHOST;Port=$PGPORT;Username=$PGUSER"
export BILLING_TEST_DATABASE_URL="$server;Database=rr_test_billing"
export IDENTITY_LINK_TEST_DATABASE_URL="$server;Database=rr_test_identity"
export CAREER_AGENT_TEST_DATABASE_URL="$server;Database=rr_test_career"

results=$(mktemp -d)
trap 'rm -rf "$results"' EXIT
dotnet test backend/RecruiterReply.Tests/RecruiterReply.Tests.csproj -c Release --no-build \
  --filter 'FullyQualifiedName~PostgresTests&FullyQualifiedName!~ConsentAudit' \
  --logger 'console;verbosity=normal' --logger 'trx;LogFileName=postgres.trx' \
  --results-directory "$results"

# dotnet test can exit successfully after discovering zero tests or skipping cases.
python3 scripts/ci/verify-postgres-tests.py "$results/postgres.trx"
