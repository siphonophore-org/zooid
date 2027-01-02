# Versioning

Releases use a four part version, `JJ.JJ.F.B`. It matches the supported Jellyfin version, followed by the plugin's own feature and bug count.

```
12.4.0.0
└┬─┘ │ └ 0 = Plugin bug release within that feature
 │   └─── 0 = Plugin feature release
 └──────── 12.4 = Jellyfin version this build is released for
```

| Part | Raised when | Then |
| :--- | :--- | :--- |
| `JJ.JJ` | The plugin moves to a new Jellyfin version | `F` and `B` start at 0 |
| `F` | A release adds a feature or changes behavior | `B` starts at 0 |
| `B` | A release only fixes bugs | Nothing else changes |

Zooid needs Jellyfin 12.4.

## Stable Releases

`build.yaml` holds the version, and `build.sh` reads it from there. `build.sh` packs `dist/zooid-<version>.zip` with its `.md5` checksum and a bundled `meta.json`.

* Every push to `main` builds the zip into a draft release for that version, through `changelog.yaml`. When that version is already published, the workflow raises `B` by one and commits `build.yaml`.
* Publishing the draft by hand makes it a stable release.
* `publish.yaml` then tells the Siphonophore repository, so its manifests list the release.

## Unstable Builds

The unstable channel, `https://repo.siphonophore.org/unstable`, lists only test builds of the `unstable` branch, and the stable channel lists only stable releases. `release-unstable.yaml` publishes a test build every Friday at 15:00 UTC, and by hand from the Actions tab. A Friday run skips when the newest test build already holds the branch's last commit. A test build's version is the Jellyfin version, the year, and a count that goes up by one with each build, `JJ.JJ.YYYY.N`, such as `12.4.2026.1` and then `12.4.2026.2`. It sorts after every stable release, so a server on the unstable channel always takes the newest test build.

## What a Release Carries

Each release carries three numbers besides its version.

| Number | 12.4.7.0 | What it decides |
| :--- | :--- | :--- |
| Protocol | 2, oldest 2 | Which connections this one exchanges signed calls, live changes, and conflict checks with |
| Database schema | 4 | The layout of `zooid/sync.db` in the Jellyfin data folder |
| Minimum reader | 2 | The oldest schema whose code can still use the database |

A release raises the protocol only when a hint, a signed route, the way calls are signed, or a conflict rule changes in a way another server would misread. It raises the schema when the database layout changes, and the minimum reader only when that change alters or removes something older code relies on. The changelog says when the protocol changes.

## Mixing Versions in a Pool

!!! warning "12.4.6.0 needs a matching version"
    A server on 12.4.6.0 connects only to servers on 12.4.6.0 or a later version with the same protocol. Servers on 12.4.5.1 and older cannot sync with it, stream links from it, or join it. Update every connected server together. Connections, settings, and synced files stay as they are, and changes that wait in the queue are sent once both sides match.

History needs **Sync** as the **Direction** on both servers from 12.4.7.0 on. A server on 12.4.6.0 still takes history one way while its own side is **Pull**, from a server set to **Sync**, until it is updated.

Servers in a pool do not need the same plugin version while their protocols match. Each build speaks a numbered protocol and names the oldest protocol it still speaks. Two servers talk as long as those ranges overlap. Every signed call carries the `X-Zooid-Protocol` and `X-Zooid-Min-Protocol` headers, and calls to the peer routes also carry the plugin version in `X-Zooid-Version`, so the receiver can tell. See [API](API.md#protocol).

When the protocols do not overlap, the peer routes answer `426`, and changes for the other server wait in the queue while that server is paused. A caller that sends no protocol also gets `426`.

## Updating from an Older Version

!!! warning "Install 12.4.6.0 before any later version"
    12.4.6.0 is the last version that updates from 12.4.5.1 or older. A server on one of those installs 12.4.6.0 first, runs **Sync content** once so its links get their current address, and then installs a later version. A server that skips it starts with a fresh database, and its links stop playing.

## The Database

Zooid's database notes its schema and the oldest schema that can read it. A build that finds a database from a newer schema uses it unchanged when its own schema is at or above that minimum reader. Otherwise it keeps the file as a `.newer-*` backup and starts a fresh database. A database from schema 3, which 12.4.6.0 writes, is brought to this version with its rows. One from an older schema is kept as an `.older-*` backup, and a fresh one is started.

## Converted Downloads and Other Servers

[Converted downloads](Content.md#converted-downloads) need a source that advertises `Convert` among its features. Every other source sends its own files. Going back to 12.4.6.0 after converted copies have arrived makes that version download the originals over them, since it knows nothing of converted copies.

The conversion record, the workload, and the copies a link check offers are optional fields of protocol 2. A server that does not send them counts as idle, and its converted copies are never used in place of a conversion.

[Converted streams](Content.md#converted-streams) fall back to the original on any source that does not offer them.

## Links and Other Servers

[Links](Links.md) need a source that advertises `Link` among its features in `GET /zooid/peer/capabilities`. A server with a **Link** mapping waits for a source that does.
