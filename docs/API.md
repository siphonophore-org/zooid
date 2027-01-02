# Zooid API

Zooid adds an HTTP API to Jellyfin, with every route under `/zooid`. Connected servers call each other through the signed routes. The dashboard pages call the administrator routes. Jellyfin itself calls the link file route when a link plays. The plugin adds no login of its own.

Requests and answers are JSON unless a route says otherwise. Property names are Pascal case, enums travel as their names, and dates are UTC in ISO 8601. The server reads property names without regard to case. A route that answers a reason in its body sends it as a JSON string.

## Authentication

Every route belongs to one of three kinds.

| Kind | Routes | Who may call |
| :--- | :--- | :--- |
| Administrator | [Connections](#connections-routes), [Hints](#hints-routes), and [Configuration](#configuration-routes) | A Jellyfin administrator, through Jellyfin's `RequiresElevation` policy |
| Signed | [Peer](#peer-routes), [Catalog](#catalog-routes), [Metadata](#metadata-routes), [Content](#content-routes), [Depot](#depot-routes), and four [Connect](#connect-routes) routes | A connection, with every request signed by its pair key |
| Open | `POST /zooid/peer/connect/join`, `POST /zooid/peer/connect/ticketjoin`, the [link file route](#link-file-routes), and `GET /zooid/config/translations` | Anyone, with the checks each route describes |

An administrator route takes an administrator's Jellyfin token. It answers `401` to a call with no token and `403` to a standard user's token.

```bash
curl -H 'Authorization: MediaBrowser Token="ADMIN_TOKEN"' http://local:8096/zooid/connections
```

A signed route is anonymous to Jellyfin. A Jellyfin token adds nothing to it. Only a request signed by an accepted connection gets through. See [Connections](Connections.md).

## Signed Requests

### Identity and Keys

Each server has an identity made of two P-256 keys, one for signing and one for key exchange.

* The server ID is the first 20 bytes of the SHA-256 of the signing public key, in lowercase base32 with no padding. It is 32 characters long.
* The fingerprint is the first 12 characters of the server ID in upper case, in three groups of four, such as `K7Q2-M4XW-Z5R3`.
* Two connected servers work out a shared secret from their exchange keys with ECDH.
* The pair key is 32 bytes from HKDF with SHA-256 over that secret. The salt is the two server IDs in ordinal order, joined with a colon. The info is `zooid/pair/requests`.
* A connection's pair key changes only when one server makes another identity, which every connection must accept again.

### Request Headers

A signed request carries these headers.

| Header | Holds |
| :--- | :--- |
| `X-Zooid-From` | The sender's server ID |
| `X-Zooid-To` | The receiver's server ID |
| `X-Zooid-Nonce` | A one time value, 16 random bytes in base64url from the plugin, at most 64 characters |
| `X-Zooid-Time` | The sender's time in Unix seconds, in the receiver's clock |
| `X-Zooid-Sig` | The signature |
| `X-Zooid-Protocol` | The protocol the sender speaks |
| `X-Zooid-Min-Protocol` | The oldest protocol the sender still speaks |

Calls to the Peer routes also carry `X-Zooid-Version`, the sender's plugin version.

### What a Signature Covers

The signature is the HMAC-SHA256 of this text under the pair key, in base64url with no padding. The lines are joined with a single line feed and the text is UTF-8.

```text
ZOOID-REQ-1
{method in upper case}
{path}
{query}
{Range header}
{body SHA-256}
{X-Zooid-From}
{X-Zooid-To}
{X-Zooid-Nonce}
{X-Zooid-Time}
```

* The path starts at the first slash and holds no query. It includes Jellyfin's base URL when one is set.
* The query drops its leading question mark, splits on `&`, sorts the pairs in ordinal order, and joins them with `&`. Values stay encoded as sent.
* The Range header is empty when the request has none.
* The body hash is the SHA-256 of the body bytes as lowercase hex. An empty body has the hash of zero bytes.
* The protocol headers and `X-Zooid-Version` are not part of the signature.

### How a Request Is Checked

A signed request is checked before the route runs, in this order.

1. A body larger than 16 MiB is refused with `413`.
2. `X-Zooid-From` must be a well formed server ID, and `X-Zooid-Nonce` must hold 1 to 64 characters.
3. `X-Zooid-To` must be this server's server ID.
4. The sender must not be blocked. See `POST /zooid/connections/{serverid}/block`.
5. The sender must be an accepted connection.
6. The connection must be turned on, except on `POST /zooid/peer/connect/disconnect`.
7. The signature must match under the pair key.
8. `X-Zooid-Time` must be within 300 seconds of this server's clock, either way. A time outside that window gets `412`.
9. The nonce must not have been used by that sender in the last 10 minutes.
10. The caller's address must be inside the connection's address lock, except on `POST /zooid/peer/connect/disconnect`. An empty lock allows any address. Each entry is a single address, a network in CIDR form, or a host name, which allows the addresses it resolves to.

Every refusal but the size and the clock answers `403` with no body, so a caller learns nothing about why. The server log holds the reason at debug level.

### Clock Answers

A `412` answer carries `X-Zooid-Time`, `X-Zooid-From`, and `X-Zooid-Sig`. It is signed as an answer with the status `412` and an empty body, so a stranger cannot push a wrong time on a server. The caller checks that signature, learns how far the other clock is from its own, signs the request again in the other server's time, and sends it once more. The caller also reads `X-Zooid-Time` on every signed answer, and keeps that as the offset when it is more than 30 seconds from the one it holds. Offsets live in memory only.

### Signed Answers

The receiver holds the whole answer before it sends it, and signs it with the same pair key. The answer carries `X-Zooid-Time`, `X-Zooid-From`, and `X-Zooid-Sig` over this text.

```text
ZOOID-ANS-1
{status code}
{body SHA-256}
{answering server ID}
{asking server ID}
{X-Zooid-Nonce of the request}
{answer time}
```

The answer names the request's nonce, so it fits one request only. The caller refuses an answer whose signature does not match. It also refuses a successful JSON answer with a body that carries no signature.

A refusal from the checks answers unsigned, except the clock answer. A route that fails with an error answers `500` unsigned, since the error is written after the signing step.

Routes that stream files answer unsigned, with ranges. These are `GET /zooid/peer/items/{itemid}/stream`, `GET /zooid/peer/links/{itemid}/images/{kind}/{index}`, `GET /zooid/peer/items/{itemid}/file`, `GET /zooid/peer/items/{itemid}/converted/{conversionid}/file`, `GET /zooid/peer/items/{itemid}/convertedstream/{streamid}/{track}/{segment}`, `GET /zooid/peer/items/{itemid}/companions/{streamindex}`, and `GET /zooid/peer/items/{itemid}/images/{imagetype}/{imageindex}`. A copy checks its file against the piece list from `GET /zooid/peer/items/{itemid}/pieces` instead.

### Protocol

The Peer routes other than `Capabilities` also check the caller's protocol after the signature. Two servers can talk when each side's protocol is at least the other's minimum. A missing `X-Zooid-Min-Protocol` counts as the caller's own protocol. A caller that sends no `X-Zooid-Protocol`, or whose protocol does not overlap, gets `426` with the reason. That answer is signed. `Capabilities` reports `ProtocolVersion` and `MinProtocolVersion`, so a caller can tell before it sends work.

### Refusals

Every signed route can answer these, beside the codes its own table lists.

| Status | Meaning |
| :--- | :--- |
| `403` | The request failed a check, or the sender is blocked, turned off, or not a connection. A turned off connection is refused on every route but `POST /zooid/peer/connect/disconnect` |
| `412` | The sender's clock is more than 300 seconds from this server's. The answer carries this server's signed time |
| `413` | The body is larger than 16 MiB |
| `426` | The two servers' protocols do not overlap. Peer routes other than `Capabilities` only |
| `500` | The route failed. The answer is unsigned |

## Connect Routes

These routes make and end a connection. A join and the last step of an introduction come before the two servers share a key, so they carry no signature headers. Their bodies carry proofs instead. The other steps of an introduction, and a disconnect, run between connections and are signed.

A join runs in these steps.

1. The admin of `local` makes a join code with `POST /zooid/connections/codes` and hands it over.
2. The admin of `source-a` pastes it into `POST /zooid/connections/join`, which calls `POST /zooid/peer/connect/join` on `local`.
3. `local` answers with its identity at once, or holds the join until its admin accepts it.

An introduction runs in these steps.

1. The admin of `local` introduces `source-a` to `source-b` with `POST /zooid/connections/introduce`.
2. `local` asks `source-a` through `POST /zooid/peer/connect/introduceask`. `source-a` signs a ticket that names `source-b`, at once or after its admin agrees.
3. When its admin agrees, `source-a` sends the ticket to `local` through `POST /zooid/peer/connect/ticket`.
4. `local` carries the ticket to `source-b` through `POST /zooid/peer/connect/introduce`.
5. `source-b` joins `source-a` with the ticket through `POST /zooid/peer/connect/ticketjoin`, at once or after its admin accepts.

A step that comes from the server this one names as its manager is agreed or accepted at once.

### POST /zooid/peer/connect/join

Answers a server that uses one of this server's join codes. `POST /zooid/connections/join` on the joining server calls it. It is open, and each address may call it and `TicketJoin` 20 times in 10 minutes together.

A join code is `zooid1.` followed by base64url JSON with the keys `i` for the server ID, `u` for the Server URL, `s` for the secret, and `e` for the expiry in Unix seconds. A code lasts 24 hours.

```json
{
  "CodeId": "Qm9vbGVhbkNvZGVJZA",
  "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
  "SigningPublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
  "ExchangePublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
  "InstallMarker": "…",
  "Name": "source-a",
  "Role": "Server",
  "Urls": ["http://source-a:8096"],
  "Proof": "…"
}
```

* `CodeId` is the first 12 bytes of the SHA-256 of the code's secret, in base64url, so the secret never travels.
* `ServerId` must be the ID of `SigningPublicKey`.
* `Proof` is the HMAC-SHA256 under the code's secret of `ZOOID-JOIN-1`, `joiner`, this server's ID, and the joiner's ID, signing key, exchange key, and install marker, one per line, in base64url.
* A joiner that calls from a loopback, LAN, or other private address may be reached at private addresses. One that calls from the internet may not.

A `200` answer holds this server's identity and its own proof. That proof covers `host`, this server's ID and keys and install marker, then the joiner's ID and keys and install marker. The joiner checks it before it keeps the connection.

```json
{
  "ServerId": "p3s5t7u2v4w6x2y3z4a5b6c7d2e3f4g5",
  "SigningPublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
  "ExchangePublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
  "InstallMarker": "…",
  "Name": "local",
  "Role": "Server",
  "Urls": ["http://local:8096"],
  "Proof": "…"
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | Connected. The body holds this server's identity |
| `202` | The join waits for this server's admin to accept. The joiner asks again every 5 minutes |
| `403` | No open code has that ID, another server used it, the ID does not belong to the key, the joiner is blocked, the proof does not match, or another key holds that server ID |
| `429` | The address called too often |

### POST /zooid/peer/connect/ticketjoin

Takes the last step of an introduction, where a server joins this one with a ticket this one signed. The introduced server calls it when its admin accepts. It is open and shares the limit of `Join`.

```json
{
  "Ticket": {
    "IssuerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
    "SigningPublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
    "ExchangePublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
    "InstallMarker": "…",
    "ForServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5",
    "IntroducerId": "p3s5t7u2v4w6x2y3z4a5b6c7d2e3f4g5",
    "ExpiresUnix": 1791043200,
    "Nonce": "…",
    "Signature": "…"
  },
  "ServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5",
  "SigningPublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
  "ExchangePublicKey": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…",
  "InstallMarker": "…",
  "Name": "source-b",
  "Role": "Server",
  "Urls": ["http://source-b:8096"],
  "Signature": "…"
}
```

* The ticket is signed with the issuer's signing key over `ZOOID-INTRO-1` and the ticket's fields in order, one per line. A ticket lasts 14 days.
* The outer `Signature` is the joiner's ECDSA signature in base64 over `ZOOID-TICKETJOIN-1`, the ticket nonce, the issuer's ID, and the joiner's ID, exchange key, and install marker, one per line.
* Each ticket works once.
* The joiner's address decides whether it may be reached at private addresses, as for `Join`.

| Status | Meaning |
| :--- | :--- |
| `200` | Connected |
| `403` | The ticket is not this server's, has expired, names another server, or was used, the joiner's signature or ID does not check out, the joiner is blocked, or another key holds that server ID |
| `429` | The address called too often |

### POST /zooid/peer/connect/introduceask

Asks this server, from a connection, to agree to meet another of that connection's connections. The introducer calls it. It is signed.

```json
{ "ForServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5", "ForName": "source-b" }
```

When the caller is this server's manager, the answer holds a signed ticket for `ForServerId` with this server's name, role, and addresses.

```json
{
  "Ticket": { "IssuerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5", "ForServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5", "…": "…" },
  "Name": "source-a",
  "Role": "Server",
  "Urls": ["http://source-a:8096"]
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | Agreed at once. The body holds the ticket |
| `202` | The ask waits for this server's admin, or `ForServerId` is malformed or already a connection |

### POST /zooid/peer/connect/ticket

Takes a ticket from a connection this server asked, and carries it to the server the ticket names. The introduced server calls it after its admin agrees. It is signed, and its body is the `IntroductionMessage` of `IntroduceAsk`.

| Status | Meaning |
| :--- | :--- |
| `200` | The server the ticket names took it |
| `403` | The caller did not sign the ticket, it does not name this server as introducer, the server it names is not a connection, the ticket does not check out, or that server refused it |
| `502` | The server the ticket names could not be reached |

### POST /zooid/peer/connect/introduce

Takes an introduction a connection carried to this server. The introducer calls it. It is signed, and its body is the `IntroductionMessage` of `IntroduceAsk`. The introduction waits on the **Connections** page. When the caller is this server's manager, this server joins the introduced server at once through `TicketJoin`.

| Status | Meaning |
| :--- | :--- |
| `200` | Kept, or accepted at once |
| `403` | The ticket does not name this server, has expired, or does not check out, the caller is not the introducer it names, or the issuer is blocked |

### POST /zooid/peer/connect/disconnect

Ends the connection with the caller, which ended it on its side. `POST /zooid/connections/{serverid}/disconnect` and `POST /zooid/connections/{serverid}/block` on the other server call it. It is signed and takes no body. The signature names the caller. This server disconnects it as a local disconnect would, deleting its sync rows, queued hints, and links, and does not call it back. It takes a caller that is turned off here or outside its address lock, since it only removes the caller. A blocked or unknown caller, a bad signature, and a replay are still refused.

| Status | Meaning |
| :--- | :--- |
| `204` | Disconnected |
| `404` | The caller is not a connection here |

## Peer Routes

A connected server's Zooid calls these routes on this one. Every route is signed and reads only what the calling connection is offered. A peer route reads a body of at most 4 MiB.

The signature says who sent a request. Requests carry no sender ID. Every route that answers about an item, a file, a link, or a copy answers only for items in a library offered to the caller that its **Plays as** user may see. The connection's own **Plays as** wins, then the plugin's. With neither set, the offered libraries alone decide. A **Plays as** user that is gone may see nothing. `GET /zooid/peer/changes` lists removed items by their path, inside the offered libraries, since a removed item has no item left to check. `POST /zooid/peer/versions` is the exception, as its section says.

### GET /zooid/peer/capabilities

Says which server this is and what it applies, so a caller can tell a missing plugin from a missing feature. `POST /zooid/hints/checkpeer` and the change queue call it. It does not check the protocol, so it answers a caller on any version.

```json
{
  "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
  "PluginVersion": "12.4.7.0",
  "ProtocolVersion": 2,
  "MinProtocolVersion": 2,
  "Accepts": ["Metadata", "People", "Content"],
  "Features": ["Link"]
}
```

`Accepts` lists the kinds this server applies, which are the sync types that are on. `Features` holds `Link` when this server allows linking for at least one connection, and `Convert` when it converts files for its connections. See [Links](Links.md) and [Converted Downloads](Content.md#converted-downloads).

| Status | Meaning |
| :--- | :--- |
| `200` | The capabilities |

### POST /zooid/peer/queue

Takes a batch of hints from a connection this server lists as Pull or Sync, and answers each with a code. The sender's change queue calls it. A hint says what was edited and where, never the value, and the receiver reads the value from the sender afterward.

```json
{
  "Items": [
    {
      "HintId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5:42",
      "OriginServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
      "Kind": "Metadata",
      "Key": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "ItemPath": "/media/Movies/Only A (2021)/Only A (2021).mp4",
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "ItemType": "Movie",
      "Name": null,
      "VersionServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
      "VersionTimestamp": "2026-10-03T19:30:47.0000000Z",
      "Recorded": true
    }
  ]
}
```

* A batch holds at most 500 hints. Each `HintId` holds at most 256 characters and starts with the sender's server ID and a colon.
* `OriginServerId` and `VersionServerId` must both be the sender, since a hint is never passed on.
* `Kind` is `Metadata`, `People`, or `Content`. `Key` is the sender's key for the object, which is the item ID for metadata and content and the person's name for people.
* `ItemPath` is what the receiver maps through its library mappings for the sender. `ItemType` is the item's Jellyfin type, or `Removed` for a file that left the library.
* `Name` is the person's name on a People hint, and null on every other kind.
* `Recorded` is `true` for an edit made by hand and `false` for a provider's work, such as a poster a scan fetched.

The answer holds one result per hint, in request order.

```json
{
  "Items": [
    { "HintId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5:42", "Code": "Queued", "Reason": null },
    { "HintId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5:43", "Code": "NotMapped", "Reason": "the path is not in a library mapped on this server" }
  ]
}
```

| Code | Meaning |
| :--- | :--- |
| `Queued` | Stored, and applied in turn |
| `NoLocalItem` | Stored and parked until the item or person arrives here, for up to six hours |
| `AlreadyCurrent` | This server already holds that version |
| `Superseded` | This server holds a later edit |
| `ModuleOff` | That sync type is off here |
| `NotMapped` | The path is not in a library mapped here for the sender |
| `Filtered` | The library mapping's filter leaves the path out |
| `Invalid` | A field is too long or missing, or the origin, version, or ID is not the sender's own |
| `FutureVersion` | The stamp is dated more than five minutes ahead of this server's clock |
| `Unsupported` | This server does not apply that kind |

A content hint is never parked. Only `Queued` and `NoLocalItem` are stored, and every other code tells the sender to stop trying that hint.

| Status | Meaning |
| :--- | :--- |
| `200` | One result per hint |
| `400` | The body has no `Items`, holds more than 500 hints, or holds a hint with no `HintId` or one longer than 256 characters |
| `409` | This server does not list the sender as Pull or Sync |
| `503` | This server already holds 10000 hints from the sender. The sender waits and sends again |

### POST /zooid/peer/complete

Takes a report of hints this server sent the caller that the caller finished. The receiver's change queue calls it. This server deletes the matching outbound rows. A declined code holds the object back from the caller for 24 hours. The declined codes are `NotMapped`, `Filtered`, `Ignored`, `ModuleOff`, `Unsupported`, and `Priority`.

```json
{
  "Items": [
    { "HintId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5:42", "VersionTimestamp": "2026-10-03T19:30:47.0000000Z", "Code": "Applied", "Reason": null }
  ]
}
```

`Code` holds an offer code from `Queue` or one of the codes an apply ends with.

| Code | Meaning |
| :--- | :--- |
| `Applied` | The change was applied |
| `Unchanged` | Nothing differed, or the file is another version of a film that arrives with the film |
| `Locked` | The item is locked here |
| `AwaitingApproval` | The row waits for approval here |
| `Ignored` | The row is Ignored here |
| `SourceGone` | The item is gone from the sender |
| `Unreadable` | The sender did not say where the file is |
| `Priority` | Another server decides about the file |
| `GaveUp` | Every attempt failed, or an admin dismissed the row here |

```json
{ "Removed": 1 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many outbound rows were deleted |
| `400` | The body has no `Items`, holds more than 500, or holds a null entry |

### GET /zooid/peer/status

Lists the hints the caller sent this server that this server still holds, and those it finished in the last day. The sender's change queue calls it for rows it sent that are not complete after ten minutes. A held hint means the receiver is working on it, and a finished one means the sender removes its row. A hint that is neither was lost, and the sender sends it again.

```json
{
  "ServerId": "p3s5t7u2v4w6x2y3z4a5b6c7d2e3f4g5",
  "Inbound": [
    {
      "Id": 7,
      "HintId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5:44",
      "OriginServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
      "Kind": "Content",
      "Key": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "ItemPath": "/media/Movies/Only A (2021)/Only A (2021).mp4",
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "ItemType": "Movie",
      "Name": null,
      "ReceivedAt": "2026-10-03T19:31:02.0000000Z",
      "Attempts": 0,
      "LastError": null,
      "Recorded": true,
      "Parked": false
    }
  ],
  "CompletedHints": [
    { "HintId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5:41", "VersionTimestamp": "2026-10-03T19:20:11.0000000Z", "Code": "Applied", "Reason": null }
  ]
}
```

The finished hints live in memory, so a restart forgets them. The sender then sends those hints again and they apply as `Unchanged`.

| Status | Meaning |
| :--- | :--- |
| `200` | The held and finished hints |

### GET /zooid/peer/interest

Says what this server wants from the caller, so the caller announces nothing else. The sender's change queue reads it about every minute.

```json
{
  "Kinds": ["Content", "Metadata", "People"],
  "Libraries": [
    { "Root": "/media/Movies", "FilterMode": "Blacklist", "Filtered": ["/media/Movies/Home Videos"], "Excluded": ["/media/Movies/4K"] }
  ],
  "Revision": "9F2C41B07A1D3E55"
}
```

* `Kinds` lists the sync types that are on here and on the caller's connection.
* `Libraries` lists each folder an enabled library mapping takes from the caller, with its filter. `FilterMode` is `AllowAll`, `Whitelist`, or `Blacklist`. `Excluded` lists the folders inside it that the mapping leaves out, and the caller announces nothing from them.
* `Revision` is the first 16 hex characters of a hash of the rest. A different revision lets every held back hint for this server go again.

A caller this server does not list as Pull or Sync gets empty lists and the revision `none`.

| Status | Meaning |
| :--- | :--- |
| `200` | What this server wants |

### GET /zooid/peer/vouch

Gives the caller a vouch that it is an accepted connection that is on here. The caller shows it to holders in [POST /zooid/peer/depot/holdings](#post-zooidpeerdepotholdings), so they name this server's titles only to this server's own connections. A vouch is only ever about the caller, so the route tells nobody which other servers this one is connected to.

```json
{ "Vouch": "1793534400.Xq3vN8…" }
```

The vouch is `{expires}.{signature}`. `expires` is a Unix time in seconds, one hour from the answer. `signature` is this server's signature, in base64url, over `zooid/vouch/1`, this server's ID, the caller's ID, and `expires`, each on its own line. The caller keeps it until 10 minutes before it runs out, then asks again. The answer is signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The vouch |
| `403` | The request was not signed by an accepted connection that is on |

### POST /zooid/peer/lookup

Finds this server's item that matches a path, a name, or provider IDs. The caller's metadata provider calls it to find the same item on both servers.

```json
{
  "Path": "/media/Movies/Only A (2021)/Only A (2021).mp4",
  "ItemType": "Movie",
  "Name": "Only A",
  "ProviderIds": { "Tmdb": "12345" },
  "SeriesProviderIds": null,
  "IndexNumber": null,
  "ParentIndexNumber": null
}
```

```json
{ "Found": true, "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "ItemType": "Movie" }
```

The answer says not found when the connection's **Plays as** user cannot see the match.

| Status | Meaning |
| :--- | :--- |
| `200` | The match, or `Found` as `false` |
| `400` | The body names no path, name, or provider IDs, `Path` is over 4096 characters, `Name` is over 512, `ItemType` is over 128, or a provider ID list holds more than 16 |

### POST /zooid/peer/segments

Reads the media segments of a batch of this server's items. The caller's media segment provider calls it. An item that is not here, is not a video or audio file, or that the **Plays as** user cannot see is answered as not found.

```json
{ "ItemIds": ["9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b"] }
```

```json
{
  "Items": [
    {
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "Found": true,
      "Size": 1482039210,
      "RunTimeTicks": 61200000000,
      "OriginServerId": null,
      "SegmentOrigins": true,
      "Segments": [
        { "Type": "Intro", "StartTicks": 0, "EndTicks": 900000000 }
      ]
    }
  ]
}
```

* `Size` and `RunTimeTicks` let the caller use the segments only for the same file.
* A segment carries `OriginServerId` when it was first made on another server. `SegmentOrigins` says each segment names its own origin.

| Status | Meaning |
| :--- | :--- |
| `200` | One entry per item, in order |
| `400` | The body has no `ItemIds`, holds more than 200, or holds one that is null or longer than 64 characters |

### POST /zooid/peer/versions

Returns the stamps this server holds for a batch of its own keys. The caller reads them during scans and hint applies to decide which edit is the later one. A key with no stamp is left out. The route answers for any key, offered or not.

```json
{ "Kind": "Metadata", "Keys": ["9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b"] }
```

```json
{
  "Items": [
    { "Kind": "Metadata", "Key": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "ServerId": "p3s5t7u2v4w6x2y3z4a5b6c7d2e3f4g5", "Timestamp": "2026-10-03T19:30:47.0000000Z" }
  ]
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | The stamps |
| `400` | The body has no `Keys`, holds more than 500, or holds a null key |

### GET /zooid/peer/items/{itemid}/stream?viewerid={id}&probe={bool}&fill={bool}&download={bool}

Streams one of this server's files to a linking server, with ranges. The linking server's link file route calls it, and `HEAD` answers the same way without the body. A `HEAD` passes the same checks, but takes no stream and counts as none. The answer is not signed.

* `viewerId` is the opaque ID the linking server gives its viewer. It is empty for the linking server's media probe.
* `probe` marks the media probe. A probe gets a byte allowance that reads media info but cannot copy the file.
* `fill` marks a download into the link cache. It counts as no stream, and at most two run at once for each connection.
* `download` marks a viewer who downloads the file, which also needs the **Plays as** user's download right.

The stream must pass this server's checks for the connection. **Allow linking** must be on, the file must be in an offered library, and the **Plays as** user must be able to see and play it. The bitrate limit and the stream limits apply too. A stream is held to the connection's speed limits.

| Status | Meaning |
| :--- | :--- |
| `200` | The file |
| `206` | The part of the file the range asked for |
| `403` | The stream is refused. The body holds the reason, such as "the source's link stream limit is reached" |
| `429` | The probe used its allowance for the file, or this server already sends the caller as many cache downloads as it may |

### POST /zooid/peer/links/check

Answers whether a viewer on the linking server may stream one of this server's files, with the same checks as the stream. The linking server calls it before it plays a link and when it looks for another server that holds the same file. The file is named by `ItemId`, or by `Path` when `ItemId` is empty.

```json
{
  "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
  "Path": null,
  "Probe": false,
  "ViewerId": "…",
  "Download": false
}
```

```json
{
  "Allowed": true,
  "Reason": null,
  "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
  "Size": 1482039210,
  "StreamsInUse": 1,
  "StreamLimit": 4,
  "DownloadAllowed": false,
  "Compatibility": false,
  "ReaderRating": "Medium",
  "Load": { "Streams": 1, "Conversions": 0, "StreamMbps": 40 },
  "FileMbps": 12,
  "ConvertsStreams": true,
  "Copy": null
}
```

* `StreamLimit` is `0` when the connection has no limit.
* `DownloadAllowed` is `true` only when a download was asked for and passed the check.
* `Compatibility` is `true` when the stream is allowed and the connection's **Compatibility mode** is **Enabled**, so the caller may stream for its clients that send no token.
* `ReaderRating` is how this server rates the caller, `None`, `Low`, `Medium`, or `High`.
* `Load` is how busy this server is, as in `GET /zooid/peer/copies`. `FileMbps` is what the file needs to play, or 0 when that is not known.
* `ConvertsStreams` is `true` when this server converts videos while they play.
* `Copy` describes a converted copy this server holds of the file named by `Path`: its `ItemId`, `Size`, `Extension`, `RunTimeTicks`, `Streams`, and the `Conversion` record. It always comes with `Allowed` as `false`, so a caller never takes it for the file itself.

| Status | Meaning |
| :--- | :--- |
| `200` | The verdict. A refusal comes back with `Allowed` as `false` and the reason |
| `400` | The body has neither a valid `ItemId` nor a `Path`, or `Path` is over 4096 characters |

### POST /zooid/peer/playback

Takes a playback report for a link from the linking server, and shows it here as a session under the connection's **Plays as** user. The linking server sends one when playback starts, as it goes, and when it stops.

```json
{
  "Event": "Progress",
  "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
  "ViewerId": "…",
  "SessionKey": "…",
  "PlaySessionId": "…",
  "PositionTicks": 12000000000,
  "IsPaused": false,
  "PlayMethod": "DirectPlay",
  "ClientType": "Jellyfin Web"
}
```

`Event` is `Start`, `Progress`, or `Stop`.

| Status | Meaning |
| :--- | :--- |
| `204` | The report was applied |
| `400` | The body is missing, or `SessionKey`, `ClientType`, or `ViewerId` is over 256 characters |
| `403` | The report was refused. The body holds the reason |

### POST /zooid/peer/links/describe

Answers for files the linking server holds links to, with whether each is still here, its size, and its media info when asked. The linking server calls it on every Content run.

```json
{ "ItemIds": ["9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b"], "Details": true }
```

```json
{
  "Items": [
    {
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "Exists": true,
      "Reason": null,
      "Size": 1482039210,
      "HasDetails": true,
      "RunTimeTicks": 61200000000,
      "Container": "mp4",
      "TotalBitrate": 8400000,
      "Streams": [],
      "Attachments": [],
      "Chapters": [ { "StartPositionTicks": 0, "Name": "Chapter 1", "HasImage": true } ],
      "Trickplay": [ { "Width": 320, "Height": 180, "TileWidth": 10, "TileHeight": 10, "ThumbnailCount": 612, "Interval": 10000, "Bandwidth": 51200 } ]
    }
  ]
}
```

* `Streams` and `Attachments` hold Jellyfin's own media stream and attachment objects. External streams are left out.
* A missing file answers `Exists` as `false` with a reason, such as "the file is no longer on the source" or "the item is a link on the source, not a file".

| Status | Meaning |
| :--- | :--- |
| `200` | One answer per item |
| `400` | The body has no `ItemIds` or holds more than 200 |
| `403` | Linking is not allowed for the caller here |

### GET /zooid/peer/links/{itemid}/images/{kind}/{index}?width={width}

Sends a chapter image or a trickplay tile this server made for a file the caller links to, since Jellyfin makes neither for a link. The linking server calls it. `kind` is `Chapter` or `Trickplay`, and `width` names the trickplay set. The answer is a JPEG and is not signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The image |
| `403` | Linking is not allowed for the caller here |
| `404` | The item or image is not here, the item is a link, or the **Plays as** user cannot see it |

### GET /zooid/peer/links

Lists this server's own links, each with the path its copy would have, so a peer matches a link by the file it stands in for. The caller's Content scan calls it. The list holds only links in libraries offered to the caller that its **Plays as** user may see.

```json
{
  "Links": [
    { "LinkPath": "/media/Movies/Only B (2022)/Only B (2022).strm", "CopiedPath": "/media/Movies/Only B (2022)/Only B (2022).mkv" }
  ]
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | The links |
| `503` | This server could not read its links |

### GET /zooid/peer/changes?since={time}

Lists the IDs of media files that left this server's library since a UTC time, since Jellyfin only answers what was added or edited. The caller's Content scan calls it. A removal is kept with the path its file had, and only those inside a library offered to the caller are listed.

```json
{
  "RemovedItemIds": ["5b2a7c9e1d3f4a6b8c0d2e4f6a8b0c1d"]
}
```

A removal is kept for 30 days. The caller's full scan finds any removal the answer does not name.

| Status | Meaning |
| :--- | :--- |
| `200` | The IDs that left the library |
| `400` | `since` is missing |

### GET /zooid/peer/copies

Lists the copies this server downloaded from other servers, each with the server ID it came from, so a peer can tell them from this server's own files. The caller's Content scan calls it. The list holds only copies in libraries offered to the caller that its **Plays as** user may see. A caller with no **Plays as** user also hears copies that left an offered library in the last day.

```json
{
  "Copies": [
    { "Path": "/media/Movies/Only C (2020)/Only C (2020).mkv", "OriginServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5", "Converted": false, "ItemId": "0f1e2d3c4b5a69788796a5b4c3d2e1f0", "Size": 8123456789 },
    { "Path": "/media/Movies/Film (2021)/Film (2021).mp4", "OriginServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5", "Converted": true, "OriginalPath": "/media/Movies/Film (2021)/Film (2021).mkv", "ItemId": "1a2b3c4d5e6f708192a3b4c5d6e7f809", "Size": 2123456789, "Conversion": { "OriginalSize": 9123456789, "Format": "HEVC/AVC, AAC/AC3, MP4/MKV, SDR/HDR10" } }
  ],
  "Load": { "Streams": 1, "Conversions": 0, "StreamMbps": 40 },
  "ReaderRating": "Medium"
}
```

`Converted` marks a converted copy, which a peer never takes for the original. `OriginalPath` is where its original would sit here, and is left out for any other file and for a copy this server took already converted.

`Conversion` says how a converted copy was made: the size of its original and the profile. It travels on with the file, and is left out when it is not known or the file changed since. `Load` is how busy this server is: the link streams it sends, the files it converts, and the Mbps it allows each viewer of the caller, where 0 is no limit. `ReaderRating` is how this server rates the caller. All of these are optional.

| Status | Meaning |
| :--- | :--- |
| `200` | The copies |
| `503` | This server could not read its copies |

## Catalog Routes

A connection reads this server's offered libraries through these routes, in place of Jellyfin's own API. They are signed and answer as the connection's **Plays as** user. They do not check the protocol.

### GET /zooid/peer/catalog/libraries

Lists the libraries offered to the calling connection. The caller reads it through `POST /zooid/config/sourcelibraries` to set up library mappings. The answer is Jellyfin's own list of `VirtualFolderInfo` objects, with the folders on this server.

```json
[
  { "Name": "Movies", "ItemId": "f137a2dd21bbc1b99aa5c0f6bf02a805", "CollectionType": "movies", "Locations": ["/media/Movies"] }
]
```

| Status | Meaning |
| :--- | :--- |
| `200` | The offered libraries |

### POST /zooid/peer/catalog/items

Reads one page of items from the libraries offered to the calling connection. The caller reads its lists of items through it, in place of Jellyfin's item API. The answer is in the shape of Jellyfin's own item query, `Items`, `TotalRecordCount`, and `StartIndex`.

```json
{
  "ParentId": "f137a2dd21bbc1b99aa5c0f6bf02a805",
  "Ids": [],
  "Paths": [],
  "IncludeItemTypes": ["Movie"],
  "Recursive": true,
  "Fields": ["Path", "ProviderIds"],
  "StartIndex": 0,
  "Limit": 500,
  "SortBy": ["SortName"],
  "Descending": false,
  "SearchTerm": null,
  "MinDateLastSaved": null,
  "PersonName": null,
  "EnableImages": false
}
```

* `Limit` is clamped to 1 through 500. `Ids` and `Paths` read at most 500 each.
* A `ParentId` outside the offered libraries answers an empty page. A collection or playlist as `ParentId` answers only its members in offered libraries.
* People, collections, and playlists belong to no library. A connection with any library offered may list them.
* `PersonName` answers that one person.

| Status | Meaning |
| :--- | :--- |
| `200` | One page of items |

## Metadata Routes

A connection reads item images through these routes, in place of Jellyfin's own image API. They are signed and answer only for items in offered libraries that the **Plays as** user can see, and for people. A connection with no library offered gets nothing.

### GET /zooid/peer/items/{itemid}/images

Lists an item's images, in the shape of Jellyfin's own image list. The caller's metadata sync, people sync, and metadata provider call it.

```json
[
  { "ImageType": "Primary", "ImageIndex": null, "ImageTag": "…", "Path": "/config/metadata/library/9c/…/poster.jpg", "BlurHash": "…", "Height": 1500, "Width": 1000, "Size": 284113 },
  { "ImageType": "Backdrop", "ImageIndex": 0, "ImageTag": "…", "Path": "…", "BlurHash": "…", "Height": 1080, "Width": 1920, "Size": 512870 }
]
```

`ImageIndex` is `null` for a type that holds one image, and counts from `0` for a type that holds several.

| Status | Meaning |
| :--- | :--- |
| `200` | The images |
| `404` | The item is not here or not offered to the caller |

### GET /zooid/peer/items/{itemid}/images/{imagetype}/{imageindex}

Streams one of an item's images as it is stored, with ranges. The caller and the dashboard's image proxy call it, and `HEAD` answers the same way without the body. `imageIndex` may be left out for the first image. The answer is not signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The image file |
| `206` | The part of the file the range asked for |
| `404` | The item is not offered, or has no such image stored as a local file |

## Content Routes

A connection copies files through these routes, in place of Jellyfin's own download API, and a holder reads how often items were played. They are signed and serve only items in offered libraries. When the connection has a **Plays as** user, that user must be able to see the item. Every route but `POST /zooid/peer/plays` also needs that user to be able to download.

### GET /zooid/peer/items/{itemid}/pieces

Serves an item's piece list, so the copy the caller downloads can be checked piece by piece. The caller's **Sync content** calls it before it copies a file or fills it into the pool cache. A linking server calls it before it reads the file from a holder. A file not hashed yet is queued for hashing.

The answer is `application/octet-stream`, the SHA-256 of each 1 MiB of the file, 32 bytes each, in order. The header `X-Zooid-File-Id` carries the File ID. The answer is signed.

The header `X-Zooid-Permit` carries a permit that lets the caller read this file from a holder's pool cache, through [GET /zooid/peer/depot/items/{fileid}](#get-zooidpeerdepotitemsfileidfilepermitpermitvieweridid). It is `{expires}.{signature}`. `expires` is a Unix time in seconds, one hour from the answer. `signature` is this server's signature, in base64url, over `zooid/permit/1`, this server's ID, the caller's ID, the File ID, and `expires`, each on its own line. The source gives a permit only with a piece list, so only to a connection that passes this route's checks. See [Depots](Depots.md#security).

| Status | Meaning |
| :--- | :--- |
| `200` | The piece list |
| `202` | The file is being hashed. Ask again later |
| `403` | The **Plays as** user may not download |
| `404` | The item is not offered, is a folder, cannot be seen, or has no file |

### GET /zooid/peer/items/{itemid}/file

Serves an item's file, with ranges, so a copy that stopped resumes where it left off. The caller's **Sync content** calls it for a copy and for a pool fill, and `HEAD` answers the same way without the body. The answer carries an `ETag` built from the file's size and last write time, so a resume of a file that was replaced starts over. The answer is not signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The file |
| `206` | The part of the file the range asked for |
| `403` | The **Plays as** user may not download |
| `404` | The item is not offered, is a folder, cannot be seen, or has no file |

### POST /zooid/peer/items/{itemid}/converted

Asks for an item's file in a format. The caller's **Sync content** calls it before it copies a file, and asks again until the file is ready. Asking keeps the file's place in line. The caller asks only a server with `Convert` among its features. The answer is signed.

```json
{
  "Containers": ["Mp4", "Mkv"],
  "Container": "Mp4",
  "VideoCodecs": ["Hevc", "Avc"],
  "VideoCodec": "Hevc",
  "Hdr": ["Sdr", "Hdr10"],
  "AudioCodecs": ["Aac", "Ac3"],
  "AudioCodec": "Aac",
  "MaxBitrateMbps": 20,
  "MaxHeight": 1080,
  "MaxChannels": 0,
  "MusicFormats": ["Aac", "Mp3"],
  "MusicFormat": "Aac",
  "MusicBitrateKbps": 256
}
```

Each list names what is taken as it is, and an empty one takes everything. The field named in the singular is what anything else is converted to.

| Field | Values |
| :--- | :--- |
| `Containers` | `Mp4`, `Mkv`, `Webm`, `Mov`, `Ts`, and `Avi` |
| `Container` | `Mp4` or `Mkv` |
| `VideoCodecs` | `Avc`, `Hevc`, `Av1`, `Vp9`, `Mpeg2`, and `Vc1` |
| `VideoCodec` | `Avc`, `Hevc`, or `Av1` |
| `Hdr` | `Sdr`, `Hdr10`, `Hlg`, and `Dv` |
| `AudioCodecs` | `Aac`, `Ac3`, `Eac3`, `Opus`, `Flac`, `Mp3`, `Dts`, and `Truehd` |
| `AudioCodec` | `Aac`, `Ac3`, `Eac3`, `Opus`, or `Flac` |
| `MaxBitrateMbps`, `MaxHeight`, `MaxChannels` | A limit, or 0 for none |
| `MusicFormats` | `Aac`, `Mp3`, `Opus`, `Flac`, `Alac`, and `Vorbis` |
| `MusicFormat` | `Aac`, `Mp3`, `Opus`, or `Flac` |
| `MusicBitrateKbps` | 64 to 512, or 0 for no limit |

```json
{ "State": "Ready", "Id": "0123456789abcdef0123456789abcdef", "Size": 1482039210, "SourceSize": 24820392100, "Extension": ".mp4", "Progress": 1 }
```

`State` is `Queued`, `Working`, `Ready`, `Failed` with a `Reason`, or `Original` when the caller takes the file as it is. `SourceSize` is the size of the file it is made from.

| Status | Meaning |
| :--- | :--- |
| `200` | How far the file is |
| `400` | The format is not one this version knows |
| `403` | The **Plays as** user may not download |
| `404` | The item is not offered, is a folder, or cannot be seen |

### GET /zooid/peer/items/{itemid}/converted/{conversionid}/file

Serves a converted file to the connection that asked for it, with ranges, and `HEAD` answers the same way without the body. The answer is not signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The file |
| `206` | The part of the file the range asked for |
| `403` | The **Plays as** user may not download |
| `404` | The item is not offered or cannot be seen, or the caller has no such converted file |

### GET /zooid/peer/items/{itemid}/converted/{conversionid}/pieces

Serves a converted file's piece list, in the form of [the original's](#get-zooidpeeritemsitemidpieces) and without a permit. The answer is signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The piece list |
| `403` | The **Plays as** user may not download |
| `404` | The item is not offered or cannot be seen, or the caller has no such converted file |

### DELETE /zooid/peer/items/{itemid}/converted/{conversionid}

Says the caller is done with a converted file. It is deleted once every connection that asked for it is done.

| Status | Meaning |
| :--- | :--- |
| `204` | The caller has no more use for the file |
| `403` | The request was not signed by a connection |

### POST /zooid/peer/items/{itemid}/convertedstream

Opens a video for one viewer in a format, to be converted while it plays. The caller asks when its user presses play on a link. `Wish` is the format, in the form [a converted download](#post-zooidpeeritemsitemidconverted) is asked for in. `ViewerId` is the opaque ID the caller streams the link with. The answer is signed.

```json
{ "Wish": { "VideoCodec": "Avc", "Hdr": "ToneMap", "AudioCodec": "Aac", "MaxBitrateMbps": 8, "MaxHeight": 1080, "MaxChannels": 6 }, "ViewerId": "0123456789abcdef0123456789abcdef" }
```

```json
{ "StreamId": "0123456789abcdef0123456789abcdef", "RunTimeTicks": 54000000000, "Streams": [{ "Type": "Video", "Index": 0, "Codec": "h264" }, { "Type": "Audio", "Index": 1, "Codec": "aac" }] }
```

`StreamId` is `null` when the caller plays the original, because it fits, cannot be converted, or this server converts as many streams as it may. `Streams` holds Jellyfin's description of each track, the video first.

| Status | Meaning |
| :--- | :--- |
| `200` | The stream, or that the original plays |
| `400` | The format is not one this version knows |
| `403` | The link may not play, with the reason |

### GET /zooid/peer/items/{itemid}/convertedstream/{streamid}/{track}/{segment}?viewerid={id}

Sends one part of a converted stream and waits while it is made. `track` counts from the video at 0. `segment` counts parts of 3 seconds from 0, and -1 is the track's header. Every read is checked and counted like a read of the link's original, under the same stream and speed limits. The answer is not signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The part, as fragmented MP4 |
| `403` | The link may not play, or the connection's stream limit is reached |
| `404` | There is no such stream for this viewer, or no such part |

### GET /zooid/peer/items/{itemid}/companions/{streamindex}

Serves an external subtitle file of an item, as it is stored beside the item's file, with ranges. The caller's **Sync content** calls it for each subtitle of a copy. `streamIndex` is the subtitle's media stream index. The answer carries an `ETag` built from the file's size and last write time. The answer is not signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The subtitle file |
| `206` | The part of the file the range asked for |
| `403` | The **Plays as** user may not download |
| `404` | The item is not offered or cannot be seen, or it has no external subtitle at that index |

### POST /zooid/peer/plays

Answers how often each named item was played in the last 30 days, as the number of this server's users who played it. A holder's **Sync content** calls it to score the titles it links. No user is named.

```json
{ "ItemIds": ["9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e"] }
```

```json
{ "Plays": { "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b": 3, "1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e": 0 } }
```

Every user of this server counts. An item is answered only when it is a file in an offered library that the **Plays as** user, when one is set, can see. Any other item is left out. The caller sends at most 2000 items in one request, and splits a longer list. The answer is signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The plays by item ID |
| `400` | The body has no `ItemIds`, or holds more than 2000 |
| `403` | The request was not signed by a connection |

## History Routes

A connection syncs the history of offered users through these routes. They are signed, and answer only an accepted connection that is on. A user is answered for only while history sync is on here and the user is offered to that connection. Every read and write is held to files in the libraries offered to it, and nothing is read or written while this server's Direction for that connection is not Sync. The answers are signed. See [History](History.md).

### GET /zooid/peer/history/users

Lists the users offered to the caller, by name. The connection editor calls it. The list is empty while history sync is off here, or while this server's Direction for the caller is not Sync.

```json
[ { "Id": "5b6c7d8e9f0a1b2c3d4e5f6a7b8c9d0e", "Name": "Ana" } ]
```

| Status | Meaning |
| :--- | :--- |
| `200` | The offered users |
| `403` | The request was not signed by a connection that is on |

### POST /zooid/peer/history/items

Reads one page of an offered user's history. With `Paths` it answers those files. With `Since` it answers what changed after that number. With neither it answers every file, from `StartIndex`. An empty `Paths` answers no files, which tells whether the user is offered and `TakesChanges`.

```json
{ "UserId": "5b6c7d8e9f0a1b2c3d4e5f6a7b8c9d0e", "Paths": null, "Since": 118, "StartIndex": 0 }
```

```json
{
  "Items": [
    {
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "Path": "/media/Movies/Film A (2024)/Film A (2024).mkv",
      "State": { "Played": true, "PlayCount": 2, "PositionTicks": 0, "LastPlayed": "2026-12-01T20:14:00Z", "Favorite": null },
      "ChangedAt": "2026-12-01T20:14:02Z"
    }
  ],
  "LastChange": 121,
  "NextStartIndex": null,
  "More": false,
  "TakesChanges": true
}
```

A page holds at most 500 files. `LastChange` is the number to send as `Since` next time. `More` says that further changes follow, and `NextStartIndex` is where the next page of a full read starts. `ChangedAt` is null when no change was seen. `Favorite` is null while this server does not sync favorites. `TakesChanges` says whether this server set the caller to Sync. While it is false, `Items` is empty and `LastChange` is 0.

| Status | Meaning |
| :--- | :--- |
| `200` | The page |
| `400` | The body is missing |
| `403` | The request was not signed by a connection that is on |
| `404` | The user is not offered to the caller |

### POST /zooid/peer/history/apply

Writes states for an offered user. Each is written only while the file still holds the `Expected` state, so a play that lands in between is never lost. `Current` is what the file holds when it holds another state, and is null otherwise. A file the caller may not reach, and every file while this server's Direction for the caller is not Sync, answers `Applied` false with no `Current`.

```json
{
  "UserId": "5b6c7d8e9f0a1b2c3d4e5f6a7b8c9d0e",
  "Items": [
    {
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "Expected": { "Played": false, "PlayCount": 0, "PositionTicks": 0, "LastPlayed": null, "Favorite": null },
      "Proposed": { "Played": true, "PlayCount": 1, "PositionTicks": 0, "LastPlayed": "2026-12-01T20:14:00Z", "Favorite": null },
      "ChangedAt": "2026-12-01T20:14:02Z"
    }
  ]
}
```

```json
[ { "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "Applied": true, "Current": null } ]
```

| Status | Meaning |
| :--- | :--- |
| `200` | One answer for each state |
| `400` | The body is missing |
| `403` | The request was not signed by a connection that is on |
| `404` | The user is not offered to the caller |

### POST /zooid/peer/history/changed

Tells this server that something changed for a user the caller offers. It takes no body and names nobody. This server then reads the changes of its matches on that connection, and does nothing while its Direction for it is not Sync.

| Status | Meaning |
| :--- | :--- |
| `204` | Heard |
| `403` | The request was not signed by a connection that is on |

## Depot Routes

A connection reads a holder's pool cache through these routes. They are signed, and answer only an accepted connection that is on. Every server calls the holdings route on each of its connections in every **Sync content** run, so a play can find a holder. See [Depots](Depots.md).

### POST /zooid/peer/depot/holdings

Answers what this server's pool cache holds from the caller and from the sources that vouch for the caller. The caller's **Sync content** calls it. A caller that cannot read it keeps what this server last answered.

```json
{
  "Vouches": [
    { "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5", "Vouch": "1793534400.Xq3vN8…" }
  ]
}
```

* `Vouches` holds one vouch from each source the caller pulls content from, as that source gave it through [GET /zooid/peer/vouch](#get-zooidpeervouch). Only the first 200 count, and the body may be at most 256 KB. The body may be left out.

A title or file is named only when its source is the caller itself, or a source whose vouch holds. A vouch holds when its source is an accepted connection that is on here, the signature checks with that source's signing key, it is about the caller, and it has not run out. A title from any other source is left out of `Titles` and `Linkable`. This server calls no source to answer. A server that links a title pulls from its source, so every title it could plan or play is named.

```json
{
  "PoolBytes": 536870912000,
  "UsedBytes": 214748364800,
  "ReaderRating": "Medium",
  "Linkable": ["k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5|/media/Movies/Film (2020)"],
  "Titles": [
    {
      "TitleId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5|/media/Movies/Film (2020)",
      "Files": [
        { "SourceServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5", "SourceItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "FileId": "1482039210-3f9a…" }
      ]
    }
  ]
}
```

* `PoolBytes` is the most the pool cache may hold, which is **Pool share (%)** of **Cache size**. `UsedBytes` is what it holds, with titles that were left out. Neither counts part files.
* `Linkable` lists the titles this server links and so can fill, as its last plan found them, from the sources above.
* `ReaderRating` is how this server rates the caller, `None`, `Low`, `Medium`, or `High`.
* `TitleId` is the source's server ID and the title folder's path on the source, joined by `|`.
* `FileId` is the File ID. It starts with the file's size, which the caller matches with its link.

The answer is signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The holdings |
| `403` | The caller is not an accepted connection that is on |
| `413` | The body is larger than 256 KB |
| `404` | This server has no pool share, its link cache is off, or no Fill pool cache run has set the pool up yet |
| `503` | The pool cache's storage is offline |

### GET /zooid/peer/depot/items/{fileid}/file?permit={permit}&viewerid={id}

Serves a pool file by its File ID, with ranges, for one viewer on the caller. The caller's link file route calls it when a holder stands in for a link, and `HEAD` answers the same way without the body. A `HEAD` opens no stream and does not count as a read. The answer carries an `ETag` built from the file's size and last write time. The answer is not signed.

* `permit` is the permit from `X-Zooid-Permit` on the source's [piece list](#get-zooidpeeritemsitemidpieces). It must be signed by the file's source, for the caller and this File ID, and must not have run out.
* `viewerId` is the opaque ID the caller gives its viewer. It counts against the stream limits.

Each read counts against the caller's **Link streams at once** here, and is held to its **Link speed (Mbps)** and **Scheduled link speed (Mbps)**. Every byte sent counts against **Monthly data (GB)**, and a stream stops once it is used up.

| Status | Meaning |
| :--- | :--- |
| `200` | The file |
| `206` | The part of the file the range asked for |
| `400` | `viewerId` is missing or over 256 characters. The body says "A viewer is required." |
| `403` | The caller is not an accepted connection that is on, or the permit does not check |
| `404` | This server has no pool share or its link cache is off, or its pool cache does not hold the file |
| `429` | The caller is at its stream limit here. The body says "the holder's stream limit is reached" |
| `503` | The pool cache is not set up yet or its storage is offline, or this server has moved all of its **Monthly data (GB)** this month |

## Manage Routes

A server's manager reads and changes its cache settings and connections through these routes. They are signed, and answer only the connection named under **Manager** on this server, while it is on. Any other connection gets `403`, with the body "This server does not name you as its manager." A call the signature check or the **Address lock** refuses gets a bare `403` with no body. The notice route answers any accepted connection. See [Managing a Server](Connections.md#managing-a-server).

### GET /zooid/peer/manage

Answers what this server shows its manager. The manager's **Manage** sidecar calls it.

```json
{
  "Name": "Depot",
  "ManagerServerId": "k7q2…",
  "Cache": {
    "LinkCacheSizing": "Fixed",
    "LinkCacheSizeGb": 4000,
    "LinkCachePercent": 50,
    "LinkCachePath": "/mnt/pool",
    "LinkCacheRetentionDays": 30,
    "LinkCachePreCacheEpisodes": 2,
    "LinkCacheRemovalOrder": "LastPlayed",
    "PoolSharePercent": 80,
    "HoldersPerTitle": 2,
    "PoolFilesPerRun": 25,
    "PoolGbPerRun": 100,
    "PoolFillSpeedMbps": 0,
    "MonthlyDataGb": 0
  },
  "Pool": { "Enabled": true, "SetUp": true, "Online": true, "UsedBytes": 1200000000000, "LimitBytes": 3200000000000, "Titles": 140, "MonthUsedBytes": 0, "MonthLimitBytes": 0 },
  "Servers": [ { "Key": "…", "Name": "", "Mode": "Pull", "IsEnabled": true, "Identity": { "ServerId": "k7q2…", "Role": "Server", "Accepted": true }, "LibraryMappings": [] } ],
  "DefaultOfferedLibraryIds": [],
  "Libraries": [ { "Id": "…", "Name": "Movies", "Locations": ["/media/movies"] } ],
  "Users": [ { "Id": "…", "Name": "Remote Playback" } ]
}
```

`Servers` holds every accepted connection, in rank order, as this server keeps them. The answer is signed.

| Status | Meaning |
| :--- | :--- |
| `200` | What this server shows its manager |
| `403` | The caller is not this server's manager, or the signature check refused it |

### POST /zooid/peer/manage/cache

Saves the manager's cache settings, with the fields of `Cache` above. The save runs the same checks and clean up as a save from **Settings**, so a pool cache turned off or moved is emptied.

| Status | Meaning |
| :--- | :--- |
| `204` | Saved |
| `400` | The body is missing |
| `403` | The caller is not this server's manager, or the signature check refused it |

### POST /zooid/peer/manage/connections/{serverid}

Saves the manager's edit of one connection, and moves it to `Rank` among the connections.

```json
{
  "Name": "",
  "IsEnabled": true,
  "Mode": "Pull",
  "SyncContent": true,
  "SyncMetadata": false,
  "SyncPeople": false,
  "ReaderRating": "Medium",
  "PlaysAsUserId": "",
  "OfferDefaultLibraries": false,
  "OfferedLibraryIds": [],
  "AllowLinking": false,
  "LinkMaxStreams": 0,
  "LinkHonorBitrateLimit": false,
  "LinkStreamSpeedMbps": 0,
  "LinkScheduledStreamSpeedMbps": 0,
  "Url": "https://media.example.com",
  "AllowPrivateNetwork": true,
  "AlternativeUrls": [],
  "AddressLock": [],
  "LibraryMappings": null,
  "Rank": 1
}
```

* `LibraryMappings` as `null` keeps the mappings the connection has. A mapping to a library this server does not have is dropped, and so is one whose local folders leave that library's folders.
* An offered library this server does not have is dropped, and a `PlaysAsUserId` this server does not have becomes the default.
* The manager's own connection stays on and keeps its **Address lock**, so an edit never shuts the manager out.

| Status | Meaning |
| :--- | :--- |
| `204` | Saved |
| `400` | The body is missing |
| `403` | The caller is not this server's manager, or the signature check refused it |
| `404` | No accepted connection here has that server ID. The body says "No such connection is here." |

### GET /zooid/peer/manage/connections/{serverid}/libraries

Lists the libraries one of this server's connections offers it, for the manager's library mappings. The answer is signed.

| Status | Meaning |
| :--- | :--- |
| `200` | The libraries, each with `Id`, `Name`, and `Locations` |
| `403` | The caller is not this server's manager, or the signature check refused it |
| `404` | No set up connection here has that server ID |
| `502` | That connection did not answer |

### POST /zooid/peer/manage/notice

Takes a connection's word on whether it names this server as its manager. The connection calls it when its plugin starts, at once when its **Manager** changes, every two minutes until the call goes through, and every six hours after. So the **Connections** page here shows a **Managed** badge. A replaced manager is told `false` the same way.

```json
{ "Manages": true }
```

| Status | Meaning |
| :--- | :--- |
| `204` | Recorded |
| `400` | The body is missing |
| `403` | The caller is not an accepted connection |

## Link File Routes

Every link this server writes holds a URL to this route on this server's own loopback address. Jellyfin reads it when a link plays, and the route streams the file from its source. It is anonymous, since Jellyfin's own callers send no token.

### GET /zooid/videos/{linkid}?k={secret}

Streams the video a link stands in for, from the source that holds it, for the user who asked to play it. `HEAD` answers the same way without the body. `linkId` is the item's ID on the source, and `k` is the secret this server derives for that link from its own key.

The route answers only this server itself.

* The caller's address and the address it reached must both be loopback addresses.
* The request must carry none of `X-Forwarded-For`, `X-Forwarded-Host`, `X-Forwarded-Proto`, `X-Real-IP`, `Forwarded`, `Via`, `X-Original-For`, `X-Original-Host`, or `X-Original-Proto`.
* `k` must match the link's secret.
* A user here must have asked to play the link, or the request must be Jellyfin's media probe.

A cached link plays from the link cache and asks nothing of the source. Otherwise the stream comes from `GET /zooid/peer/items/{itemid}/stream` on the source, or from a holder's pool cache through `GET /zooid/peer/depot/items/{fileid}/file` when the play is routed there. Another server that holds the same file stands in when the first one fails.

| Status | Meaning |
| :--- | :--- |
| `200` | The file |
| `206` | The part of the file the range asked for |
| `403` | The request did not come from this server, the secret does not match, or nobody here asked to play the link |
| `404` | No row in the Content sync table has that ID, or the row is not a link |
| `502` | The source could not be reached |
| `503` | The server the link points to is not set up or is turned off |
| Other | The status the source answered with |

### GET /zooid/videos/{linkid}/converted/{id}/main.mpd?k={secret}

Lists the parts of a converted stream for Jellyfin's ffmpeg, as a DASH manifest. `id` is the converted stream's media source. The checks are those of `GET /zooid/videos/{linkid}`, and `404` answers a stream that is not open. `HEAD` answers the same way without the body.

### GET /zooid/videos/{linkid}/converted/{id}/file?k={secret}

Streams a converted copy another server holds, with ranges, when the converted stream is such a copy. The checks are the same, and `404` answers a stream that is converted while it plays. `HEAD` answers the same way without the body.

### GET /zooid/videos/{linkid}/converted/{id}/{track}/{segment}?k={secret}

Streams one part of a converted stream from the link's source, with the same checks. It passes on the source's status, answers `502` when the source cannot be reached, and `503` when its connection is off.

### GET /zooid/audio/{linkid}?k={secret}

Streams the song a link stands in for, with the same checks and answers as `GET /zooid/videos/{linkid}`. Each route answers `404` for a link of the other kind, so a song is always read here.

## Connections Routes

The **Connections** page calls these routes. They need a Jellyfin administrator. Most actions answer `200` with a `ConnectResult`, whose `Status` and `Message` say how the action went.

```json
{ "Status": 200, "Message": "Connected to source-a." }
```

### GET /zooid/connections

Gets this server's identity, its connections, and everything waiting.

```json
{
  "ServerId": "p3s5t7u2v4w6x2y3z4a5b6c7d2e3f4g5",
  "Fingerprint": "P3S5-T7U2-V4W6",
  "Connections": [
    {
      "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
      "Fingerprint": "K7Q2-M4XW-Z5R3",
      "Name": "source-a",
      "Role": "Server",
      "Url": "http://source-a:8096",
      "Direction": "Pull",
      "Enabled": true,
      "IsManager": false,
      "ManagedHere": false,
      "LastCallerAddress": "203.0.113.7",
      "LastCalledUnix": 1790000000,
      "LastCallRefused": false
    }
  ],
  "Pending": [
    {
      "Kind": "Introduction",
      "ServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5",
      "Fingerprint": "C2D3-E4F5-G6H7",
      "Name": "source-b",
      "IntroducerName": "source-a",
      "IntroducerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
      "ArrivedUnix": 1790000000,
      "Ignored": false
    }
  ],
  "Codes": [ { "CodeId": "Qm9vbGVhbkNvZGVJZA", "ExpiresUnix": 1790086400, "AcceptOnUse": true, "Used": false } ],
  "Outgoing": [
    { "ServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5", "Fingerprint": "C2D3-E4F5-G6H7", "Url": "http://source-b:8096", "LastAnswer": "Waiting for the other server's admin to accept.", "LastAskedUnix": 1790000000, "ExpiresUnix": 1790086400 }
  ],
  "Blocked": []
}
```

* `Connections` lists accepted connections only. `Direction` is `Pull`, `Push`, or `Sync`, and `Role` is `Server` or `Depot`. `LastCallerAddress` is the address of the connection's last signed call since this server started, empty before its first, and `LastCallRefused` says whether the address lock refused it.
* `Pending` lists joins and introductions waiting here. `Kind` is `Join`, `IntroduceAsk`, or `Introduction`.
* `Codes` lists the join codes that have not expired. `Outgoing` lists joins this server started that wait on the other server. Their codes stay on the server.

| Status | Meaning |
| :--- | :--- |
| `200` | The overview |

### GET /zooid/connections/rows?skip={n}&take={n}&search={text}&filter={state}

Lists every row of the **Connections** table, one page at a time. The connections come first in rank order, then the joins and introductions that wait here, newest first, then the joins this server started, then the blocked servers. `take` defaults to 50 and is clamped to 200. `search` matches the name, address, or fingerprint. `filter` names a `State`, without regard to case, and `Waiting` also holds the rows the admin ignored. An empty `filter` or `all` lists every row. The page has the shape of a list. See [Lists and Counts](#lists-and-counts).

```json
{
  "Items": [
    { "Id": "connection:k7q2…", "State": "Connected", "ServerId": "k7q2…", "Fingerprint": "K7Q2-M4XW-Z5R3", "Name": "Den", "Role": "Server", "Url": "http://den:8096", "Direction": "Sync", "Rank": 1, "IsManager": false, "ManagedHere": false },
    { "Id": "waiting:Join:c2d3…:", "State": "Waiting", "ServerId": "c2d3…", "Fingerprint": "C2D3-E4F5-G6H7", "Name": "Attic", "PendingKind": "Join", "AtUnix": 1790000000 }
  ],
  "TotalCount": 2,
  "Page": 1,
  "PageSize": 50,
  "TotalPages": 1,
  "HasMore": false
}
```

* `State` is `Connected`, `Off`, `Waiting`, `Ignored`, `Joining`, or `Blocked`.
* `Rank` counts from 1 for a connection and is 0 for every other row.
* `PendingKind`, `IntroducerName`, and `IntroducerId` fill for a row that waits. `LastAnswer` and `ExpiresUnix` fill for a started join.

| Status | Meaning |
| :--- | :--- |
| `200` | The page of rows |

### POST /zooid/connections/codes

Makes a join code for another server to use. With `AcceptOnUse` as `false`, a join with the code waits for the admin here. An empty `Url` uses this server's first own Server URL.

```json
{ "Url": "http://local:8096", "AcceptOnUse": true }
```

```json
{ "Status": 200, "Message": "zooid1.eyJpIjoicDNzNXQ3dTJ2NHc2eDJ5M3o0YTViNmM3ZDJlM2Y0ZzUiLCJ1IjoiaHR0cDovL2xvY2FsOjgwOTYiLCJzIjoi…" }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The code in `Message`, or `Status` `400` with the reason when this server has no Server URL |

### DELETE /zooid/connections/codes/{codeid}

Withdraws an open join code.

| Status | Meaning |
| :--- | :--- |
| `204` | The code is withdrawn, or there was none |

### POST /zooid/connections/join

Joins another server with its join code. A join that waits is kept and tried again every 5 minutes until it connects or the code runs out. It calls `POST /zooid/peer/connect/join` on the server the code names. **Allow private network address** in the body lets the code's address be a loopback, LAN, or WireGuard address.

```json
{ "Code": "zooid1.…", "AllowPrivateNetwork": false }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The outcome. `Status` is `200` when connected, `202` while the other admin decides, `503` when the other server cannot be reached, and `403` with the reason when refused |

### POST /zooid/connections/outgoing/{serverid}/retry

Tries again at once a join this server started. `serverId` is the ID of the server whose code it used.

| Status | Meaning |
| :--- | :--- |
| `200` | The outcome, as for `Join` |
| `404` | No join waits on that server |

### DELETE /zooid/connections/outgoing/{serverid}

Stops a join this server started.

| Status | Meaning |
| :--- | :--- |
| `204` | Stopped |
| `404` | No join waits on that server |

### POST /zooid/connections/pending/{kind}/{serverid}/accept?introducerid={id}

Accepts a join or an introduction waiting on this server. `kind` is `Join`, `IntroduceAsk`, or `Introduction`. `introducerId` names the server that asked, for an `IntroduceAsk`.

* Accepting a `Join` adds the connection. The join finishes the next time that server asks, within 5 minutes.
* Agreeing to an `IntroduceAsk` signs a ticket and sends it to the introducer through `POST /zooid/peer/connect/ticket`.
* Accepting an `Introduction` joins the introduced server through `POST /zooid/peer/connect/ticketjoin`.

| Status | Meaning |
| :--- | :--- |
| `200` | The outcome. `Status` is `200` when done, `502` when a server it calls cannot be reached or refuses, and `400` with the reason when nothing like that waits or the introducer is not a connection |

### POST /zooid/connections/pending/{kind}/{serverid}/reject

Rejects a join or an introduction waiting on this server.

| Status | Meaning |
| :--- | :--- |
| `204` | Rejected |

### POST /zooid/connections/pending/{kind}/{serverid}/ignore?ignored={bool}

Hides a join or an introduction, or shows it again with `ignored=false`. A hidden one can still be accepted.

| Status | Meaning |
| :--- | :--- |
| `204` | Hidden or shown |

### POST /zooid/connections/introduce

Introduces one connection to another. It calls `POST /zooid/peer/connect/introduceask` on `ServerId`, and carries a ticket that comes back at once to `ToServerId`.

```json
{ "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5", "ToServerId": "c2d3e4f5g6h7j2k3m4n5p6q7r2s3t4u5" }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The outcome. `Status` is `200` with the outcome in `Message`, including when a server refused, `502` when a server cannot be reached, and `400` with the reason when either server is not a connection, both are the same, or the ticket does not check out |

### POST /zooid/connections/{serverid}/disconnect

Disconnects a connection on both servers. It first calls `POST /zooid/peer/connect/disconnect` on the other server, waiting at most 10 seconds. That call has its own limit, so a page that drops the request still ends the connection here. A server that cannot be reached, refuses, or does not answer in time is disconnected here anyway, with a warning in the server log. When the other server ends the connection during that call, the answer is still `204`. It then deletes every sync row, queued hint, and link that came from it, in both directions. Copies and pool files stay. A link is deleted only when it lies inside a library folder. A disconnected manager leaves this server with no manager.

| Status | Meaning |
| :--- | :--- |
| `204` | Disconnected |
| `404` | No connection has that server ID |

### POST /zooid/connections/{serverid}/block?blocked={bool}

Blocks a server ID, or unblocks it with `blocked=false`. Blocking saves the block first, drops anything from that server that waits here, and then disconnects it on both servers, as `Disconnect` does. A call to the other server that fails or runs out of time leaves the block in place. A blocked server is refused on every signed route, on `Join`, and on `TicketJoin`.

| Status | Meaning |
| :--- | :--- |
| `204` | Blocked or unblocked |
| `400` | The server ID is malformed |

### POST /zooid/connections/identity/renew

Replaces this server's identity with a fresh one, which gives it another server ID. Every connection must accept it again by hand.

```json
{ "Status": 200, "Message": "R4T6-Y2U3-I5O7" }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The fingerprint of the identity in `Message` |

## Managed Routes

The **Connections** page manages a connection that names this server as its manager through these routes. Each asks that server through its [manage routes](#manage-routes) and answers what it said. They require an administrator.

### GET /zooid/connections/{serverid}/managed

Answers what the managed server shows this one, as [GET /zooid/peer/manage](#get-zooidpeermanage). Its `200`, or its `403` that says it does not name this server as its manager, also sets whether its row shows **Managed**. A bare `403`, such as from its **Address lock**, is `502` here and leaves the badge.

| Status | Meaning |
| :--- | :--- |
| `200` | What it shows |
| `403` | It does not name this server as its manager. The body says "That server does not name this one as its manager." |
| `404` | No connection here that is on and set up has that server ID |
| `502` | It could not be reached, refused for another reason, or failed. The body holds the reason |

### POST /zooid/connections/{serverid}/managed/cache

Saves the managed server's cache settings, as [POST /zooid/peer/manage/cache](#post-zooidpeermanagecache).

| Status | Meaning |
| :--- | :--- |
| `204` | Saved there |
| `404` | No connection here that is on and set up has that server ID |
| `502` | It refused or failed. The body holds its reason |

### POST /zooid/connections/{serverid}/managed/connections/{peerid}

Saves an edit of one of the managed server's connections, as [POST /zooid/peer/manage/connections/{serverid}](#post-zooidpeermanageconnectionsserverid).

| Status | Meaning |
| :--- | :--- |
| `204` | Saved there |
| `404` | No connection here that is on and set up has that server ID |
| `502` | It refused or failed. The body holds its reason |

### GET /zooid/connections/{serverid}/managed/connections/{peerid}/libraries

Lists the libraries one of the managed server's connections offers it, as [GET /zooid/peer/manage/connections/{serverid}/libraries](#get-zooidpeermanageconnectionsserveridlibraries).

| Status | Meaning |
| :--- | :--- |
| `200` | The libraries |
| `404` | No connection here that is on and set up has that server ID |
| `502` | It refused or failed. The body holds its reason |

## Hints Routes

The **Queue** page and the **Dashboard** call these routes. They need a Jellyfin administrator.

### GET /zooid/hints

Returns the change queue's counts and the state of each server this one sends to. The page reads it every few seconds, beside `GET /zooid/hints/rows`.

```json
{
  "Pending": 1,
  "Unmatched": 0,
  "LastUnmatched": null,
  "OutboundCounts": { "Pending": 0, "Sent": 1, "Failed": 0 },
  "InboundCount": 0,
  "InboundFailingCount": 0,
  "Peers": [
    { "Key": "3f0c…", "Name": "source-a", "LastAttempt": "2026-10-03T19:31:18.0000000Z", "PausedUntil": null, "Reason": null, "Sends": ["Content", "Metadata", "People"] }
  ]
}
```

* `Pending` counts the changes gathering, and `Unmatched` counts local changes that matched no library mapping, with `LastUnmatched` naming the last one.
* `OutboundCounts` counts the hints owed to other servers by `Pending`, `Sent`, and `Failed`. `InboundCount` counts the hints that wait here, and `InboundFailingCount` those that failed at least once.
* `Peers` lists each server this one pushes to, with when it is paused and why, and the kinds it accepts.

| Status | Meaning |
| :--- | :--- |
| `200` | The counts and the servers |

### GET /zooid/hints/rows?skip={n}&take={n}&search={text}&filter={destination}&filter2={state}

Lists every row of the **Queue** table, one page at a time, newest activity first: the changes still gathering, the hints owed to each server, and the hints servers sent that wait here. Each of the three lists holds its newest 500. `take` defaults to 50 and is clamped to 200. `search` matches the title, the second line, or the other server's name. `filter` names a destination: `local` for the hints applied here, or a connection's entry key. A change still gathering goes to every connection, so it shows under each one. `filter2` names a `Status`, as the **State** filter picks it. An empty filter or `all` lists every row. The page has the shape of a list. See [Lists and Counts](#lists-and-counts).

```json
{
  "Items": [
    { "Id": "Outbound:12", "Lane": "Outbound", "RowId": 12, "Status": "Sent", "Kind": "Metadata", "Title": "Only A", "Subtitle": "2021", "ItemType": "Movie", "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "OriginItemId": null, "Destination": "3f0c…", "PeerKey": "3f0c…", "PeerName": "source-a", "At": "2026-10-03T19:31:18.0000000Z", "DueAt": null, "NextAttempt": "2026-10-03T19:32:00.0000000Z", "Attempts": 1, "LastError": null, "Recorded": true, "Parked": false },
    { "Id": "Inbound:4", "Lane": "Inbound", "RowId": 4, "Status": "Received", "Kind": "Content", "Title": "Only B (2022)", "OriginItemId": "1a2b…", "Destination": "local", "PeerKey": "3f0c…", "PeerName": "source-a", "At": "2026-10-03T19:30:02.0000000Z", "Attempts": 0, "Recorded": true, "Parked": false }
  ],
  "TotalCount": 2,
  "Page": 1,
  "PageSize": 50,
  "TotalPages": 1,
  "HasMore": false
}
```

* `Lane` is `Gathering`, `Outbound`, or `Inbound`. `RowId` is what `DELETE /zooid/hints/outbound/{id}` or `DELETE /zooid/hints/inbound/{id}` takes, and is null while a change gathers.
* `Status` is `Gathering`, `Pending`, `Sent`, `Received`, or `Failed`.
* `Destination` is `local`, a connection's entry key, or empty for a change still gathering. `PeerKey` and `PeerName` name the server a hint goes to, or the one a received hint came from.
* `ItemId` is the item here, and `OriginItemId` the item on the server that sent the hint. `DueAt` fills while a change gathers. `Parked` is true while a received hint waits for something it needs.

| Status | Meaning |
| :--- | :--- |
| `200` | The page of rows |

### POST /zooid/hints/run

Sends every gathered change at once, reads again what each server accepts, delivers, and applies what waits here, without waiting for the workers.

| Status | Meaning |
| :--- | :--- |
| `204` | Both passes ran |

### POST /zooid/hints/checkpeer

Asks a connection whether it answers, runs Zooid, and speaks a protocol this server can talk to, for the health bar on the **Dashboard**. The **Dashboard** calls it for each enabled connection. It reads `GET /zooid/peer/capabilities` on that server.

```json
{ "ServerKey": "3f0c…" }
```

```json
{ "Reachable": true, "HasPlugin": true, "Compatible": true }
```

* `Reachable` is false when the entry is not connected, its address is refused, or the server does not answer.
* `HasPlugin` is false when the server answers without Zooid's routes, or its Zooid refuses the call.
* `Compatible` is true when the server runs Zooid and its protocol overlaps this server's. See [Versioning](Versioning.md).

| Status | Meaning |
| :--- | :--- |
| `200` | The answer, including when the server is not set up, refused, or could not be reached |

### GET /zooid/hints/version?kind={kind}&localitemid={id}&name={name}

Reads the stamp an object carries on this server, which names the server that last edited it and when. `localItemId` names the item for `Metadata` and `Content`, and `name` names the person for `People`.

```json
{ "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5", "ServerName": "source-a", "Timestamp": "2026-10-03T19:30:47.0000000Z", "IsThisServer": false }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The stamp |
| `204` | No edit was recorded |
| `400` | The ID or name the kind needs is missing |

### POST /zooid/hints/failed/retry

Tries every failed row again at once with its attempts cleared, delivering outbound rows and applying inbound ones. When an outbound row comes back, it also lifts every pause.

```json
{ "Retried": 3, "Outbound": 2, "Inbound": 1 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were put back, in all and each way |

### DELETE /zooid/hints/failed

Discards every failed row, outbound and inbound. The scheduled tasks still carry the changes.

```json
{ "Removed": 3, "Outbound": 2, "Inbound": 1 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were discarded, in all and each way |

### DELETE /zooid/hints/unmatched

Clears the warning about local changes that matched no library mapping.

| Status | Meaning |
| :--- | :--- |
| `204` | The warning is cleared |

### DELETE /zooid/hints/outbound/{id}

Discards one outbound row.

| Status | Meaning |
| :--- | :--- |
| `204` | Discarded |
| `404` | No such row |

### DELETE /zooid/hints/inbound/{id}

Discards one inbound row. The sender hears it as `GaveUp`.

| Status | Meaning |
| :--- | :--- |
| `204` | Discarded |
| `404` | No such row |

## Configuration Routes

The dashboard pages call these routes. They act only on this server and never change a source. Every route needs a Jellyfin administrator, except `GET /zooid/config/translations`.

### Setup

#### POST /zooid/config/sourcelibraries

Lists the libraries a connection offers this one, for **Library mappings**. It reads `GET /zooid/peer/catalog/libraries` on that server.

```json
{ "ServerKey": "3f0c…", "Mode": null }
```

```json
[ { "Id": "f137a2dd21bbc1b99aa5c0f6bf02a805", "Name": "Movies", "Locations": ["/media/Movies"] } ]
```

| Status | Meaning |
| :--- | :--- |
| `200` | The libraries |
| `400` | The connection is not set up or was refused, or the server could not be reached. The body holds the reason |

#### GET /zooid/config/sourcelibraries/items?libraryid={id}&serverkey={key}&search={text}&startindex={n}&limit={n}&collections={bool}&playlists={bool}

Lists the top level items of a source library, or the source's collections or playlists, for the **Library filter** picker. `libraryId` is not needed with `collections=true` or `playlists=true`. A missing `serverKey`, or one that names no connection, reads the first source. `limit` defaults to 50 and is clamped to 200. `skip` and `take` work as aliases for `startIndex` and `limit`.

```json
{
  "Items": [
    { "Id": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b", "Name": "Only A", "Year": 2021, "Overview": "…", "Path": "/media/Movies/Only A (2021)", "Type": "Movie" }
  ],
  "TotalCount": 1
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | One page of items |
| `400` | No library was picked, the library ID is malformed, the connection is not set up, or the items could not be read |

### Image Proxy

#### GET /zooid/config/image?itemid={id}&serverkey={key}

Streams an item's primary image from a source, since only this server can sign the request. The sync table pages call it for posters. It reads `GET /zooid/peer/items/{itemid}/images/primary` on that server. A missing `serverKey`, or one that names no connection, reads the first source. The answer is cached privately for five minutes.

| Status | Meaning |
| :--- | :--- |
| `200` | The image |
| `404` | The server is not set up or its address is not allowed, the image is missing, or the answer is not an image or is over 8 MiB |

### Lists and Counts

Each sync type has a list, a count, and a row route. A list answers a page in this shape. `take` defaults to 50 and is clamped to 200.

```json
{ "Items": [], "TotalCount": 0, "Page": 1, "PageSize": 50, "TotalPages": 0, "HasMore": false }
```

A status filter takes `Pending`, `Queued`, `Synced`, `Errored`, `Ignored`, or `Deleting`, written exactly so. Any other value lists every status.

#### GET /zooid/sync/content/items?search={text}&status={status}&pendingtype={type}&cached={bool}&storage={storage}&serverkey={key}&skip={n}&take={n}

Lists a page of Content rows for the Content tool and the **Storage** page. `pendingType` is `Download`, `Replacement`, or `Deletion`. `cached=true` lists only cached links. `storage` is `Copy` or `Link`, and is left out for both. A `serverKey` that names no connection lists nothing.

```json
{
  "Id": 7,
  "SourceItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
  "SourceLibraryId": "f137a2dd21bbc1b99aa5c0f6bf02a805",
  "SourceLibraryName": "Movies",
  "LocalLibraryId": "a24c5e8f0b1d4c3e9f7a6b5c4d3e2f1a",
  "LocalLibraryName": "Movies",
  "SourcePath": "/media/Movies/Only A (2021)/Only A (2021).mp4",
  "LocalPath": "/data/Movies/Only A (2021)/Only A (2021).mp4",
  "LocalItemId": "1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e",
  "SourceSize": 1482039210,
  "SourceSizeFormatted": "1.4 GB",
  "ConvertedSize": null,
  "ConvertedSizeFormatted": null,
  "ConversionFormat": null,
  "SourceCreateDate": "2026-09-30T10:00:00.0000000Z",
  "Status": "Synced",
  "PendingType": null,
  "StatusDate": "2026-10-01T03:00:00.0000000Z",
  "LastSyncTime": "2026-10-01T03:00:00.0000000Z",
  "ErrorMessage": null,
  "RetryCount": 0,
  "SourceServerUrl": "http://source-a:8096",
  "SourceServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
  "ServerKey": "3f0c…",
  "ServerName": "source-a",
  "CompanionFiles": null,
  "StorageMode": "Copy",
  "Cached": false,
  "CachedLastPlayedAt": null,
  "Kept": null
}
```

`StorageMode` is `Copy`, `Link`, `Promoting`, or `Unkeeping`. `Kept` names why a copy in a Link library is permanent, `Pick`, `Hand`, or `Own`. `ConversionFormat` is the profile a converted copy was made with, such as `HEVC/AVC, AAC/AC3, MP4/MKV, SDR/HDR10, 1080p`. What the rest becomes comes first in each list, and `ANY` stands for a list with nothing picked.

| Status | Meaning |
| :--- | :--- |
| `200` | One page of rows |

#### GET /zooid/sync/content/status

Counts the Content rows in each status.

```json
{
  "Pending": 2,
  "Queued": 0,
  "Synced": 118,
  "Errored": 1,
  "Ignored": 0,
  "PendingDownload": 1,
  "PendingReplacement": 1,
  "PendingDeletion": 0,
  "Deleting": 0,
  "Total": 121
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | The counts |

#### GET /zooid/sync/metadata/items?search={text}&status={status}&sourcelibraryid={id}&skip={n}&take={n}

Lists a page of Metadata rows for the Metadata tool, without the large source and local values.

| Status | Meaning |
| :--- | :--- |
| `200` | One page of rows |

#### GET /zooid/sync/metadata/items/{id}

Reads one Metadata row with this server's live values and, when images sync, the source's measured image sizes. The row dialog calls it.

```json
{
  "Id": 31,
  "SourceLibraryId": "f137a2dd21bbc1b99aa5c0f6bf02a805",
  "LocalLibraryId": "a24c5e8f0b1d4c3e9f7a6b5c4d3e2f1a",
  "SourceLibraryName": "Movies",
  "LocalLibraryName": "Movies",
  "SourceItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
  "LocalItemId": "1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e",
  "ItemName": "Only A",
  "SourcePath": "/media/Movies/Only A (2021)/Only A (2021).mp4",
  "LocalPath": "/data/Movies/Only A (2021)/Only A (2021).mp4",
  "SourceMetadataValue": "{…}",
  "LocalMetadataValue": "{…}",
  "SourceImagesValue": "[…]",
  "LocalImagesValue": "[…]",
  "SourcePeopleValue": "[…]",
  "LocalPeopleValue": "[…]",
  "SourceStudiosValue": "[…]",
  "LocalStudiosValue": "[…]",
  "HasMetadataChanges": true,
  "HasImagesChanges": false,
  "HasPeopleChanges": false,
  "HasStudiosChanges": false,
  "SourceSegmentsValue": null,
  "LocalSegmentsValue": null,
  "HasSegmentsChanges": false,
  "HasChanges": true,
  "ImagesChangesDetail": null,
  "MetadataChangesDetail": "…",
  "SourceServerUrl": "http://source-a:8096",
  "ServerKey": "3f0c…",
  "Status": "Queued",
  "StatusDate": "2026-10-03T19:31:02.0000000Z",
  "LastSyncTime": null,
  "ErrorMessage": null
}
```

The values are JSON text.

| Status | Meaning |
| :--- | :--- |
| `200` | The row |
| `404` | No row has that ID |

#### GET /zooid/sync/metadata/status

Counts the Metadata rows in each status. It carries the fields of `GET /zooid/sync/content/status` up to `Ignored`, then `Total` and `LastSyncTime`.

| Status | Meaning |
| :--- | :--- |
| `200` | The counts |

#### GET /zooid/sync/people/items?search={text}&status={status}&skip={n}&take={n}

Lists a page of People rows for the People tool.

| Status | Meaning |
| :--- | :--- |
| `200` | One page of rows |

#### GET /zooid/sync/people/items/{id}

Reads one People row with this server's live values and, when images sync, the source's measured image sizes. The row dialog calls it.

```json
{
  "Id": 5,
  "PersonName": "Person A",
  "SourcePersonId": "4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a",
  "LocalPersonId": "0a9b8c7d6e5f4a3b2c1d0e9f8a7b6c5d",
  "SourceMetadataValue": "{…}",
  "LocalMetadataValue": "{…}",
  "SourceImagesValue": "[…]",
  "LocalImagesValue": "[…]",
  "HasMetadataChanges": false,
  "HasImagesChanges": true,
  "ImagesChangesDetail": "…",
  "MetadataChangesDetail": null,
  "HasChanges": true,
  "Status": "Queued",
  "StatusDate": "2026-10-03T19:31:02.0000000Z",
  "LastSyncTime": null,
  "ErrorMessage": null,
  "SourceServerUrl": "http://source-a:8096",
  "ServerKey": "3f0c…"
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | The row |
| `404` | No row has that ID |

#### GET /zooid/sync/people/status

Counts the People rows in each status. It carries the fields of `GET /zooid/sync/content/status` up to `Ignored`, then `Total`, `LastSyncTime`, and `PersonCount`, the number of rows.

| Status | Meaning |
| :--- | :--- |
| `200` | The counts |

#### GET /zooid/sync/history/items?search={text}&status={userid}&skip={n}&take={n}

Lists a page of synced files for the History tool, the newest first. `status` is the ID of a user here, and any other value lists every matched user.

```json
{
  "Items": [
    {
      "ItemId": "9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b",
      "Name": "Film A",
      "UserName": "ana",
      "SourceUserName": "Ana",
      "ServerName": "source-a",
      "Played": true,
      "PlayCount": 2,
      "PositionTicks": 0,
      "LastPlayed": "2026-12-01T20:14:00Z",
      "Favorite": null,
      "SyncedAt": "2026-12-01T20:14:05Z"
    }
  ],
  "TotalCount": 1,
  "Skip": 0,
  "Take": 50
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | One page of files |

#### GET /zooid/sync/history/status

Counts the synced files and lists the matches. `Problem` says why a match failed or waits for Sync, and is null otherwise. `Errored` counts only the failed ones. `Days` holds how many files synced on each of the last 14 days, oldest first.

```json
{
  "Synced": 412,
  "Watched": 398,
  "InProgress": 6,
  "Errored": 0,
  "LastSyncTime": "2026-12-01T18:00:09Z",
  "Matches": [ { "ServerId": "…", "ServerName": "source-a", "SourceUserName": "Ana", "UserName": "ana", "Problem": null } ],
  "Days": [ { "Updated": 3 } ]
}
```

| Status | Meaning |
| :--- | :--- |
| `200` | The counts and matches |

#### GET /zooid/sync/history/users/{serverid}

Lists the users a connection offers this server, asked from it live. The connection editor calls it.

| Status | Meaning |
| :--- | :--- |
| `200` | The offered users, with `Id` and `Name` |
| `404` | No connection has that server ID |
| `502` | That server did not answer. The body holds the reason |

### Ignoring and Queueing Rows

Content rows are named by `SourceItemIds`. Metadata and People rows are named by their row `Ids`.

```json
{ "SourceItemIds": ["9c1e0f4a2b7d4e8f9a3b5c6d7e8f9a0b"] }
```

```json
{ "Ids": [31, 32], "Status": "" }
```

#### POST /zooid/sync/content/items/ignore and POST /zooid/sync/content/items/queue

Marks the selected Content rows as Ignored, or queues them whatever status they are in.

```json
{ "Updated": 2 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were updated |
| `400` | No row was selected |
| `500` | The rows could not be saved. The body holds `Error` |

#### POST /zooid/sync/metadata/items/ignore and POST /zooid/sync/people/items/ignore

Marks the selected Metadata or People rows as Ignored.

```json
{ "Updated": 1, "Requested": 2, "Failed": [ { "Id": 32, "Reason": "…" } ] }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were updated, and which were not found |
| `400` | No row was selected |
| `500` | The rows could not be saved. The body holds `Error` |

#### POST /zooid/sync/metadata/items/queue and POST /zooid/sync/people/items/queue

Queues the selected Metadata or People rows, and resets each row's retry count. With no `Ids` and a `Status`, it queues every row in that status, which is how a retry reaches every errored row. The status is read without regard to case here. That answer has no `Failed` entries.

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were updated, and which were not found |
| `400` | No row was selected, or `Status` is not a status |
| `500` | The rows could not be saved. The body holds `Error` |

### Content

#### GET /zooid/sync/content/pendingsize

Sums the bytes waiting to sync, which is downloads plus replacements plus queued, less deletions.

```json
{ "TotalPendingBytes": 1482039210 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The total |

#### GET /zooid/sync/content/converters

Asks every **Pull** and **Sync** connection whether it converts files. The **Settings** page calls it. A connection that does not answer within 10 seconds has `Reachable` at `false`.

```json
[{ "Name": "Basement", "Reachable": true, "Converts": true }]
```

| Status | Meaning |
| :--- | :--- |
| `200` | One entry per connection |

#### POST /zooid/sync/content/items/retry

Queues every Errored Content row again. It takes no body. Each row gets its full retry allowance back.

```json
{ "Updated": 1, "Requested": 1, "Failed": [] }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were queued |
| `500` | The rows could not be saved. The body holds `Error` |

#### POST /zooid/sync/content/items/marksynced

Marks the selected Content rows as Synced after it checks each local file exists, to settle rows stuck in Queued or Errored.

```json
{ "Synced": 1, "NotFound": 0 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were marked, and how many had no row or no file |
| `400` | No row was selected |

#### POST /zooid/sync/content/items/delete

Deletes the selected rows' files from this server only, and keeps each handled row as Ignored so the next scan does not download it again. A file outside every library folder, or behind a symlinked folder, is skipped. With **Enable recycling bin** on, files move there.

```json
{ "Deleted": 1, "Failed": 0, "Skipped": 0 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many files were deleted, failed, and skipped |
| `400` | No row was selected |

#### POST /zooid/sync/content/items/promote

Turns the selected links into permanent copies kept by hand. Rows that are not links, or that are Ignored or being deleted, are skipped. A link whose whole file is in the link cache moves into place on a **Sync content** run that starts at once, and the others download on the next run.

```json
{ "Promoted": 2, "FromCache": 1, "Skipped": 0 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many links will be copied, how many of those come from the cache, and how many rows were skipped |
| `400` | No row was selected |

#### GET /zooid/sync/content/libraries?serverkey={key}

Counts what each library mapping of one server holds here, for the **Storage** page. A missing or unknown `serverKey` answers an empty list.

```json
[
  { "SourceLibraryId": "f137a2dd21bbc1b99aa5c0f6bf02a805", "LocalLibraryId": "a24c5e8f0b1d4c3e9f7a6b5c4d3e2f1a", "Copies": 118, "Links": 40, "CachedLinks": 3, "Queued": 0, "Pending": 2, "Errored": 1, "CopyBytes": 902341234567 }
]
```

| Status | Meaning |
| :--- | :--- |
| `200` | One entry for each pair of libraries that has rows |

#### POST /zooid/sync/content/items/unkeep

Queues permanent copies in Link libraries to **Turn back into links**. The next **Sync content** run does it after it checks the source still has each file, and a run starts at once.

```json
{ "Ids": [7, 8] }
```

```json
{ "Queued": 1, "Skipped": [ { "Id": 8, "Reason": "…" } ] }
```

A row is skipped when it is gone, is not a Synced copy, is not in a Link library, is still covered by an **Always keep** pick, cannot be a link, or has no file.

| Status | Meaning |
| :--- | :--- |
| `200` | How many rows were queued, and why any were skipped |
| `400` | No row was selected |

#### GET /zooid/cache/links

Reports what the link cache holds.

```json
{
  "Enabled": true,
  "Sizing": "…",
  "Location": "…",
  "Files": 3,
  "UsedBytes": 4294967296,
  "UsedFormatted": "4 GB",
  "LimitBytes": 107374182400,
  "LimitFormatted": "100 GB",
  "Waiting": 0
}
```

`Waiting` counts the files that wait to be cached.

| Status | Meaning |
| :--- | :--- |
| `200` | The cache's state |

#### POST /zooid/cache/links/clear

Empties the link cache. Links keep playing from their sources.

| Status | Meaning |
| :--- | :--- |
| `204` | The cache is empty |

#### POST /zooid/cache/links/remove

Drops the named files from the link cache. `SourceItemIds` holds link IDs. Their links keep playing from their sources.

```json
{ "Removed": 1 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | How many files were dropped |
| `400` | No file was selected |

#### GET /zooid/cache/pool

Reports the pool cache's state for the **Storage** page.

```json
{
  "Enabled": true,
  "SetUp": true,
  "Online": true,
  "UsedBytes": 214748364800,
  "LimitBytes": 536870912000,
  "Titles": 42,
  "MonthUsedBytes": 322122547200,
  "MonthLimitBytes": 1073741824000
}
```

* `Enabled` is `true` while this server has a pool share and its link cache is on.
* `SetUp` is `true` once a **Sync content** run has set the pool cache up. It holds nothing until then.
* `Online` is `false` until the pool cache is set up, and while its storage is offline. `UsedBytes` and `Titles` are `0` then.
* `LimitBytes` is **Pool share (%)** of **Cache size**.
* `MonthUsedBytes` is what pool fills and pool serving moved this month. `MonthLimitBytes` is **Monthly data (GB)**, or `0` for no limit.

| Status | Meaning |
| :--- | :--- |
| `200` | The pool cache's state |

#### GET /zooid/cache/pool/titles?search={text}&filter={reason}&skip={n}&take={n}

Lists a page of the titles the pool cache holds, best scored first, for the **Storage** page. `search` matches the title's name. `filter` is `New`, `Watching`, or `Random`, and any other value lists every title. `take` defaults to 50 and is clamped to 200. The page has the shape of a list. See [Lists and Counts](#lists-and-counts).

```json
{
  "TitleId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5|/media/Movies/Film (2020)",
  "Name": "Film (2020)",
  "Source": "source-a",
  "Reason": "Watching",
  "Score": 0.62,
  "Bytes": 1482039210,
  "LastReadUtc": "2026-10-03T19:30:47.0000000Z"
}
```

* `Name` is the title folder's name on its source.
* `Source` names the connection the title was filled from, and is empty when that connection is gone.
* `Score` is the title's score in the last plan, from 0 to 1.
* `LastReadUtc` is when a connection last read any of its files, or `null`.

| Status | Meaning |
| :--- | :--- |
| `200` | One page of titles |

#### GET /zooid/cache/pool/space?skip={n}&take={n}

Lists the pool space of this server and of each connection that is on, for the **Space** section of the **Statistics** page. This server comes first, then the connections in rank order. A connection's space is what it last answered for its holdings, read on each **Sync content** run. `take` defaults to 50 and is clamped to 200. The page has the shape of a list. See [Lists and Counts](#lists-and-counts).

```json
{
  "ServerId": "k7q2m4xwz5r3b6n2c4d5e6f7g2h3j4k5",
  "Name": "Loft",
  "IsThisServer": false,
  "IsDepot": true,
  "HasPool": true,
  "UsedBytes": 1073741824,
  "PoolBytes": 4294967296
}
```

* `HasPool` is `false` for a server with no pool cache, or one that has not answered with one.
* `UsedBytes` and `PoolBytes` are what the pool holds and the most it may hold.

| Status | Meaning |
| :--- | :--- |
| `200` | One page of servers |

### Statistics

#### GET /zooid/statistics

Reads the last scans of each sync type that is on, the link streams of the last thirty days for each connection that may link to this one, and how each server's synced files are kept here. The **Statistics** and **Storage** pages call it.

```json
{
  "Types": [
    { "Key": "Content", "Runs": [ { "FinishedAt": "2026-10-03T03:00:00.0000000Z", "Added": 4, "Updated": 1, "Removed": 0 } ] }
  ],
  "LinkStreams": {
    "Days": ["2026-09-04", "…", "2026-10-03"],
    "Servers": [ { "Key": "3f0c…", "Name": "source-a", "Streams": [0, 2, 1] } ]
  },
  "Files": [ { "ServerKey": "3f0c…", "Name": "source-a", "Copies": 118, "Links": 40, "CachedLinks": 3 } ]
}
```

`LinkStreams` is `null` when no connection may link here. `Files` is `null` while content sync is off.

| Status | Meaning |
| :--- | :--- |
| `200` | The numbers the pages chart |

### Activity

#### GET /zooid/activity?limit={n}

Gives Zooid's newest activity log entries, newest first, for the Dashboard's recent activity. `limit` defaults to 20 and is clamped to 1 through 50.

```json
[ { "Date": "2026-10-03T19:31:20.0000000Z", "Name": "…", "Overview": "…", "Type": "…", "Severity": "Information" } ]
```

| Status | Meaning |
| :--- | :--- |
| `200` | The entries |

### Tasks, Resets, and Strings

#### POST /zooid/config/tasks/{taskkey}/run

Starts one of the plugin's scheduled tasks right away. The sync type tools call it. `taskKey` is `ZooidUpdateTables`, `ZooidDownloadContent`, `ZooidRefreshMetadataTable`, `ZooidMissingMetadata`, `ZooidRefreshPeopleTable`, `ZooidMissingPeople`, or `ZooidHistory`.

```json
{ "Message": "…" }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The task started |
| `404` | No such task |

#### GET /zooid/config/tables

Counts the rows each sync table holds, so **Troubleshooting** shows which tables a reset would empty.

```json
{ "Content": 121, "Metadata": 340, "People": 85, "History": 412 }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The row count of each table |

#### POST /zooid/config/tables/{table}/reset

Empties one sync table, or with `All` deletes the whole sync database and creates it again. `table` is `Content`, `Metadata`, `People`, `History`, or `All`, in any case. A reset never touches media, or what users watched.

```json
{ "Success": true, "Message": "…" }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The table is empty |
| `404` | No such table |
| `500` | The reset failed. The body holds `Success` as `false` and `Error` |

#### GET /zooid/config/translations?language={code}

Gives the pages their strings in a language, such as `de` or `pt-BR`, by key. Left out, it gives US English. The strings are not secret, so the route needs no sign in. The answer carries an `ETag`.

| Status | Meaning |
| :--- | :--- |
| `200` | The strings |
| `304` | The page already holds them |
