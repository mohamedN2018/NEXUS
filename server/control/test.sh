#!/bin/sh
# Builds the panel and tests it with PostgreSQL and Redis in containers of its own. Leaves nothing running.
cd "$(dirname "$0")" || exit 1
docker compose -f compose.test.yml build -q test && docker compose -f compose.test.yml run --rm --quiet-pull test; r=$?
docker compose -f compose.test.yml down -v >/dev/null 2>&1
exit $r
