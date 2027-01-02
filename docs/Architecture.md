# Architecture

How the parts of Zooid connect, and the rules that hold across all of them. Paths are under `Jellyfin.Plugin.Zooid/`.

## Overview

```
Connect       Join code or introduction ──▶ ConnectController ──▶ JoinService, IntroductionService ──▶ ConnectionBook

Every call    SourceServerClient ──▶ ZooidSigningHandler ──▶ Other server ──▶ ZooidSignedFilter ──▶ Peer route

Scan          Other servers ──▶ Scan task ──▶ Sync table ──▶ Apply task ──▶ Jellyfin library

Copy          SyncMissingContentTask ──▶ DownloadService ──▶ ZooidContentController ──▶ Piece list check

Live, out     Jellyfin library ──▶ LocalChangeObserver ──▶ LocalHintPublisher ──▶ OutboundHintWorker ──▶ Other servers

Live, in      Other servers ──▶ PeerController.Queue ──▶ InboundHintWorker ──▶ Hint handler ──▶ Jellyfin library

Link          Player ──▶ LinkController ──▶ LinkStreamer ──▶ Source server or holder

Pool          FillPoolTask ──▶ DepotRunner ──▶ PoolFiller ──▶ PoolStore

Provider      Jellyfin refresh ──▶ PeerMetadataProvider ──▶ PeerMetadataSource ──▶ Source server
```

* **Connections** start with a join code or an introduction. Both servers accept each other, and each keeps the other's public keys.
* **Every call** between two connected servers is signed with a key only those two can work out, and every answer is signed back.
* **Scans** read every source on a schedule and settle everything. They are the safety net.
* **Copies** download a source's file and check it piece by piece against the source's piece list.
* **Live changes** carry a hint the moment something changes, between servers that both run Zooid.
* **Links** stream a source's file through Zooid on both servers instead of copying it.
* **The pool cache** keeps whole titles on a holder ahead of time, and a link plays from a holder with every piece checked against the source's piece list.
* **The metadata provider** answers Jellyfin's own refresh, identify, and image lookups from a source.
* **sync.db** holds every sync table, queue, stamp, and file record. The server's identity and the joins still being made live in their own encrypted files beside it.

A server's `Role` is `Server` or `Depot`. A depot is a server with no users that stores files and ships them. Any server with a pool share is a holder, whatever its role. See [Depots](Depots.md).

## Startup

`Plugin.cs` builds the plugin on `PluginBase` from Stolon.

* It registers the one dashboard page, `zooid`, every tool page and script in `Web/`, and Stolon's shared pages from `GetSharedPages`.
* `UpdateConfiguration` saves under `ConfigurationSaveLock`, and `OnConfigurationSaving` sanitizes the values and empties the link cache folder when the cache is turned off or moves. `PoolStore.SettleOnSave` keeps `PoolMarker`, and empties the pool cache's folder when the pool share goes to 0, the cache is turned off, or the cache moves.
* `OnUninstalling` empties the link cache and the pool cache.

`PluginServiceRegistrator.cs` registers services.

* Every class with `[PluginService]` is registered by reflection.
* `AddPluginSecretProtector` builds Stolon's `SecretProtector` from `Plugin.SecretsName`. `IdentityStore` and `ConnectStore` encrypt their files with it.
* `TimeProvider.System` is the clock, and `AddActivityLogger` writes to the **Activity** page.
* `LinkPlaybackFilter` is added as an MVC filter on Jellyfin's own routes.
* Fifteen services run in the background as hosted services. They are `LinkProbe`, `LinkPlaybackReporter`, `LinkSessionSweeper`, `LinkCacheFiller`, `OutboundHintWorker`, `InboundHintWorker`, `LocalChangeObserver`, `QueueMaintenanceService`, `PieceHasher`, `ConversionWorker`, `ConversionWaiter`, `HandDeletionObserver`, `MovedUserDataObserver`, `OutgoingJoinRetrier`, and `ManagerNotifier`.
* Two named `HttpClient`s reach other servers. `ZooidSource` may reach private addresses through `ConfigurationUtilities.ConnectPrivateAllowedAsync`, and `ZooidSourcePublic` may not, through `ConfigurationUtilities.ConnectPublicOnlyAsync`.
* Both clients refuse automatic redirects, wait at most `HintProtocol.ConnectTimeout` to connect and `SourceServerClient.AnswerLimit` for an answer, and carry Stolon's `StolonRetryHandler`, `RedirectRefusingHandler`, and `ZooidSigningHandler`, in that order.

`Services/Clients/SourceServerClientFactory` builds every `SourceServerClient`. It refuses an entry with no accepted identity and checks the Server URL with `ConfigurationUtilities.ValidateServerUrlForSsrf`. It puts `UrlFailoverHandler` over both named clients and `ConnectionOptionHandler` in front, so every request the client sends names its connection and is signed. `SourceServerClient` is split by area into `.Catalog`, `.Conversion`, `.Depots`, `.Images`, `.Library`, `.Links`, `.Peer`, `.People`, and `.Pieces`.

## Configuration

`Configuration/PluginConfiguration.cs` holds the settings.

* `Servers` is the list of connections, in rank order. An entry's place in the list is its rank.
* `Role`, `OwnUrls`, `PlaysAsUserId`, `ManagerServerId`, and `BlockedServerIds` describe this server to its connections.
* `Enable*Sync` turns each sync type on.
* `MetadataSyncPrecedence` and `PeopleSyncPrecedence` are each `Newest` or `Rank`. Content is decided by each library mapping's version rule.
* `HintDebounceSeconds` is **Send changes after**.
* `PoolSharePercent`, `HoldersPerTitle`, `PoolFillSpeedMbps`, and `MonthlyDataGb` are the pool cache's settings. `IsHolder` holds while `PoolSharePercent` is above 0 and the link cache is on. `PoolMarker` is the value of the pool's marker file, which the page never sets.

`Models/Configuration/SourceServer.cs` is one connection.

| Member | Holds |
| :--- | :--- |
| `Key` | A stable id carried on every row as `ServerKey` |
| `Identity` | The other server's `ConnectionIdentity`, with its server ID, public keys, install marker, role, and whether this server accepted it |
| `Name`, `ServerName` | The name this server gives it, and the name it gives itself |
| `Url`, `AllowPrivateNetwork`, `AlternativeUrls` | How to reach the server |
| `IsEnabled` | Whether the connection is on |
| `Mode` | `Pull`, `Push`, or `Sync`. `Pulls` and `Pushes` read it |
| `SyncContent`, `SyncMetadata`, `SyncPeople` | Which sync types travel over the connection. `Takes` reads them |
| `AddressLock` | The addresses, ranges, and host names the server may call from |
| `PlaysAsUserId` | The local user its reads, plays, and downloads show under |
| `ReaderRating` | How this server rates it as a reader of links |
| `OfferedLibraryIds` | The libraries of this server it may map |
| `LibraryMappings` | Roots, splits, the version rule, the library filter, `StorageMode`, `ExcludeFromLinkCache`, and **Always keep** picks |
| `AllowLinking` and the `Link*` members | What a linking server may stream |

`PeerId` reads `Identity.ServerId`, and `IsConfigured` holds once the identity is accepted and a Server URL is set.

A save from a page goes through Jellyfin's plugin configuration route to `Plugin.UpdateConfiguration`. A save from the plugin goes through `Services/Configuration/PluginConfigurationManager`, under the same `ConfigurationSaveLock`.

