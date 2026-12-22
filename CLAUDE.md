# Stash Playbill — notes for Claude

Project doc: Home Server project → `claude/playbill.md` (decisions, state, gotchas).

- `src/Core` has no Jellyfin in it: rules, compare, matching, Stash client. Test it locally: `dotnet run --project tests/Core`.
- The rest needs NuGet, so it only builds in GitHub Actions. `tests/server/run.mjs` runs both plugins on a real Jellyfin with a fake Stash.
- New version = raise `<Version>` in `src/StashPlaybill.csproj` **and** add `## <version>` to `CHANGELOG.md`; CI releases it and updates `manifest.json`.
- Public repo: no keys, no real titles or names in tests.
- Never write to Stash. Never touch a library Stash has no files in. Locked fields stay. Empty Stash values never blank Jellyfin's.
