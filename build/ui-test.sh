#!/usr/bin/env bash
# Opens every page and dialog of the window at the supported sizes, in both languages, and reports anything that is cut off.
# Nine parts run at the same time, each with its own service and data folder. Needs about a minute.
# Usage: build/ui-test.sh [extra arguments of Nexus.UiTests]. Pictures: add --shots <folder>. With --pages only those pages are opened.
. "$(dirname "$0")/env.sh"; cd "$ROOT"; mkdir -p .artifacts/test; rm -f .artifacts/test/ui-*
EXE=$(ls -t tests/Nexus.UiTests/bin/{x64/,}{Debug,Release}/net10.0-windows10.0.22000.0/Nexus.UiTests.exe 2>/dev/null | head -1)
[ -n "$EXE" ] || { echo "Build tests/Nexus.UiTests first."; exit 1; }
one() { timeout 280 "$EXE" --lang "$2" --theme "$3" "${@:4}" > ".artifacts/test/ui-$1.txt" 2>&1; echo $? > ".artifacts/test/ui-$1.rc"; }
if [[ " $* " == *" --pages "* ]]; then one en en dark "$@" & one ar ar light "$@" & else
  A=0,1,2,3,4,5,6,7,8,9,10,11; B=12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27
  one en-1 en dark --pages $A "$@" & one en-2 en light --pages $B "$@" & one en-3 en dark --pages 99 --dialogs "$@" & one en-large en light --zoom 200 --sizes 1280x720,1920x1080 --dialogs "$@" &
  one ar-1 ar light --pages $A "$@" & one ar-2 ar dark --pages $B "$@" & one ar-3 ar light --pages 99 --dialogs "$@" & one ar-large ar dark --zoom 150 --sizes 1280x720,1600x900 --dialogs "$@" &
  one ar-small ar light --zoom 80 --sizes 800x480,1280x720 --dialogs "$@" &
fi; wait; rc=0
for f in .artifacts/test/ui-*.rc; do n=${f%.rc}; r=$(cat "$f"); echo "== ${n##*ui-} rc=$r"; tail -"${LINES_MAX:-60}" "$n.txt"; [ "$r" = 0 ] || rc=1; done; exit $rc
