#!/usr/bin/env bash
# Runs independent test classes side by side against an existing build. Usage: build/test.sh Class1 Class2 ...
. "$(dirname "$0")/env.sh"; cd "$ROOT"; mkdir -p .artifacts/test
CONF=${CONF:-Debug}
# Solution and project builds write to different folders; an old copy in the other one must not be tested by mistake.
DLL=$(ls -t tests/Nexus.Tests/bin/{x64/,}$CONF/net10.0-windows10.0.22000.0/Nexus.Tests.dll 2>/dev/null | head -1)
[ -n "$DLL" ] || { echo "Build tests/Nexus.Tests ($CONF) first."; exit 1; }
NEWER=$(find src tests/Nexus.Tests -name '*.cs' -newer "$DLL" -not -path '*/obj/*' -not -path '*/bin/*' | head -3); [ -z "$NEWER" ] || echo "WARNING: changed after the build: $NEWER"
run() { dotnet vstest "$DLL" --TestCaseFilter:"FullyQualifiedName~Nexus.Tests.$1." --logger:"console;verbosity=${VERB:-normal}" > ".artifacts/test/$1.txt" 2>&1; r=$?; grep -qE '(Total tests|Total): +[1-9]' ".artifacts/test/$1.txt" || r=99; echo $r > ".artifacts/test/$1.rc"; }
for c in "$@"; do run "$c" & done; wait; rc=0
for c in "$@"; do r=$(cat ".artifacts/test/$c.rc"); echo "== $c rc=$r $(grep -E '^ *(Total tests|Passed|Failed|Total time):' ".artifacts/test/$c.txt" | tr -s ' \n' ' ')"; [ "$r" = 0 ] || { rc=1; grep -vE '^\s+Passed |^$' ".artifacts/test/$c.txt" | head -${LINES_MAX:-45}; }; done; exit $rc