Every save writes the file through `Services/Configuration/SettingsFile`, which writes beside the file, reads it back, and only then moves it into place. Jellyfin starts a plugin from defaults when its file does not read, and saves those over it, so a file cut short or holding a character XML cannot read would lose every connection. Kept text is saved in this file too, as a run failure's reason, so its mark is U+E000, which XML can hold.

## Connections

The classes live in `Services/Connections/`. The operator routes are on `ConnectionsController`, and the routes other servers call are on `ConnectController`.

| Class | Does |
| :--- | :--- |
| `IdentityStore`, `IdentityKeys`, `PublicIdentity`, `ServerIds` | This server's identity, its keys, and its server ID |
| `JoinService`, `JoinCode`, `JoinProof`, `JoinOutcome`, `JoinRateLimiter` | Join codes, and joins made with them |
| `IJoinTransport`, `HttpJoinTransport` | The join call, the one call made before two servers share a key |
| `OutgoingJoinRetrier` | Tries again every five minutes the joins this server started that wait on the other server's admin |
| `IntroductionService`, `IntroductionTicket` | Introductions between two connections |
| `ConnectStore` | Join codes, joins, and introductions still being made |
| `ConnectionBook` | Adds, finds, and disconnects connections in the plugin configuration |
| `ConnectionRows` | Deletes what a disconnected connection leaves in `sync.db` |
| `DisconnectService` | Ends a connection on both servers, and ends one the other server ended |
| `IConnectionDirectory`, `ConfigConnectionDirectory`, `ConnectionKeys` | What a request check needs to know about a connection |
| `PairKeyCache`, `PairKeys` | The keys two connected servers share |
| `RequestSignature`, `SignedRequestParts`, `SignedAnswerParts` | What a signature covers |
| `RequestSigner`, `ZooidSigningHandler` | Sign outgoing requests and check their answers |
| `RequestVerifier`, `RequestCheck` | Check incoming requests for `ZooidSignedFilter` |
| `NonceCache`, `ClockOffsets` | Replay and clock checks |
| `UrlChooser` | The order a connection's addresses are tried in |
| `PeerCaller` | One signed call outside `SourceServerClient`, for the introduction steps and a disconnect |
| `FilePermit` | A source's signed permit to read one of its files from a holder's pool cache |

### Identity

`IdentityStore` makes this server's identity the first time it is asked, with `IdentityKeys.Create`. An identity is a P-256 signing key pair, a P-256 key exchange key pair, and a random install marker.

* It lives in `<Jellyfin data>/zooid/zooid-identity.json`, encrypted with `SecretProtector` through Stolon's `ProtectedJsonFileStore`. A reset of `sync.db` never touches it.
* `ServerIds.FromSigningKey` makes the server ID from the SHA-256 of the signing public key, as 32 characters of lowercase base32. An ID cannot be claimed without its key, and `PublicIdentity.IsGenuine` checks the two belong together.
* `ServerIds.Fingerprint` is the first twelve characters of the ID in three groups, which admins compare.
* A file that exists but cannot be read stops the plugin from making a fresh identity in its place. `POST /zooid/connections/identity/renew` makes one from **Troubleshooting**, and every connection must accept it again.

### Join Codes

1. `POST /zooid/connections/codes` calls `JoinService.MakeCode`. A `JoinCode` holds this server's ID, the address to call, a one time secret, and an expiry 24 hours out. It is written as `zooid1.` and base64url JSON.
2. `ConnectStore` keeps the code as an `IssuedJoinCode`, keyed by a hash of its secret, with whether using it connects at once. Its file is `<Jellyfin data>/zooid/zooid-connect.json`, encrypted with `SecretProtector`.
3. The other server pastes the code into `POST /zooid/connections/join`. `JoinService.JoinAsync` sends a `JoinRequest` through `HttpJoinTransport` to `POST /zooid/peer/connect/join`, with the code's ID in place of its secret, the joiner's public identity, and `JoinProof.Joiner`.
4. `ConnectController.Join` counts the caller in `JoinRateLimiter` and calls `JoinService.Answer`. It checks that the code is open and unused by another server, that the joiner's ID is its key's own, that the joiner is not blocked, and that the proof matches.
5. When the code connects at once, or the joiner is already accepted, `ConnectionBook.Accept` adds the connection and the answer carries `JoinProof.Host`, which covers both servers' keys. Otherwise the join waits as a `PendingConnection` and the answer is `202`.
6. An admin accepts a waiting join with `POST /zooid/connections/pending/{kind}/{serverid}/accept`. The join finishes the next time the joiner asks. `OutgoingJoinRetrier` asks every five minutes, and an admin on the joining side asks at once with `POST /zooid/connections/outgoing/{serverid}/retry` or drops the join with `DELETE /zooid/connections/outgoing/{serverid}`.
7. The joiner checks that the answering server's ID is the one the code names and that its proof holds, then calls `ConnectionBook.Accept` for its side.

`JoinProof` is an HMAC-SHA256 keyed by the code's secret. Someone in the middle who swaps a key breaks it, and a leaked code cannot carry another server's keys.

`ConnectionBook.Accept` refuses a server ID that is already connected with other keys, which is a clone or a renewed identity. A connection it adds starts as `Sync`.

### Introductions

`IntroductionService` lets one connection introduce two of its connections to each other. Both must agree.

1. The introducer asks one server, through `POST /zooid/peer/connect/introduceask`, to agree to meet the other.
2. That server signs an `IntroductionTicket` with its signing key. The ticket names the server it agrees to meet and the introducer, carries its own keys, and lasts 14 days. It signs at once and answers with the ticket when the introducer is its manager. Otherwise the ask waits for its admin, and once the admin agrees it sends the ticket to the introducer through `POST /zooid/peer/connect/ticket`.
3. The introducer checks the ticket and carries it to the other server through `POST /zooid/peer/connect/introduce`.
4. The other server keeps the introduction as a `PendingConnection`. It accepts at once when the introducer is its manager, and otherwise waits for its admin.
5. On accept, it sends a `TicketJoin` signed with its own signing key to `POST /zooid/peer/connect/ticketjoin` on the introduced server. The introduced server checks that the ticket is its own, names the joiner, and is unused, and that the joiner's signature holds.
6. Both sides call `ConnectionBook.Accept`.

The introducer only carries the ticket, so it cannot swap a key or introduce a server to anyone it did not agree to meet. The address an introduction carries may be private only when the accepting server's own entry for the introducer allows private addresses.

### Signed Calls

Two connected servers share a key that neither sends. `PairKeyCache` works it out once per connection from `IdentityKeys.SharedSecret`, an ECDH agreement, and `PairKeys.Derive`, an HKDF-SHA256 over both server IDs, and the use.

`RequestSigner` signs a request with HMAC-SHA256 over `RequestSignature.CanonicalRequest`, which covers the method, the path, the sorted query, the range, the SHA-256 of the body, both server IDs, a nonce, and the time. It sets these headers.

| Header | Holds |
| :--- | :--- |
| `X-Zooid-Protocol`, `X-Zooid-Min-Protocol` | This server's protocol range |
| `X-Zooid-From`, `X-Zooid-To` | The two server IDs |
| `X-Zooid-Nonce` | A one time value |
| `X-Zooid-Time` | The time, in the other server's clock |
| `X-Zooid-Sig` | The signature |

