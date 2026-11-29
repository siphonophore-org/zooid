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

| Number | 12.4.2.0 | What it decides |
| :--- | :--- | :--- |
| Protocol | 1, oldest 1 | Which connections this one exchanges signed calls, live changes, and conflict checks with |
| Database schema | 2 | The layout of `zooid/sync.db` in the Jellyfin data folder |
| Minimum reader | 2 | The oldest schema whose code can still use the database |

A release raises the protocol only when a hint, a signed route, the way calls are signed, or a conflict rule changes in a way another server would misread. It raises the schema when the database layout changes, and the minimum reader only when that change alters or removes something older code relies on. The changelog says when the protocol changes.

## Mixing Versions in a Pool

Servers in a pool do not need the same plugin version. Each build speaks a numbered protocol and names the oldest protocol it still speaks. Two servers talk as long as those ranges overlap. Every signed call carries the `X-Zooid-Protocol` and `X-Zooid-Min-Protocol` headers, and calls to the peer routes also carry the plugin version in `X-Zooid-Version`, so the receiver can tell. See [API](API.md#protocol).

When the protocols do not overlap, the peer routes answer `426`, and changes for the other server wait in the queue while that server is paused. A caller that sends no protocol also gets `426`.

## The Database

Zooid's database notes its schema and the oldest schema that can read it. A build that finds a database from a newer schema uses it unchanged when its own schema is at or above that minimum reader. Otherwise it keeps the file as a `.newer-*` backup and starts a fresh database.

A database at schema 1 from Zooid 12.4.1 is emptied and set up again at the current schema, since its rows name servers that have no signed connection. Files on disk stay. A database at schema 1 that already has the current layout keeps its rows. A database that cannot be set up again is kept as an `.older-*` backup, and a fresh one is started.

## Links and Other Servers

[Links](Links.md) need a source that advertises `Link` among its features in `GET /zooid/peer/capabilities`. A server with a **Link** mapping waits for a source that does.
