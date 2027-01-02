# Glossary

The agreed name for every concept in this plugin. The UI, the docs, messages, and code use these words and no others.

* Use the **Term** in the UI, the docs, and messages.
* The **In Code** column names the type or member that holds it, when the code name differs.
* Never use a word from the **Not** column for the concept.
* Add a term here before it appears anywhere else. Rename it here first when it changes, then everywhere in the same commit.

## Servers and Connections

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Server | Role: a Jellyfin server with users that runs Zooid, plays, and syncs | `ServerRole.Server` | Node, instance, host |
| Depot | Role: a server with no users that stores files and ships them | `ServerRole.Depot` | Seed, edge |
| This server | The server whose dashboard is open | Local | Destination, target |
| Connection | Two servers that accepted each other. Every call between them is signed | `SourceServer` with `Identity` | Pairing, peer, server entry |
| Source | A connection this one reads files or data from | `SourceServer` | Parent, origin, upstream |
| Peer | A connected server, in the API docs and code, not the UI | `Peer*` | Partner, remote |
| Server ID | A hash of a server's signing key, so it cannot be claimed without the key | `ServerId`, `PeerId` | Jellyfin ID |
| Fingerprint | The short form of a server ID admins compare | `ServerIds.Fingerprint` | Code, hash |
| Join code | A one time code that starts a connection | `JoinCode` | Invite, token |
| Introduction | A connection offering a friend a connection to another, which both must accept | `IntroductionTicket` | Referral |
| Manager | The one connection that may introduce this server without asking. Its introductions are accepted as they arrive | `ManagerServerId` | Owner, admin |
| Waiting | A join or introduction that waits for this server's admin to answer | `PendingConnection` | Pending, request |
| Joining | A join this server started that waits on the other server, tried again every 5 minutes | `OutgoingJoin` | Outgoing, started join |
| Disconnect | Ends a connection and forgets its rows, hints, and links, leaving the files | `ConnectionBook.Disconnect` | Cut, remove |
| Block server | Refuses a server ID until it is unblocked | `BlockedServerIds` | Ban |
| Server URL | The address this server uses to reach another, and the addresses others use for this one | `Url`, `OwnUrls` | Address, host, endpoint |
| Alternative URLs | More addresses for a connection, tried in order after its Server URL | `AlternativeUrls` | Fallback, mirror |
| Allow private network address | Lets an address be a loopback, LAN, or WireGuard address | `AllowPrivateNetwork` | Allow LAN, local address |
| Address lock | The addresses, ranges, and host names a connection may call this server from. None means anywhere | `AddressLock` | Whitelist, IP filter |
| Plays as | The local user a connection's plays and downloads show under | `PlaysAsUserId` | Guest, fallback user |
| Reader rating | How this server rates a connection that reads from it: None, Low, Medium, or High | `ReaderRating` | Priority, weight |
| Rank | A connection's place in the **Connections** table. Higher wins ties | Order in `Servers` | Priority, weight |
| Sync types | The switches on a connection for Content, Metadata, and People. A type that is off is never scanned, asked, sent, or taken over that connection | `SyncContent`, `SyncMetadata`, `SyncPeople`, `Takes` | Modules, features |

## Directions

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Direction | Which way changes travel over a connection | `ServerMode` | Mode, role |
| Pull | This server reads from that one on a schedule | `ServerMode.Pull` | Download, mirror |
| Push | This server sends its changes to that one as they happen | `ServerMode.Push` | Upload |
| Sync | Both ways, for equals | `ServerMode.Sync` | Two way, bidirectional |
| Protocol | The numbered wire format two servers must share to exchange changes | Protocol version | API version |

## Mappings and Libraries

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Offered library | A library this server lets a connection map | `OfferedLibraryIds` | Share, export |
| Library mapping | Which offered library of a connection fills which library and path here | `LibraryMapping` | Library link, library pair |
| Root folder | The folder a mapped library starts at. Files match by path under it | `LocalRootPath` | Stolon path, library path |
| Split | A library mapping that fills more than one path here | `SplitRootPaths` | Spread, stripe |
| Split rule | How a split picks the path for a new title folder: **Balanced** or **Fill in order** | `SplitRule` | Strategy, mode |
| Title folder | The first folder under a mapped path, which holds one show or film. It is never split | `PathPlacement.TitleFolder` | Item folder |
| Version rule | Which version of a title a mapping keeps when connections offer different files | `VersionRule` | Precedence, quality mode |
| Versions per title | How many versions a mapping keeps side by side, or **As they came** | `VersionsPerTitle` | Keep both |
| Storage | How a library mapping keeps its files, as **Copy** or **Link** | | Mode, sync type |
| Copy | A full file downloaded to this server | | Download, local file |
| Library filter | **Allow All**, a **Whitelist**, or a **Blacklist** of files, collections, and playlists | `LibraryFilterMode` | Rule, include list |
| Whitelist | A library filter mode that keeps only what it names | `LibraryFilterMode.Whitelist` | Allow list |