* `ZooidSigningHandler` signs every request that carries the `ZooidSigningHandler.Connection` option. `ConnectionOptionHandler` sets it on every `SourceServerClient` request, and `PeerCaller` sets it on its own.
* `ZooidSignedAttribute` puts `ZooidSignedFilter` on a controller or route. The filter reads the body, up to 16 MiB, and asks `RequestVerifier.Check`.
* The check passes when the request is addressed to this server, comes from an accepted and enabled connection that is not blocked, carries a good signature, has a time inside the window, uses a nonce not seen before, and comes from inside the connection's address lock. The lock is checked last, so only a call that proves its sender is recorded with its address.
* A route marked `ZooidEndsConnectionAttribute` skips only the enabled and address lock checks. The filter passes the mark to `RequestVerifier.Check`. Only `POST /zooid/peer/connect/disconnect` carries it, since it only removes the caller.
* Every refusal answers `403` with no reason. The reason goes to the server log.
* A route reads the sending connection with `ZooidSignedFilter.ConnectionOf`, or its entry and Plays as user with `ZooidCaller`. The signature says who sent a request.
* The filter holds the answer until it is whole and signs it with `RequestSignature.CanonicalAnswer`, which covers the status, the body hash, both IDs, the request's nonce, and the time. `RequestSigner.VerifyAnswer` checks it before anything reads it.
* A route marked `ZooidStreamAttribute` streams file bytes. Its answer is neither held nor signed, and its bytes are checked against the piece list instead.

### Replay and Clock Checks

* `NonceCache` remembers each sender's nonces for twice `NonceCache.Window`, which is five minutes, so no request is accepted twice.
* `ClockOffsets` keeps how far each connection's clock is from this one. A request whose time is off by more than the window gets `412` with this server's signed time, and `ZooidSigningHandler` learns the offset and signs the request again once.
* `RequestSigner.VerifyAnswer` also learns the offset from the signed `X-Zooid-Time` of a genuine answer when it drifts more than 30 seconds.

### Address Lock, Block, and Manager

* **Address lock** is `SourceServer.AddressLock`, a list of addresses, CIDR ranges, and host names, which `AddressLockEntry` reads. The `AddressLock` service refuses a signed call from outside it. An empty list allows any address.
    * A host name allows the addresses DNS gives for it. `AddressLock` keeps them for `AddressLock.Fresh`, 5 minutes, then looks the name up again in the background while calls use the old addresses. Only the first look up of a name holds a call, for up to 2 seconds. A failed look up allows nothing and is tried again after a minute.
    * `AddressLock.Note` keeps each connection's last caller address in memory, and `GET /zooid/connections` hands it to the editor. A refused address is logged as a warning once an hour for each connection.
* **Block server** adds the ID to `BlockedServerIds` through `POST /zooid/connections/{serverid}/block`. It saves the block first, drops what waits from that server, and then disconnects the connection as **Disconnect** does, so a call that fails or runs out of time leaves the block in place. `RequestVerifier`, `JoinService.Answer`, and `IntroductionService` refuse a blocked ID.
* **Disconnect** is `POST /zooid/connections/{serverid}/disconnect`, which calls `DisconnectService.DisconnectAsync`. Through `PeerCaller` it calls `POST /zooid/peer/connect/disconnect` on the other server, with a limit of `DisconnectService.TellLimit`, which is 10 seconds. The call takes only that limit, never the admin's request token, so a dropped page request still ends the connection here. A server that cannot be reached, refuses, or does not answer in time gets one warning in the server log and never stops the disconnect. It then calls `ConnectionBook.Disconnect`, and `ConnectionRows.Forget` deletes the connection's sync rows, the hints owed to it and sent by it, and its links. Copies stay. A connection the other server ended during the call is already gone, and `DisconnectAsync` still reports it as disconnected.
* The other server takes `POST /zooid/peer/connect/disconnect` with `DisconnectService.Disconnected`. It finds the caller from the signature and disconnects it the same way, without calling back. It takes a caller that is turned off here or outside its address lock. `ZooidSignedFilter` reads the pair key before the route runs, so the answer is signed after the connection is gone.
* **Manager** is `ManagerServerId`. `ConnectionBook.IsManager` lets an introduction from the manager go ahead without the admin, both the ask and the introduction itself.
    * The manager may also read and change this server's cache settings and connections through `ZooidManageController`, which answers only the signed caller `ConnectionBook.IsManager` names. `ManagedSettings` writes each change into a copy, and `IPluginConfigurationManager.ReplaceConfiguration` saves it as a settings page save does. The manager's own connection stays on and keeps its address lock, and a library mapping's local folders must sit inside that library's folders here. Each save writes an Activity page entry.
    * `ManagerNotifier` tells the manager through `POST /zooid/peer/manage/notice`, at start, when **Manager** changes, every two minutes until it hears, and every six hours after. A replaced manager is told it is not one. The manager records it as `SourceServer.ManagedHere`, and `ManagedController` proxies its **Manage** sidecar to the managed server.

### Alternative URLs

`AlternativeUrls` lists more addresses for a connection, each with its own **Allow private network address**. `UrlChooser` orders them for a call: the Server URL first, then the rest in order, with an address that failed in the last minute last. An address that works again takes its place in the order, so calls go back to the Server URL once it answers. `UrlFailoverHandler` sits in every `SourceServerClient` and walks that order, through the named chain each address's private setting calls for. It moves on after a failed connection, and after a timeout only for a read. `PeerCaller` walks the same order for the introduction steps and a disconnect.

### Protocol

`Services/Queue/HintProtocol` sets `ProtocolVersion` and `MinProtocolVersion`, which are both `2`. Every signed request carries them in its headers, and a Peer request also carries the plugin version in `X-Zooid-Version`. `RequireCompatibleProtocolAttribute` answers `426` when the two servers do not overlap or the caller sends no protocol. It is on every peer route but `GET /zooid/peer/capabilities`, which reports the server ID, the protocol, the sync types this server accepts, and `Link` when it offers links. `OutboundHintWorker` reads it every `HintProtocol.CapabilityRefresh` and pauses a server whose protocol does not overlap.

### API

| Controller | Route | Caller | Serves |
| :--- | :--- | :--- | :--- |
| `PeerController` | `/zooid/peer` | Signed | Capabilities, hints, completion, status, interest, lookups, vouches, media segments, stamps |
| `PeerController.Links` | `/zooid/peer` | Signed | Streams, stream checks, playback reports, link details, link images, this server's links, removals, copies |
| `ZooidCatalogController` | `/zooid/peer/catalog` | Signed | The offered libraries and a page of their items |
| `ZooidContentController` | `/zooid/peer` | Signed | Piece lists with their permits, files with ranges, subtitle files, and recent plays |
| `ZooidDepotController` | `/zooid/peer/depot` | Signed | What the pool cache holds, and pool files by File ID with the source's permit |
| `ZooidMetadataController` | `/zooid/peer` | Signed | An item's image list and each image |
| `ConnectController` | `/zooid/peer/connect` | Anyone, rate limited, for `Join` and `TicketJoin`. Signed for the rest | Joins, the steps of an introduction, and a disconnect from the other server |
| `LinkController` | `/zooid/videos`, `/zooid/audio` | This server only, with the link's secret | The address a `.strm` holds |
| `ZooidManageController` | `/zooid/peer/manage` | Signed | What this server shows its manager, the manager's saves of its cache settings and connections, and a connection's notice that this server manages it |
| `ManagedController` | `/zooid/connections/{serverid}/managed` | Administrator | Reads and saves a server this one manages, through its manage routes |
| `ConnectionsController` | `/zooid/connections` | Administrator | Join codes, joins, outgoing joins, what waits, introductions, disconnecting, blocking, and a renewed identity |
| `HintsController` | `/zooid/hints` | Administrator | The **Queue** page, the **Dashboard** connection checks, and stamp lookups |
| `ConfigurationController` | `/zooid` | Administrator, and anyone for `Translations` | Everything else the pages call |

