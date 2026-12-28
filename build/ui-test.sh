#!/usr/bin/env bash
# Opens every page of the window at the supported sizes, in both languages at the same time, and reports anything that is cut off.
# Usage: build/ui-test.sh [extra arguments of Nexus.UiTests]. Pictures: add --shots <folder>.
. "$(dirname "$0")/env.sh"; cd "$ROOT"; mkdir -p .artifacts/test
EXE=$(ls -t tests/Nexus.UiTests/bin/{x64/,}{Debug,Release}/net10.0-windows10.0.22000.0/Nexus.UiTests.exe 2>/dev/null | head -1)
[ -n "$EXE" ] || { echo "Build tests/Nexus.UiTests first."; exit 1; }
one() { timeout 280 "$EXE" --lang "$1" --theme "$2" "${@:3}" > ".artifacts/test/ui-$1.txt" 2>&1; echo $? > ".artifacts/test/ui-$1.rc"; }
one en dark "$@" & one ar light "$@" & wait; rc=0
for l in en ar; do r=$(cat ".artifacts/test/ui-$l.rc"); echo "== $l rc=$r"; tail -"${LINES_MAX:-60}" ".artifacts/test/ui-$l.txt"; [ "$r" = 0 ] || rc=1; done; exit $rc
