#!/usr/bin/env bash
# Makes dist/NEXUS-showcase and its ZIP: texts and pictures for a website, with invented data only.
# Needs a debug build of tests/Nexus.UiTests, ffmpeg, Node.js and Chrome or Edge, and takes about a minute.
. "$(dirname "$0")/env.sh"; cd "$ROOT"; set -e
EXE=tests/Nexus.UiTests/bin/x64/Debug/net10.0-windows10.0.22000.0/Nexus.UiTests.exe
RAW=.artifacts/showcase; OUT=dist/NEXUS-showcase; rm -rf "$RAW" "$OUT" "$OUT.zip"; mkdir -p "$RAW" "$OUT/images/en" "$OUT/images/ar"
declare -A NAME=([00]=home [23]=talks [20]=blocklists [17]=privacy [18]=security [12]=speed [11]=usage [24]=modes)
# 1280 x 800 units inside the frame of the window, at 125 percent: 1600 x 1000 pixels.
shoot() { "$EXE" --sample --lang "$1" --theme "$2" --sizes 1296x839 --scale 1.25 --pages "$3" --shots "$RAW/$1-$2" "${@:4}" > "$RAW/$1-$2.txt" 2>&1 || { cat "$RAW/$1-$2.txt"; exit 1; }; }
P=0,11,12,17,18,20,23,24
shoot en light $P --dialogs & a=$!; shoot ar light $P --dialogs & b=$!; shoot en dark 0,23 & c=$!; shoot ar dark 0,23 & d=$!; wait $a; wait $b; wait $c; wait $d
webp() { ffmpeg -v error -y -i "$1" -vf "$3" -frames:v 1 -c:v libwebp -quality 88 -compression_level 6 "$2" < /dev/null; }
# Chrome or Edge, with a profile of its own that is thrown away.
BROWSER=$(ls "/c/Program Files/Google/Chrome/Application/chrome.exe" "/c/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" 2>/dev/null | head -1); [ -n "$BROWSER" ] || { echo "Chrome or Edge is missing."; exit 1; }
page() { "$BROWSER" --headless=new --disable-gpu --no-first-run --hide-scrollbars --allow-file-access-from-files --user-data-dir="$(cygpath -w "$ROOT/$RAW/browser-$1-$2")" --window-size="$3" --virtual-time-budget=4000 --screenshot="$(cygpath -w "$ROOT/$RAW/$2-$1.png")" \
  "file:///$(cygpath -m "$ROOT" | sed 's/ /%20/g')/build/showcase/cover.html?lang=$1&kind=$2&shots=../../$RAW" > /dev/null 2>&1; }
for l in en ar; do
  cp "$RAW/$l-light/00-1296x839-$l-light.png" "$RAW/00-$l.png"; cp "$RAW/$l-light/ask-$l-light.png" "$RAW/ask-$l.png"
  page $l cover 1600,1000 & page $l share 1200,630 & wait
  D="$OUT/images/$l"; fit="scale=1600:1000:flags=lanczos"
  webp "$RAW/cover-$l.png" "$D/cover.webp" "$fit"; webp "$RAW/cover-$l.png" "$D/card.webp" "scale=800:500:flags=lanczos"; webp "$RAW/share-$l.png" "$D/share.webp" "scale=1200:630"
  webp "$RAW/ask-$l.png" "$D/ask.webp" "scale=iw*1.5:-1:flags=lanczos,pad=1600:1000:(ow-iw)/2:(oh-ih)/2:color=0xe4e4ea"
  for n in "${!NAME[@]}"; do webp "$RAW/$l-light/$n-1296x839-$l-light.png" "$D/${NAME[$n]}.webp" "$fit" & done
  for n in 00 23; do webp "$RAW/$l-dark/$n-1296x839-$l-dark.png" "$D/${NAME[$n]}-dark.webp" "$fit" & done; wait
done
cp docs/images/logo.png "$OUT/images/"; cp src/Nexus.App/Assets/shield.png "$OUT/images/shield.png"; cp build/showcase/README.md "$OUT/"
node - "$OUT" <<'JS'
const fs = require('fs'), c = require('crypto'), out = process.argv[2], j = JSON.parse(fs.readFileSync('build/showcase/project.json', 'utf8'));
for (const f of ['NEXUS-Setup.exe', 'NEXUS-Portable.zip']) if (fs.existsSync('dist/' + f)) { const b = fs.readFileSync('dist/' + f); j.downloads.push({ file: f, megabytes: +(b.length / 1048576).toFixed(1), sha256: c.createHash('sha256').update(b).digest('hex') }); }
j.signed = false;
const max = { title: 200, short_description: 120, meta_title: 200, meta_description: 500, client_name: 200 };
for (const [l, t] of Object.entries(j.languages)) for (const [k, n] of Object.entries(max)) if (t[k].length > n) throw `${l}.${k} is ${t[k].length} long, at most ${n}`;
for (const l of ['en', 'ar']) for (const p of Object.keys(j.pictures)) if (!fs.existsSync(`${out}/images/${l}/${p}.webp`)) throw `picture ${l}/${p} is missing`;
fs.writeFileSync(out + '/project.json', JSON.stringify(j, null, 2) + '\n');
JS
powershell -NoProfile -Command "Compress-Archive -Path 'dist/NEXUS-showcase' -DestinationPath 'dist/NEXUS-showcase.zip'"
ls -la "$OUT/images/en"; du -sh "$OUT.zip"