A signed controller carries `[AllowAnonymous]`, since the signature stands in for a Jellyfin sign in. An operator route needs `[Authorize(Policy = "RequiresElevation")]`.

## Scheduled Tasks

Two visible tasks run every six hours. Each runs hidden tasks in order. Each step catches its own failure, and the failures are raised together at the end.

| Visible task | Steps |
| :--- | :--- |
| **Sync content** (`SyncContentTask`) | `UpdateSyncTablesTask`, then `SyncMissingContentTask` and `ReadHoldingsTask` when the scan succeeded, then `SyncCollectionsTask` |
| **Sync information** (`SyncInformationTask`) | Metadata, then People, each a scan then an apply when the scan succeeded, while that sync type is on |

**Sync history** (`SyncHistoryTask`) also runs every six hours, while history sync is on. **Empty recycling bin** (`EmptyRecyclingBinTask`) and **Clean temporary folder** (`CleanupTempFilesTask`) run daily. **Fill pool cache** (`FillPoolTask`) runs daily at 6:00, while this server is a holder with content sync on, and fills up to **Files per run** and **Size per run (GB)** through `PoolRunBudget`. `ReadHoldingsTask` skips while a fill runs, since the fill read the holdings at its start. Each task sets `IsHidden` from the sync types it serves, which Jellyfin reads each time it lists tasks. `POST /zooid/config/tasks/{taskkey}/run` starts a single step from a sync type's tool.

The task bases live in `Tasks/Common/`.

* `RefreshSyncTaskBase` scans the sources, builds rows, settles which server speaks for each item, prunes, and records watermarks.
* `SyncQueueTaskBase` applies every `Queued` row.
* `ScanSources` connects the sources a run reads, in rank order.
* `SyncModuleMutex` lets one task per sync type run at a time.

## Sync Types

Every sync type follows the same path. A scan task reads the sources and fills a sync table. An apply task writes each queued row to Jellyfin.

| Type | Scan | Table | Apply |
| :--- | :--- | :--- | :--- |
| Content | `UpdateSyncTablesTask` | `SyncItems` | `SyncMissingContentTask` |
| Metadata | `RefreshMetadataSyncTableTask` | `MetadataSyncItems` | `SyncMissingMetadataTask` |
| People | `RefreshPeopleSyncTableTask` | `PeopleSyncItems` | `SyncMissingPeopleTask` |

* Each table has a manager on `SyncTableManagerBase` in `Services/Database/`.
* Scans read a source through `/zooid/peer/catalog`, so a source answers only for the libraries it offers this server, as the connection's Plays as user sees them. `CatalogService` answers on the source.
* When several sources offer the same item, `RefreshSyncTaskBase.CollectAsync` lets one speak for it. Rank decides unless the task's `ContestAsync` names another.
* Content settles a file two connections offer for the same place with `UpdateSyncTablesTask.ContestAsync`, by the mapping's version rule. See [Versions](#versions).
* On a scan that lists only what was edited, `UpdateSyncTablesTask.ApplyReportedRemovalsAsync` asks each source for `GET /zooid/peer/changes`, the files that left its library, which the source keeps in `RemovedItems`.
* Metadata and people let the source with the newest stamp speak, through `ScanConflictSettler.NewestOffersAsync`, unless precedence is `Rank`. `ScanConflictSettler.SettleAsync` then keeps a value this server edited more recently.
* Content and metadata scan only what was edited between full scans, using `ScanWatermarkStore`.
* Content writes copies with `DownloadService`, links with `LinkWriter`, and deletions with `FileDeletionService` and `RecyclingBinService`.

## Content

### Library Mappings

A `LibraryMapping` joins an offered library of a connection to a library and root folder here. It takes the source library's `SourceFolders` less its `ExcludedSourceFolders`, with `SourceRootPath` the first folder taken, and `LocalRootPath` is the root here. Files match by their path under them. Each **Scan content** reads the source library's folders again and stores them on the mapping, so a folder the source adds is taken without the mapping being saved. `HintMapping` finds the mapping a hint travels through, from the same mappings the scan uses.

### Splits and Placement

* A split lists more paths in `SplitRootPaths`, after `LocalRootPath`. `LibraryMapping.LocalRoots` reads them all, the main one first.
* `MappingPaths` turns a connection's file path into its path here. It picks a path for each title folder with `PathPlacement` and the mapping's `SplitRule`, which is `Balanced` or `FillInOrder`.
* `TitlePlacementStore` remembers which path each title folder is on, so every file of a show or film joins it there. A title folder is never split.
* A title that fits no path waits as **No room** until one has room.
* When a title folder's next file will not fit its path, `PathPlacement.PickMove` picks another path of the split, and `FolderMover` moves the whole folder there. It copies, checks, then deletes. `MovedUserDataStore` holds each user's watch state until `MovedUserDataObserver` puts it back once Jellyfin lists the files where they moved to.

### Versions

* `VersionRule` is `HighestQuality`, `Smallest`, `Newest`, `Ranked`, or `KeepWhatIHave`. `VersionsPerTitle` keeps that many side by side, and `0` keeps them as they came.
* `TitleMatch` groups a film several connections offer into one title by its provider IDs, whatever its folder is called.
* `MediaQualityReader` reads each version's picture and sound from the media info the connection sends.
* `VersionChooser` decides which versions a path keeps. A held file is replaced only by one strictly better, and never within `VersionChooser.MinimumStay`, a week, of arriving.

### Piece Lists

* A `PieceList` is the SHA-256 of each 1 MiB piece of a file. `PieceList.FileId` is the file's size and a hash of its piece list, the same on every server for the same bytes.
* On the source, `PieceHasher` hashes a file the first time a connection asks `GET /zooid/peer/items/{itemid}/pieces`, one file at a time in the background. Until it is done, the answer says to ask again later.
* `PieceListStore` keeps each list by path, size, and modified time, so a file is hashed once.
* `DownloadService` downloads through `GET /zooid/peer/items/{itemid}/file`, which serves ranges and a validator, so a copy that stopped resumes. `DownloadService.CheckPiecesAsync` then hashes the copy and compares it with the source's list.

### Origins

* `SyncItems.OriginServerId` names the server a copy was first added on. `GET /zooid/peer/copies` lists this server's copies with their origins, so a peer tells them from this server's own files.
* A copy's **Came from** is its Content row: `ServerKey` names the connection it came through, and `OriginServerId` the server it was first added on. `SyncMissingContentTask` keeps its piece list, with its File ID, once the copy is in place.
* `FileDeletionService` notes each copy it deletes in `RemovedItems` with its origin.

### Converted Downloads

On the source, `ConversionWorker` keeps the queue of files its connections asked for, one job per file, format, and file time, and runs one at a time.

* `ConversionPlanner` and `AudioPlanner` turn the file's streams and the `ConversionWish` into ffmpeg arguments, or say the file fits as it is. They are pure, so every rule has a test.
* A wish works like a device profile. Each list, such as `VideoCodecs`, is what is taken, an empty one takes everything, and `VideoCodec` is what anything else is converted to. `Checked` adds that target to a list that is not empty, so a converted file always fits its own wish.
* `FfmpegRunner` is the only class that starts ffmpeg, behind `IConversionRunner`.
* A finished file must have its source's running time, and the source must not have changed meanwhile. Its piece list is made before it is offered.
* The queue lives in memory. After a restart the folder is emptied, and the connections that still wait ask again.