## Files

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Piece list | The SHA-256 of each 1 MiB of a file | `PieceList` | Checksum |
| File ID | A file's size and a hash of its piece list, the same on every server for the same bytes | `PieceList.FileId` | Fingerprint, hash |
| Came from | The connection a file arrived through, and the server it was first added on | `SyncItem.ServerKey`, `SyncItem.OriginServerId` | Origin chain |
| Deleted here by hand | A file or title a user removed, which no connection brings back until it is queued again | `HandDeletionStore` | Tombstone |
| Original | The file a source holds, before any conversion | | Master, raw file |
| Converted copy | A file another server made from its original in the format this one asked for | `SyncItem.ConvertedSize` | Transcode, optimized version |
| Converted files | The settings a server asks its sources for a format with, for downloads, streams, or both | `ConversionWish` | Transcoded downloads |
| Converted stream | A linked video its source converts while it plays, which is never saved as a file | `LinkConversion` | Transcode, remote transcoding |
| Converting for other servers | The source's switch that converts files for the servers that ask | `ConvertDownloads` | Transcoding |
| Video profile | What the players here play in a video: containers, codecs, HDR, and limits. Anything else is converted | `ConversionWish` | Preset, quality |
| Audio profile | The same for music and audiobooks | `ConversionWish` | Music format |
| Conversion record | How a converted copy was made: its original's size and the profile | `ConversionRecord` | History, metadata |
| Work | The streams a server sends and the files it converts | `PeerLoad` | Load, workload in docs |
| Fallback | Which file is taken when no server has or makes the format: **Closest**, **Highest quality**, **Smallest file**, or **First available** | `ConversionFallback` | Preferred size, quality |
| No room | A title that fits no path of its split, which waits until one has room | | Full, blocked |

## Syncing

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Sync type | Content, Metadata, or People | Module | Feature, module |
| Content | Media files | `ContentSync` | Media, files |
| Metadata | Item details and images | `MetadataSync` | Info |
| People | People's details and images | `PeopleSync` | Persons, cast |
| History | What a matched user watched, and where they stopped | `History` | Watch state, play state |
| Offered user | A user here whose history a connection may sync | `HistoryUserIds` | Shared user |
| Matched user | A user a connection offers, paired with a user here | `HistoryMatches` | Linked user, mapped user |
| Sync content | The scheduled task that refreshes and downloads files | | Content task |
| Sync information | The scheduled task for metadata and people | | Info task |
| Scan | A scheduled pass that compares everything with every source | Refresh | Poll, crawl |
| Full scan | A scan that also checks each synced file on disk | | Deep scan |
| Sync table | The table of tracked items for one sync type, on that type's tool | `ISyncTableManager` | Grid, list |
| Precedence | Who speaks for an item held on several servers, **Newest** or **Ranked** | `SyncPrecedence` | Priority, winner |
| Newest | The server that changed an item last speaks for it | `SyncPrecedence.Newest` | Latest |
| Ranked | The highest ranked server that holds an item speaks for it | `SyncPrecedence.Rank` | Priority |
| Origin | The server a copy of a file first came from | | Owner, home |
| Stamp | The server and time of the edit a value came from | `ObjectVersion` | Version tag, timestamp |
| Approvals | Whether new and changed files download on their own, wait, or are left alone | | Confirmations |
| Removed files | What happens to a local file once its item is gone from the source | | Deletions, orphans |
| Metadata provider | Zooid as a Jellyfin metadata and image fetcher that reads from the connections this one pulls from | `PeerMetadataSource` | Fetcher, scraper |
| Media segment provider | Zooid as a Jellyfin media segment provider that copies segments from the same file on the servers this one pulls from | `PeerSegmentProvider` | Segment plugin, intro provider |
| Media segment | A marked part of a file, such as an intro or credits, as Jellyfin names it | `MediaSegmentDto` | Chapter, marker, skip |
| Recycling bin | The folder removed and replaced files move to when it is on | | Trash, recycle bin |

### Item Statuses

| Term | Meaning | In Code |
| :--- | :--- | :--- |
| Pending | Waiting for approval | `SyncStatus.Pending` |
| Queued | Will be synced on the next run | `SyncStatus.Queued` |
| Synced | Matches the source | `SyncStatus.Synced` |
| Errored | Failed and will be retried | `SyncStatus.Errored` |
| Ignored | Will not be synced until queued again | `SyncStatus.Ignored` |
| Deleting | Will be removed on the next run | `SyncStatus.Deleting` |
| Pending deletion | Waiting for approval to be removed | |

