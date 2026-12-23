# Stash Playbill

A Jellyfin 12 plugin that keeps Jellyfin the same as [Stash](https://github.com/stashapp/stash).

- **Order doesn't matter.** If Jellyfin scans a file before Stash knows it, the info arrives as soon as Stash has it. Later changes in Stash follow too, within a few minutes.
- **Clean metadata.** Leave out men, directors, names or tags. Whoever slipped in before gets removed.
- **Collections** from studios, networks and performers, from a number of videos you choose, and your own from any mix of studios, tags and performers.
- **Pictures** for collections, studios and performers that have none.
- **Pick one yourself.** Edit images can search the pictures that belong to a collection, performer or title.
- **Preview first.** It shows what would change, title by title. Nothing is written until you switch it on.
- Fields you lock in Jellyfin stay yours. Pictures only fill empty places. Libraries without files from Stash are never touched, and nothing is ever written to Stash.

## Install

Dashboard > Plugins > Repositories > add

    https://raw.githubusercontent.com/svenkrupp/Stash-Playbill/main/manifest.json

then install **Stash Playbill** from the catalog and restart Jellyfin. It can run next to the older Stash plugin and takes over its address and key.

## Files it keeps

In Jellyfin's data folder under `stash-playbill`: `report.json` (last full check or preview), `preview.log` (every change the preview found) and `changes.log` (every change with the value before it).

Inspired by [Jellyfin.Plugin.Stash](https://github.com/DirtyRacer1337/Jellyfin.Plugin.Stash) by DirtyRacer1337. MIT.
