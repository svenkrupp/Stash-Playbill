# Stash Playbill — notes for Claude

Read first: Home Server project → `claude/playbill.md` (what it does, decisions, gotchas, his settings, open items). Jellyfin itself: `claude/jellyfin.md`.

- `src/Core` has no Jellyfin in it: rules, compare, matching, plans, Stash client. Test it locally: `dotnet run --project tests/Core`.
- The rest needs NuGet, so it only builds in GitHub Actions. `tests/server/run.mjs` runs it on a real Jellyfin with a fake Stash (10-17 min).
- New version = raise `<Version>` in `src/StashPlaybill.csproj` **and** add `## <version>` to `CHANGELOG.md`; CI releases it and updates `manifest.json`
  (pull before the next push). `[skip ci]` for docs.
- Public repo: no keys, no real titles or names in tests.
- Never write to Stash. Never touch a library Stash has no files in. Locked fields stay. Empty Stash values never blank Jellyfin's.
- Only pictures Playbill saved itself may be changed (`Shown` in `state.json`). New behaviour gets its own switch, off.
