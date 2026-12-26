#!/bin/bash
# Runs on GitHub's Mac, started by .github/workflows/iphone.yml.
#   on-github.sh tools   gets Microsoft's iPhone tools for C#
#   on-github.sh app     makes PlatMO.ipa, for a real iPhone
#   on-github.sh try     opens the app in a pretend iPhone beside a small server, and takes pictures
set -euo pipefail
cd "$(dirname "$0")"
# these three belong together: change them together
SDK=10.0.405 WORKLOAD=10.0.405.2 XCODE=27.3
OUT="${GITHUB_WORKSPACE:-$PWD}/out"; mkdir -p "$OUT"
set_of() { node -p "String(JSON.parse(require('fs').readFileSync('phone.config.json','utf8'))['$1'] ?? '')"; }
build() { # build <kind of build> <kind of iPhone> [more]
  dotnet build PlatMO.iPhone.csproj -c "$1" -r "$2" -p:EnableCodeSigning=false "-p:AppName=$(set_of name)" "-p:ApplicationId=$(set_of id)" \
    "-p:Server=$(set_of server)" "-p:LockServer=$(set_of lockServer)" -p:BuildVersion=0.0.30.3 "-p:BuildAt=$(date +%s)000" "${@:3}"
}
app_of() { find "bin/$1" -maxdepth 4 -name '*.app' -type d | head -1; }

case "$1" in
tools)
  sudo xcode-select -s "/Applications/Xcode_$XCODE.app"; xcodebuild -version
  printf '{"sdk":{"version":"%s","rollForward":"latestPatch"}}' "$SDK" > global.json; dotnet --version
  sudo dotnet workload install ios --version "$WORKLOAD"
  ;;
app)
  build Release ios-arm64 || { echo "::warning::Building with the video player failed, trying without it"; rm -rf bin obj; build Release ios-arm64 -p:NoVideo=true; }
  app="$(app_of Release)"; test -n "$app"; du -sh "$app"; ls "$app/Frameworks" 2>/dev/null || true
  # the picture filter's engine has to be findable by its name inside the app
  if [ "$(xcrun dyld_info -exports "$app/Cord" | grep -c OrtGetApiBase || true)" != 0 ]; then echo "picture filter engine: there"; else echo "::warning::The picture filter's engine can't be found in the app"; fi
  rm -rf ipa; mkdir -p ipa/Payload; cp -R "$app" ipa/Payload/; (cd ipa && zip -qry "$OUT/PlatMO.ipa" Payload); ls -la "$OUT/PlatMO.ipa"
  ;;
try)
  (cd ../../../0.0.30.3/server && node --version && npm ci --omit=dev --no-audit --no-fund)
  node try-server.js > "$OUT/server.txt" 2>&1 & server=$!
  trap 'kill $server 2>/dev/null || true' EXIT
  build Debug iossimulator-arm64 -p:SelfTest=true || { echo "::warning::Building with the video player failed, trying without it"; rm -rf bin obj; build Debug iossimulator-arm64 -p:SelfTest=true -p:NoVideo=true; }
  app="$(app_of Debug)"; test -n "$app"; id_app="$(set_of id)"
  phone="$(xcrun simctl list devices available | grep -E '^ +iPhone [0-9]+ Pro \(' | tail -1 | grep -oE '[0-9A-F]{8}-[0-9A-F-]{27}')"; test -n "$phone" # an ordinary one: the folding iPhone has two screens
  xcrun simctl boot "$phone"; xcrun simctl bootstatus "$phone"; xcrun simctl install "$phone" "$app"
  xcrun simctl privacy "$phone" grant microphone "$id_app"
  for i in $(seq 30); do grep -q "TRY-SERVER ready" "$OUT/server.txt" && break; sleep 2; done; cat "$OUT/server.txt"
  log="$OUT/log.txt"; : > "$log"
  SIMCTL_CHILD_PLATMO_SERVER=http://127.0.0.1:3000 xcrun simctl launch --stdout="$log" --stderr="$OUT/errors.txt" "$phone" "$id_app"
  taken=0
  for i in $(seq 400); do
    n="$(grep -c 'PLATMO-TEST shot ' "$log" || true)"
    if [ "$n" -gt "$taken" ]; then
      taken=$((taken + 1)); name="$(grep 'PLATMO-TEST shot ' "$log" | sed -n "${taken}p" | sed 's/.*shot //' | tr -cd 'a-z')"
      xcrun simctl io "$phone" screenshot "$OUT/$taken-$name.png" || true
    fi
    grep -q 'PLATMO-TEST done' "$log" && break
    [ "$(xcrun simctl spawn "$phone" launchctl list 2>/dev/null | grep -c "$id_app" || true)" != 0 ] || { sleep 3; echo "The app is closed."; break; }
    sleep 1
  done
  xcrun simctl io "$phone" screenshot "$OUT/last.png" || true
  data="$(xcrun simctl get_app_container "$phone" "$id_app" data)"; find "$data" \( -name 'crash.log' -o -name 'voice.log' \) -exec cp {} "$OUT/" \; || true
  find ~/Library/Logs/DiagnosticReports -name 'Cord*' -exec cp {} "$OUT/" \; 2>/dev/null || true
  echo "---------- what the app said ----------"; grep 'PLATMO-TEST' "$log" || true
  echo "---------- errors ----------"; tail -40 "$OUT/errors.txt"; [ -f "$OUT/crash.log" ] && head -60 "$OUT/crash.log" || true
  echo "---------- end ----------"
  grep -q 'PLATMO-TEST done, 0 failed' "$log"
  ;;
esac
