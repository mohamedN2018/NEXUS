#!/usr/bin/env bash
# Runs independent test classes side by side against an existing build. Usage: build/test.sh Class1 Class2 ...
. "$(dirname "$0")/env.sh"; cd "$ROOT"; mkdir -p .artifacts/test
CONF=${CONF:-Debug}; DLL="tests/Nexus.Tests/bin/x64/$CONF/net10.0-windows10.0.22000.0/Nexus.Tests.dll"; [ -f "$DLL" ] || DLL="${DLL/x64\//}"
run() { dotnet vstest "$DLL" --TestCaseFilter:"FullyQualifiedName~Nexus.Tests.$1." > ".artifacts/test/$1.txt" 2>&1; echo $? > ".artifacts/test/$1.rc"; }
for c in "$@"; do run "$c" & done; wait; rc=0
for c in "$@"; do r=$(cat ".artifacts/test/$c.rc"); echo "== $c rc=$r $(grep -E '^ *(Total tests|Passed|Failed|Total time)' ".artifacts/test/$c.txt" | tr -s ' \n' ' ')"; [ "$r" = 0 ] || { rc=1; grep -vE '^\s+Passed |^$' ".artifacts/test/$c.txt" | head -${LINES_MAX:-45}; }; done; exit $rc
