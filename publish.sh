#!/usr/bin/env bash
# Makes a release and adds it to manifest.json, once per version number. What's new comes from CHANGELOG.md.
set -euo pipefail
V=$(grep -oP '(?<=<Version>)[^<]+' src/StashPlaybill.csproj)
if gh release view "v$V" >/dev/null 2>&1; then echo "v$V is out already"; exit 0; fi
NOTES=$(awk -v v="## $V" '$0==v{on=1;next} /^## /{on=0} on' CHANGELOG.md | sed '/^$/d')
[ -n "$NOTES" ] || { echo "CHANGELOG.md has nothing for $V"; exit 1; }
Z="stash-playbill_$V.zip"
zip -jq "$Z" out/Jellyfin.Plugin.StashPlaybill.dll LICENSE
gh release create "v$V" "$Z" --title "v$V" --notes "$NOTES" --target "$GITHUB_SHA"
V="$V" NOTES="$NOTES" SUM=$(md5sum "$Z" | cut -d' ' -f1) URL="https://github.com/$GITHUB_REPOSITORY/releases/download/v$V/$Z" node -e '
const fs = require("fs"), f = "manifest.json", m = JSON.parse(fs.readFileSync(f)), e = process.env;
m[0].versions = [{ version: e.V, changelog: e.NOTES, targetAbi: "12.0.0.0", sourceUrl: e.URL, checksum: e.SUM, timestamp: new Date().toISOString().slice(0, 19) + "Z" }, ...m[0].versions.filter(v => v.version !== e.V)].slice(0, 20);
fs.writeFileSync(f, JSON.stringify(m, null, 2) + "\n");'
git config user.name ci && git config user.email ci@users.noreply.github.com
git add manifest.json && git commit -qm "manifest: v$V" && git pull -q --rebase && git push -q