## Live Changes

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Live changes | Changes servers announce to each other as they happen | Hints | Real time sync, push sync |
| Hint | A message that says what changed, never the value | `OutboundHint`, `InboundHint` | Event, notification, update |
| Change queue | The **Queue** page of hints waiting, sent, and failed | | Hint queue, outbox |
| Send changes after | How long an item must go untouched before its hint goes out | | Debounce, delay |
| Gathering | A change waiting out **Send changes after** | | Collecting, buffering |
| Sent | A hint the peer accepted, waiting for it to finish | `OutboundState.Sent` | Delivered |
| Failed | A hint the peer refused as malformed, or one that ran out of **Max tries**. It is not retried | `OutboundState.Failed` | Rejected, dead |
| Held | A change kept back for the scheduled scan because it keeps coming back | Loop breaker | Throttled, blocked |
| Paused | A server left alone for a while because it cannot take changes | | Suspended, backed off |
| Echo | A change sent back to the server it came from | | Loop, bounce |
| One hop | A server announces only changes made on it, never ones it received | | Relay, forward |

## Links

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Link | A `.strm` Zooid wrote for a source file. A `.strm` a user made is never a link | | Shortcut, stub, pointer |
| Linking server | The server that holds the link | | Client, consumer |
| Allow linking | The source's switch that lets a server link its files | | Sharing |
| Compatibility mode | Plays links for clients that send no token, matched to a signed-in play by its play session. **Disabled** or **Enabled** on a source's connection, and **Disabled**, **Cached only**, or **Enabled** on the linking server | `LinkCompatibility`, `LinkCompatibilityMode` | Legacy mode, unsigned mode, tokenless |
| Link cache | Local copies of links that were played | `LinkCache` | Cache, buffer |
| Cached link | A link whose file is in the link cache | `Cached` | Downloaded link, local link |
| Link check | The check during **Sync content** that each link still streams | | Validation, health check |
| Always keep | Shows and films a Link library holds as copies | | Pin, keep local |
| Permanent copy | A full copy held in a Link library, with the reason | `KeptCopies` | Kept copy, local override |
| Turn back into links | Makes permanent copies links again | Unkeep | Revert, demote |

## Pool Cache

| Term | Meaning | In Code | Not |
| :--- | :--- | :--- | :--- |
| Pool cache | Whole titles a holder keeps ahead of time for its connections, in its own folder beside the link cache, under the same Cache size | `PoolStore` | Depot cache, store, seed |
| Pool share | The most of the link cache's **Cache size** the pool cache may use. 0 is off | `PoolSharePercent` | Pool size, quota |
| Holder | A server with a pool share and a link cache that is on, whatever its role, or a connection that keeps a file in its pool cache | `PoolHolder`, `IsHolder` | Seeder, mirror |
| Holders per title | How many holders should keep each title | `HoldersPerTitle` | Copies, replicas |
| Pool fill speed | The most pool fills may use, under the download speed | `PoolFillSpeedMbps` | Seed speed |
| Monthly data | The most pool fills and pool serving may move in a month, counted again from the 1st in UTC | `MonthlyDataGb`, `PoolAllowance` | Quota, cap |
| Pool fill | Copying a source's file into the pool cache, checked against its piece list | `PoolFiller` | Seed, prefetch |
| Holdings | What a holder's pool cache holds, as it answers its connections | `PoolHoldings` | Inventory |
| Permit | A source's signed word, given with a piece list, that one connection may read one file from a holder | `FilePermit` | Token, ticket, grant |
| Vouch | A source's signed word, good for one hour and given only to the connection it is about, that the connection is its own, so holders name that source's titles to it | `ConnectionVouch`, `VouchCollector` | Token, ticket, pass |
| Storage offline | The pool cache's marker file is missing or does not match, as when its drive is gone, so it neither fills, drops, nor serves | `PoolStore.IsOnline` | Unmounted, empty |

## Housekeeping

| Term | Meaning | Not |
| :--- | :--- | :--- |
| Activity page | Jellyfin's dashboard activity log | Activity feed, log page |
| Server log | Jellyfin's log files | Debug log |
| Reset | Forgets a sync table's tracking, never media | Wipe, purge |
| Usage | The **Statistics** page's chart of the synced files as copies, links, and cached links | File stats, breakdown |
| Space | The **Statistics** page's pies of the pool space of this server and each connection | Disk usage, capacity |
| Cache size | The **Storage** page's bar of how much of the cache is used, split into the link cache and the pool cache while there is a pool share | Disk usage |
| Prune safety limit | The stop that refuses to remove a large share of links or rows in one run | Breaker, guard |