On the server that copies, `ConversionProfiles.WishOf` turns the settings into the `ConversionWish`. The download step in `SyncMissingContentTask.Conversion` asks for the file. While it is not ready, `ApplyWaitingException` leaves the row Queued with the reason `RowConverting`, and `ConversionWaiter` asks again and applies the row once it is ready.

Identity rests on two columns of `SyncItems`. `SourceSize` and `SourcePath` always describe the source's own file.

A third column, `Conversion`, keeps the copy's `ConversionRecord`: the size of the original it was made from and the settings. Servers compare both. It decides nothing about the row itself. `GET /zooid/peer/copies` and the link check send it along, and the server that takes the copy stores it again.

| Copy here | `ConvertedSize` | `ConvertedFrom` |
| :--- | :--- | :--- |
| The source's file as it is | 0 | 0 |
| Converted by the source for this server | The size here | The size of the original |
| Already converted on the source, and passed on | The size here | 0 |

* `FileValidationService.IsRowsFile` is the one rule that says whether a file here is the row's. A converted copy counts only at its own size, and only while the source's file is the size in `ConvertedFrom`.
* `LinkPaths.StandsInFor` and `ContentSyncTableManager.GetHoldingPath` find the converted copy that holds a title at its original's path.
* `UpdateSyncTablesTask.Conversion` keeps one row per title. An original offered in the same scan wins over every converted copy of it. A converted copy is left out while a server that holds the original is connected, and while this server holds the title in another form. When an original shows up for a passed on copy, the row moves to it and is queued under **Changed files**.
* A passed on copy keeps `ConvertedFrom` at 0, so an original always replaces it. Its original's size is only in the record.
* The pool cache deals with links only and fetches originals, so no converted copy enters it.

### Choosing a Source

`SourceDecisionEngine` is the one place that picks which server gives a file, for downloads and for streams. It is pure. Callers describe each server as a `SourceOption` and what they want as a `SourceNeed`, and get the servers back best first.

| Caller | What it compares |
| :--- | :--- |
| `SyncMissingContentTask.Conversion` | The row's server and the other servers that hold the same original or a copy of it |
| `UpdateSyncTablesTask.Conversion` | Converted copies of a title that no server offers as the original |
| `LinkAccess.ChooseAsync` | Servers that stream the original of a link |
| `LinkAccess.CompareAsync` | The same servers, with converted copies and conversion |

These rules keep an original safe:

* The engine picks where bytes come from, never which file a row follows. `SourceItemId`, `SourcePath`, `SourceSize`, and `ServerKey` always describe the original.
* A need without `Converted` leaves out every converted copy.
* A copy takes part only when its origin is the row's and its record's `OriginalSize` is the size of the original now. A download of another size than promised is thrown away.
* `ConversionAsks` keeps a file with the server that was asked to convert it. Asking adds work there, which would otherwise send the next question to another server.

### Converted Streams

When another server holds a fitting copy, `LinkConversions` opens it as a file with its own size and grant, read at the `file` route. Otherwise the source converts it. A converted file has a keyframe at least every 6 seconds, where Jellyfin cuts a video it hands on as it is, so a jump lands where the viewer asked.

On the source, `ConvertedStreams` runs one ffmpeg for each viewer who watches a converted video.

* `HardwareVideo` reads the encoder from Jellyfin's playback settings. `ConversionPlanner.Hardware.cs` plans the picture on it, with the software plan beside it. The filters are the software ones, so both make the same picture with keyframes at the same times.
* A stream starts again in software when the hardware fails before any of the picture was sent. After that the stream ends, since a player's header fits only the encoder it came from. A download always tries software next.
* `ConversionPlanner.PlanStream` says whether the picture needs encoding, and describes each track that comes out.
* Each track is cut into segments of 3 seconds in a folder of its own, with a keyframe at each start. A segment file exists only once it is complete.
* A request for a segment that is not coming soon stops ffmpeg and starts it at that segment. The header and first segment are kept, since every reader opens with them.

On the linking server, a converted stream is a second media source of the item for one user, and nothing about the link or its row changes.

* `LinkPlaybackFilter` asks the source when a player asks for playback, through `LinkConversions`, and names the converted source in that request and in the stream's own. The answer a player gets carries the version's own ID, and leaves out the streams of other users, which Jellyfin lists beside it.
* The answer also lists the original's image subtitles as ones that need a new stream. A player that picks one asks again, and the filter leaves the original to play.
* `LinkConvertedSource` hands Jellyfin that source. It allows only transcoding, which copies the video for a player that takes its codec.
* `LinkController` serves a DASH list and the segments to this server alone, with the link's secret and the user's permission checked at each read. It is DASH because ffmpeg starts a DASH stream at the segment it jumps to, where it skips to the next keyframe in an HLS one.

### Deleted Here by Hand

* `HandDeletionObserver` records a copied file a user deleted here by hand in `HandDeletionStore`. A whole title folder that is gone is recorded as the title, so a re-encode of it stays away too.
* `WrittenFiles` holds the files Zooid wrote or deleted itself, so its own deletions never count as a user's.
* `UpdateSyncTablesTask` keeps such a file out as an `Ignored` row, whatever version a connection offers, until a user queues it again.

## Live Changes

A change travels as a hint that names the object, never the value. The receiver pulls the value itself.

1. **Observe.** `Services/Queue/LocalChangeObserver` listens to Jellyfin's library events. It queues each one and works through them on its own, so a library scan never waits on Zooid's database. It stays quiet for a write Zooid made itself, a file it downloaded, a metadata fill from another server, and anything no peer wants. A file rewritten in place is told by a file time later than its Content stamp. A file that leaves the library is held for `HintProtocol.RemovalHold` before it is published, so the file that replaces it after a rename goes first.
2. **Stamp.** A hand made edit is stamped at once in `ObjectVersions` with this server and the time.
3. **Gather.** The change waits until the item has gone untouched for **Send changes after**.
4. **Publish.** `LocalHintPublisher` writes one `OutboundHints` row per server that this one pushes to and that wants it. `LoopBreaker` holds a change that keeps coming back.
5. **Deliver.** `OutboundHintWorker` sends batches to `POST /zooid/peer/queue`. `HintDelivery` decides what each answer means. A `200` waits for completion, a `400` fails, a refusal pauses the server, and anything else retries with growing delays.
6. **Receive.** `PeerController.Queue` takes the sender from the signature. It checks that this server pulls from the sender, sorts each hint with `HintTriage`, and stores it in `InboundHints`. A hint for an item that has not arrived yet is parked until it does.
7. **Apply.** `InboundHintWorker` runs one lane for content and one for everything else.

    | Kind | Handler |
    | :--- | :--- |
    | Metadata, People | `ItemHintHandler` decides with `VersionDecider` and applies through the apply task |
    | Content | `ContentHintHandler` downloads the file through the scan and apply of **Sync content**. A file under another id in the folder of a gone file is matched to its row by `RenameMatcher` and re-keyed, so the file moves or is replaced. Every edit of a linked file writes the link again. For a file that left the source, it moves the link to another holder with `LinkRehomer`, or deletes it |

8. **Complete.** The receiver reports `POST /zooid/peer/complete`, and the sender deletes the row. `OutboundHintWorker` asks for `GET /zooid/peer/status` after `HintProtocol.CompletionGrace` and sends again any hint the receiver lost.

`QueueMaintenanceService` runs every six hours. It clears settled hints, gives errored rows fresh retries, and raises items that have failed for a day on the **Activity** page. `HintActivityLog` writes one activity entry per outcome with Stolon's `ActivitySummary`. `ActivityFeed` reads Zooid's entries back from the activity log for the **Dashboard**.

## Links

A link is a `.strm` holding an address on the linking server itself, `/zooid/videos/{linkid}?k={secret}` for a video and `/zooid/audio/{linkid}?k={secret}` for a song. The secret is an HMAC keyed by `zooid-link.key` in Jellyfin's data folder, so no credential for the source is ever written to a file.

| Step | Where |
| :--- | :--- |
| Write the `.strm`, `.nfo`, and subtitles | `LinkWriter`, `LinkFiles`, `LinkNfo` |
| Give the link the source's media info, chapter images, and trickplay | `LinkMediaInfo`, `LinkProbe` |
| Ask the source whether a user may play | `LinkPlaybackFilter`, `LinkAccess`, `POST /zooid/peer/links/check` |
| Fall back to another server that holds the file | `LinkFallback`, `LinkHealth`, `SourceDecisionEngine` with each server's `ReaderRating` and `PeerLoad` |
| Stand in from a holder's pool cache | `HoldingsBook`, `LinkAccess`, `HolderRoute`, then `LinkStreamer.OpenHolderAsync` through `GET /zooid/peer/depot/items/{fileid}/file`, with every piece checked by `PieceCheckedStream` |
| Allow the stream for a short time | `LinkGrants` |
| Serve the address in the `.strm` | `LinkController`, which accepts only this server's own requests |
| Stream the bytes | `LinkStreamer`, from the link cache or `GET /zooid/peer/items/{itemid}/stream` |
| Send a link's file for Jellyfin's **Download** | `LinkPlaybackFilter`, `LinkStreamResult`, `LinkStreamer` |
| Check the connection and enforce limits on the source | `LinkPolicy`, `LinkSessions`, and Stolon's `ThrottledReadStream` |
| Show playback on the source, with no controls | `LinkPlaybackReporter` through `POST /zooid/peer/playback`, then `LinkPlaybackSessions`, `LinkSessionController`, and `LinkSessionSweeper` |
| Keep played links locally | `LinkCache`, `LinkCacheFiller` |
| Check each link still streams | `LinkVerifier` through `POST /zooid/peer/links/describe`, during **Sync content** |
| Move a link to another holder | `LinkRehomer` |
| Hold a title as a copy | `AlwaysKeep`, `POST /zooid/sync/content/items/unkeep` |

`SyncItems.StorageMode` is `Copy`, `Link`, `Promoting` for a link becoming a copy, or `Unkeeping` for a copy going back to a link.

## Depots

A holder keeps whole titles in its pool cache for its connections. The classes live in `Services/Depots/`, and the models in `Models/Depots/`. The pool cache sits in a `zooid-pool` folder beside the link cache's folder, under the same **Cache size**. See [Depots](Depots.md).

| Step | Where |
| :--- | :--- |
| Fill the pool on a schedule, up to Files per run and Size per run | `FillPoolTask`, which runs `DepotRunner` with a `PoolRunBudget` |
| Read every connection's holdings on each **Sync content** run | `ReadHoldingsTask`, which runs `DepotRunner.RefreshHoldingsAsync` |
| Read every connection's holdings, kept when one cannot be asked | `HoldingsBook` through `POST /zooid/peer/depot/holdings`, carrying the vouches `VouchCollector` gathers |
| Gather a vouch from each source this server pulls content from, kept until 10 minutes before it runs out | `VouchCollector` through `GET /zooid/peer/vouch` on each source |
| Give a connection a signed vouch about itself, and check one | `PeerController.Vouch`, with `ConnectionVouch` |
| Name a source's titles only to its own connections | `ZooidDepotController.Holdings`, which checks each vouch with the source's signing key and calls no source |
| Turn link rows into whole titles and score them | `PoolTitles`, with plays from `POST /zooid/peer/plays` |
| Plan the spread across every known holder | `DepotPlanner`, by score and weighted rendezvous hashing, with the film and series swap limits |
| Fill one file, piece list first, then check it | `PoolFiller` through `GET /zooid/peer/items/{itemid}/pieces` and `GET /zooid/peer/items/{itemid}/file` |
| Keep the files, the index, the marker, and **Storage offline** | `PoolStore` |
| Share one budget with the link cache | `LinkCache.Pool`, `LinkCache.ReservePoolRoom`, and `LinkCache.MakeRoom`, which drops pool files before cached links |
| Count **Monthly data** | `PoolAllowance`, kept in `<Jellyfin data>/zooid/zooid-pool-data.json` |
| Sign and check the permit a holder needs | `FilePermit`, given by `ZooidContentController.Pieces` and checked by `ZooidDepotController.PoolFile` |
| Serve a pool file within the stream limits | `ZooidDepotController`, `LinkSessions`, Stolon's `ThrottledReadStream` and `MeteredReadStream` |
| Show the pool cache on the **Storage** page | `GET /zooid/cache/pool` and `GET /zooid/cache/pool/titles` in `ConfigurationController.Pool` |

* The pool's index is `index.json` in the pool's folder, and its marker is `zooid-pool.id`. `PoolStore` holds the index in memory and saves when each file was last read at most every five minutes. A pool whose marker is missing or does not match reads as **Storage offline**, so it neither fills, drops, nor serves.
* Every holder plans for every holder it knows the same way, and acts only on its own part.
* A fill waits while this server streams anything to another server, through `LinkSessions.Count`.

## Metadata Provider

Zooid is also a metadata and image provider that Jellyfin calls on a refresh, an identify, and an image search. Jellyfin builds the providers itself, so they are not registered in `PluginServiceRegistrator.cs`.

| Step | Where |
| :--- | :--- |
| Answer Jellyfin for each media type | `PeerMetadataProvider<TItem, TInfo>` and its subclasses, and `PeerImageProvider`, each in a file of its own in `Services/Providers/` |
| List the sources that can answer a lookup | `ParentDirectory` |
| Find the item on a source and read its metadata and images | `PeerMetadataSource`, through `POST /zooid/peer/lookup` and `/zooid/peer/items/{itemid}/images` |
| Keep the fill from being announced as an edit made here | `ProviderFills` |
| Read the sources' media segments into each Metadata row on a scan, and write them to the local segment table on sync | `RefreshMetadataSyncTableTask` through `POST /zooid/peer/segments` and `MediaSegmentsValue.Choose`, then `SyncMissingMetadataTask` into `MediaSegmentStore` |
| Answer the source's media segments, with the server they were first made on | `PeerSegmentReader` |
| Answer Jellyfin's **Media Segment Scan** from the kept segments | `PeerSegmentProvider`, registered with `[PluginService]` as an `IMediaSegmentProvider` |

A lookup for an item finds nothing while `EnableMetadataSync` or `MetadataSyncProvider` is off, and for a person while `EnablePeopleSync` or `PeopleSyncProvider` is off, and no server is asked.

The media segment provider answers only while `EnableMetadataSync` and `MetadataSyncSegmentProvider` are on, and never asks a source itself. It uses kept segments only when the source's file has the same size and runtime as the local one, and `PeerSegmentProvider.Plan` decides the rest with `MetadataSyncReplaceSegments` and `MetadataSyncRemoveSegments`. It runs last, as `IHasOrder` with `int.MaxValue`. When nothing is kept for an item, it gives back the segments Jellyfin holds, so nothing is deleted. `PeerSegmentReader` serves every segment a file shows, with `OriginServerId` set to the server they were first made on when Zooid copied them, and null when they were made there. `MediaSegmentsValue.Choose` takes the first server in rank order with segments, keeps the origin, or the server's ID when it is null, and passes over segments whose origin is this server, so a server never takes back its own.

## Database

`sync.db` lives in `<Jellyfin data>/zooid/`. `Services/Database/SyncDatabase` opens it in WAL mode with one write connection and up to `SyncDatabase.MaxReadConnections` readers, which is four. It opens the schema through Stolon's `DatabaseSchema.Open`. A database a later build wrote is used as it is when that build allows this reader. A corrupt file, or a later one this build cannot read, is set aside with Stolon's `DatabaseSchema.SetAside` as a `.corrupt-*` or `.newer-*` backup, and a fresh database is started. `SyncSchema.Migrate` brings a schema 3 database forward in one transaction. One from an older schema is kept as an `.older-*` backup, and a fresh one is started. The three newest backups of each kind stay.

`Services/Database/SyncSchema` creates every table and holds the version.

* `CurrentSchemaVersion` is the schema this build writes, which is `4`.
* `MinReaderVersion` is the oldest schema version whose code can still use the database, which is `2`. It rises only when a step alters or deletes something older code relies on.
* A schema step raises `CurrentSchemaVersion` and adds the step that brings the version before it forward.

| Table | Holds | Store |
| :--- | :--- | :--- |
| `SyncItems` | Content rows, with status, storage, and origin | `ContentSyncTableManager` |
| `MetadataSyncItems` | Item details, images, and media segments | `MetadataSyncTableManager` |
| `PeopleSyncItems` | People's details and images | `PeopleSyncTableManager` |
| `OutboundHints` | Hints owed to other servers | `OutboundHintStore` |
| `InboundHints` | Hints received and not yet applied | `InboundHintStore` |
| `ObjectVersions` | The current stamp of each item | `VersionStore` |
| `PendingVersions` | Stamps read but not yet applied | `VersionStore` |
| `ScanWatermarks` | Where each scan of edits left off | `ScanWatermarkStore` |
| `SyncAttention` | When each failing row first failed | `MaintenanceStore` |
| `RemovedItems` | Media that left the library in the last 30 days | `RemovedItemsStore` |
| `ScanRuns` | What each of the last 10 scans of a sync type found | `SyncStatisticsStore` |
| `LinkStreamDays` | Link streams started for each server on each of the last 30 days | `SyncStatisticsStore` |
| `SourceMediaSegments` | The media segments a source holds for each local file, with the size and runtime of the source's file | `MediaSegmentStore` |
| `TitlePlacements` | Which path of a split each title folder is on | `TitlePlacementStore` |
| `PieceLists` | The piece list of each file this server serves or holds, by path, size, and time | `PieceListStore` |
| `MovedUserData` | Each user's watch state for files whose title folder moved | `MovedUserDataStore` |
| `HandDeletions` | Files and titles a user deleted here by hand | `HandDeletionStore` |
| `HistoryChanges` | The last change to each file of each synced user, numbered in order | `HistoryStore` |
| `HistoryItems` | The state each match last agreed on for each file | `HistoryStore` |
| `HistoryProgress` | How far each match has read the changes on both sides | `HistoryStore` |

The three sync table managers extend `SyncTableManagerBase`, and every other store extends `QueueStoreBase`. Both write under the database's one write lock, and neither opens the database until it is first used. Both read and bind column values through `SqlValues`, which stores every time as UTC round trip text.

## History

History sync lives in `Services/History/` and shares nothing with the sync tables or hints. The server that matched a user does all the work, and the server that offers the user only answers.

* `HistoryOffer` answers a connection. It checks `HistoryUserIds` and `SourceServer.Syncs` on every call, and reads items through `CatalogService.ReadRule`, so only files in offered libraries are named or written.
* `HistorySync` runs a match. It reads the changes after the number in `HistoryProgress`, or everything on a full run, pairs files through `HistoryPaths`, and settles each pair through `HistoryMerge`.
* `HistoryMerge` compares both states with the one last agreed on. It gives the same answer with the sides swapped, so two servers that both match a pair settle on one state.
* Both servers need `Sync` as their `Mode`. `HistorySync` runs only connections that `Syncs` holds for, and asks each first whether it holds there too, which `TakesChanges` answers. When it does not, the match's `HistoryProgress` is cleared, so everything is compared once both do.
* A write to the other server carries the state that was read. When the file holds another state by then, nothing is written, the current state comes back, and the pair is merged again.
* `HistoryWorker` listens to `UserDataSaved`, numbers each change to a synced user in `HistoryChanges`, and syncs the matches it touches on connections set to `Sync`. For an offered user it calls, on those same connections, `POST /zooid/peer/history/changed`, which names nobody, and the other server reads what is new. `ApplyGuard` keeps its own writes from being heard as changes.
* `ManagedSettings.ConnectionsOf` leaves both user lists out of what a manager reads.

## Config Pages

Zooid is one dashboard page, `zooid.html`, that holds every tool in Stolon's tool app. The app shows a sidebar of tools, swaps each tool in place, and keeps the open tool in the address as `tool=`. Each tool is its own page in `Web/` with a script of the same name, loaded the first time it opens. Each tool's script calls `createZooidPage` in `zooid_shared.js`, which runs it through Stolon's `createConfigPage` and builds the helper bag with the `Zooid` route prefix. The tool list is `zooidTools` in the same file. A tool that can be hidden carries its `visibleWhen` rule from `TOOL_VISIBLE`. The app reads the config when it opens and each time a tool shows, and the bag hands it every config a page reads or saves, so a type turned on or off joins or leaves the sidebar without a reload. Each sync type's page has a script of the same name that calls `createSyncTypePage` in `zooid_sync_page.js`, which builds the type's table from the kit in `zooid_sync_table.js` and the type's own `zooid_sync_*.js` module. Settings load and save through Jellyfin's plugin configuration route. Each section that saves ends in Stolon's Save Bar from `createSaveBars`, which saves through Stolon's `saveConfigWith` and asks before the tool is left with unsaved edits. Thumbnails of a source's items load through `ImageProxy`, so the browser never calls a connected server.

Each tool calls these routes through `apiRequest` or a table's `endpoint`.

| Tool | Page | Calls |
| :--- | :--- | :--- |
| **Dashboard** | `zooid_dashboard.html` | `/zooid/sync/content/status`, `/zooid/sync/metadata/status`, `/zooid/sync/people/status`, `/zooid/sync/history/status`, `/zooid/hints`, `/zooid/hints/checkpeer`, `/zooid/statistics`, `/zooid/activity`, `/zooid/connections` |
| **Queue** | `zooid_queue.html` and `zooid_sync_queue.js` | `/zooid/hints`, `/zooid/hints/rows`, `/zooid/hints/run`, `/zooid/hints/unmatched`, `/zooid/hints/failed`, `/zooid/hints/failed/retry`, `/zooid/hints/outbound/{id}`, `/zooid/hints/inbound/{id}`, `/zooid/config/image` |
| **Content** | `zooid_content.html` and `zooid_sync_content.js` | `/zooid/sync/content/items`, `/zooid/sync/content/status`, `/zooid/sync/content/pendingsize`, `/zooid/sync/content/items/retry`, `/zooid/sync/content/items/ignore`, `/zooid/sync/content/items/queue`, `/zooid/sync/content/items/promote`, `/zooid/sync/content/items/marksynced`, `/zooid/sync/content/items/delete`, `/zooid/hints/version`, `/zooid/config/tasks/{taskkey}/run`, `/zooid/config/image` |
| **Metadata** | `zooid_metadata.html` and `zooid_sync_metadata.js` | `/zooid/sync/metadata/items`, `/zooid/sync/metadata/items/{id}`, `/zooid/sync/metadata/items/queue`, `/zooid/sync/metadata/items/ignore`, `/zooid/sync/metadata/status`, `/zooid/hints/version`, `/zooid/config/tasks/{taskkey}/run`, `/zooid/config/image` |
| **People** | `zooid_people.html` and `zooid_sync_people.js` | `/zooid/sync/people/items`, `/zooid/sync/people/items/{id}`, `/zooid/sync/people/items/queue`, `/zooid/sync/people/items/ignore`, `/zooid/sync/people/status`, `/zooid/hints/version`, `/zooid/config/tasks/{taskkey}/run`, `/zooid/config/image` |
| **History** | `zooid_history.html` | `/zooid/sync/history/items`, `/zooid/sync/history/status`, `/zooid/config/tasks/{taskkey}/run` |
| **Connections** | `zooid_connections.html` | `/zooid/sync/history/users/{serverid}`, `/zooid/connections`, `/zooid/connections/rows`, `/zooid/connections/codes`, `/zooid/connections/codes/{codeid}`, `/zooid/connections/join`, `/zooid/connections/outgoing/{serverid}`, `/zooid/connections/outgoing/{serverid}/retry`, `/zooid/connections/pending/{kind}/{serverid}/accept`, `/zooid/connections/pending/{kind}/{serverid}/reject`, `/zooid/connections/pending/{kind}/{serverid}/ignore`, `/zooid/connections/introduce`, `/zooid/connections/{serverid}/disconnect`, `/zooid/connections/{serverid}/block`, `/zooid/config/sourcelibraries` |
| **Storage** | `zooid_storage.html` | `/zooid/sync/content/libraries`, `/zooid/sync/content/items`, `/zooid/config/sourcelibraries/items`, `/zooid/sync/content/items/unkeep`, `/zooid/cache/links`, `/zooid/cache/links/remove`, `/zooid/cache/pool`, `/zooid/cache/pool/titles`, `/zooid/config/image` |
| **Statistics** | `zooid_statistics.html` | `/zooid/statistics`, `/zooid/cache/pool/space` |
| **Settings** | `zooid_settings.html` | `/zooid/connections`, `/zooid/cache/links`, `/zooid/cache/links/clear` |
| **Troubleshooting** | `zooid_troubleshooting.html` | `/zooid/config/tables`, `/zooid/config/tables/{table}/reset`, `/zooid/connections/identity/renew` |

The **Connections** and **Settings** pages also read Jellyfin's own `Users`, and the **Connections** page reads `Library/VirtualFolders`. Every page reads its strings from `/zooid/config/translations`.

## Testing

| Suite | Where | Run |
| :--- | :--- | :--- |
| C# unit tests | `Jellyfin.Plugin.Zooid.Tests/`, one xUnit test file per source file, in the folder that mirrors it | `dotnet test Jellyfin.Plugin.Zooid.Tests` |
| Page tests | `Jellyfin.Plugin.Zooid.Tests/js/`, `*.test.mjs` files for the page scripts, loaded through `loader.mjs` and `support.mjs` | `STOLON_ROOT=<stolon checkout> node --test 'Jellyfin.Plugin.Zooid.Tests/js/*.test.mjs'` |
| Integration | `tools/integration/`, a three server pool in Docker. `matrix.py` runs file changes across five pool shapes | `python3 tools/integration/run.py test` |
| Screenshots | `tools/screenshots/`, the real pages against a stand-in server in headless Chromium | See `tools/screenshots/README.md` |

Two tests check the code against its pages and docs.

* `Api/PageRouteTests.cs` reads every path a `Web/*.js` page names through `apiRequest` or an `endpoint`, and checks that a controller route answers it with the method the page uses.
* `Api/ApiDocsTests.cs` checks that [API](API.md) names every route the plugin answers and no other, and that every `/zooid/` path on the docs pages is lowercase.

`STOLON_ROOT` defaults to the `stolon` checkout beside this repository.

## Rules That Hold Everywhere

| Rule | What it means | Where it holds |
| :--- | :--- | :--- |
| Every call is signed | A peer route answers only an accepted connection that signed the request, and every answer but a file stream is signed back | `ZooidSignedFilter`, `RequestVerifier`, `ZooidSigningHandler`, `RequestSigner.VerifyAnswer` |
| A server ID cannot be claimed | An ID is a hash of its signing key, and a key that does not hash to the ID is refused | `ServerIds`, `PublicIdentity.IsGenuine`, `ConnectionBook.Accept` |
| No request twice | A request outside the time window or with a nonce already seen is refused | `NonceCache`, `ClockOffsets` |
| Keys stay secret | The private keys and the join state are encrypted at rest. No key between two servers is ever stored or sent | `SecretProtector` from Stolon in `IdentityStore` and `ConnectStore`, `PairKeyCache` |
| Only offered libraries | A connection reads only the libraries offered to it, as its Plays as user sees them | `CatalogService`, `LinkPolicy`, `ZooidCaller.PlaysAs` |
| No echoes | A write made because of another server is never announced back | `ApplyGuard`, `WrittenFiles`, `ProviderFills`, and `VersionDecision.Adopt`, which writes nothing when values match |
| One hop | A server announces only changes made on it. A link or `.strm` is never passed on | Writes under `ApplyGuard`, `LocalHintPublisher` with `excludePeerKey`, `UpdateSyncTablesTask.IsStrm` |
| No loops | A change cannot circle a ring of servers | `LoopBreaker`, and `LocalChangeObserver` dropping a change a later one replaced |
| Newest edit wins | With **Newest** precedence, the latest stamp wins and the server ID breaks ties | `VersionDecider`, `VersionConflictResolver`, `ScanConflictSettler` |
| Rank breaks the rest | With **Ranked** precedence, or with no stamps, the higher server wins | `RefreshSyncTaskBase` pull order |
| Versions do not trade back and forth | A held file is replaced only by one strictly better under the mapping's version rule, and never within a week of arriving | `VersionChooser` |
| A title stays together | Every file of a show or film sits on one path of a split | `PathPlacement`, `TitlePlacementStore` |
| Every copy is checked | A downloaded file must match the source's piece list, and so must a pool fill and every piece a holder sends | `DownloadService.CheckPiecesAsync`, `PoolFiller`, `PieceCheckedStream`, `PieceList` |
| The source decides who reads its files | A holder serves a pool file only to a connection that brings a permit the file's source signed for it | `FilePermit`, `ZooidDepotController` |
| Deleted here by hand stays deleted | No connection brings back a file or title a user deleted here until a user queues it again | `HandDeletionStore`, `UpdateSyncTablesTask` |
| Scans correct everything | A full scan lists every source and settles each item with the source that speaks for it, so a lost hint is settled later. A scan between full scans lists only what was edited | `RefreshSyncTaskBase.DecideRunKind`, watermarks recorded only after a clean run |
| Never remove in bulk by accident | A scan that would prune half the rows stops | `RefreshSyncTaskBase.MaxPruneFraction`, `PruneIfSafeAsync` |
| Stop calling a server that is down | Repeated failures open a breaker for that source | `CircuitBreaker` from Stolon in `SyncMissingContentTask` |
| Only reach allowed addresses | Every outbound call passes the SSRF guard and refuses redirects | `ConfigurationUtilities`, `RedirectRefusingHandler` |
