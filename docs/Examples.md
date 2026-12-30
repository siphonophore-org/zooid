# Examples

Each example below names the servers, how they connect, and what to set on each. Connect the servers first, as in [Setup](Setup.md#connect-two-servers), then set each connection as its example says.

A connection has two sides, one on each server, and each side has its own settings. In the tables, **On** is the server whose **Connections** page you open, and **Connection** is the row you select there.

!!! tip "Three settings decide most of it"
    * **Direction** on each side. **Pull** reads from the other server on a schedule, **Push** sends changes made here as they happen, and **Sync** does both. A server takes a change only from a connection it set to **Pull** or **Sync**.
    * **Offered libraries** on the side that has the files. Nothing is listed, copied, or linked until a library is offered.
    * **Storage** on the **Storage** page of the side that maps the libraries. **Copy** downloads each file. **Link** streams it from the other server.

## Parent and Child

`home` holds the library. `cabin` keeps a copy of it, and changes made at `cabin` stay there.

```text
home ──► cabin
```

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `home` | `cabin` | **Push** | Movies, Shows | |
| `cabin` | `home` | **Pull** | None | Map Movies and Shows under **Library mappings**. Leave **Storage** at **Copy** |

* A film added on `home` reaches `cabin` as soon as `home`'s library picks it up, since `home` pushes and `cabin` pulls.
* `cabin` never sends anything back, since its side is **Pull**. A metadata edit made at `cabin` stays at `cabin`.
* Set **Removed files** and **Changed files** under **Settings > Synchronization > Content > Approvals** on `cabin` to choose what happens when `home` deletes or replaces a file. See [Content](Content.md#settings).

### A Child That Streams

The same, but `cabin` has no room for copies, so it streams from `home`.

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `home` | `cabin` | **Push** | Movies, Shows | Turn on **Allow linking**. Set **Link streams at once** to what `home`'s upload can carry |
| `cabin` | `home` | **Pull** | None | Map Movies and Shows. On the **Storage** page, set each library's **Storage** to **Link** |

`cabin` writes a small `.strm` for each file and streams it from `home` when played. Set a **Cache size** under **Settings > Synchronization > Content > Link cache** on `cabin` to keep what is watched there. Each Link library caches its links while **Cache this library's links** is on, on the **Storage** page. See [Links](Links.md).

### Parent and Child With History

The same as [Parent and Child](#parent-and-child), and what each person watches shows on both servers. History needs **Sync** on both sides, so `home` turns its **Sync types** off to take nothing else.

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `home` | `cabin` | **Sync** | Movies, Shows | Under **Sync types**, turn **Content**, **Metadata**, and **People** off. Under **History**, turn on each person under **Offered users** |
| `cabin` | `home` | **Sync** | None | Map Movies and Shows. Under **History**, pick who each person is under **Matched users** |

Turn on **Enable history sync** under **Settings > Synchronization > History** on both. `home` still sends its own changes to `cabin` as they happen, since **Sync types** only decides what `home` takes. See [History](History.md).

### Metadata Only

`home` and `cabin` each hold their own files, of the same films, at the same paths. `cabin` takes only `home`'s metadata edits and people.

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `home` | `cabin` | **Push** | Movies | |
| `cabin` | `home` | **Pull** | None | Map Movies. Under **Sync types**, turn **Content** off and leave **Metadata** and **People** on |

## Two Equals

`alice` and `bob` each add films, and each wants the other's.

```text
alice ◄──► bob
```

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `alice` | `bob` | **Sync** | Movies | Map `bob`'s Movies to the local Movies |
| `bob` | `alice` | **Sync** | Movies | Map `alice`'s Movies to the local Movies |

* A film added on either server reaches the other as it is added.
* A copy is never sent back to the server it came from, so the two never trade a file back and forth. See [Servers That Sync With Each Other](Content.md#servers-that-sync-with-each-other).
* A metadata edit on either wins over the older one. Leave **Precedence** at **Newest** under **Settings > Synchronization > Metadata** and **People**. See [Several Servers](SyncTypes.md#several-servers).

## Three Equals in a Circle

`alice`, `bob`, and `carol` each add films, and each wants everyone's. Each server connects to both others, so three servers make one circle.

```text
   alice
   ▲   ▲
   │   │
   ▼   ▼
 bob ◄─► carol
```

Connect `bob` to `alice` and to `carol`, each with a join code. Then `bob` introduces `alice` to `carol`, as in [Introductions](Connections.md#introductions), so the last connection needs no code.

Set every side the same way.

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `alice` | `bob` and `carol` | **Sync** | Movies | Map each one's Movies to the local Movies. Set **Rank** to order the two |
| `bob` | `alice` and `carol` | **Sync** | Movies | The same |
| `carol` | `alice` and `bob` | **Sync** | Movies | The same |

* A film added on `alice` reaches `bob` and `carol` straight from `alice`. Neither passes it on to the other, so nothing goes round the circle twice.
* Each server reads its two sources in **Rank** order. When both hold a film at the same path, the higher ranked one supplies it, unless the other is where the film was first added.
* Several versions of a film are handled by each mapping's **Version rule** and **Versions per title**. See [Versions](Content.md#versions).

### More Than Three

With four or more servers, connect each to every other for the same result. A server connected only to its two neighbours in a ring gets a change from a server further away on its next scheduled scan, not as it happens, since a server passes on only what was made on it. See [One Hop](SyncTypes.md#several-servers).

## A Hub With Children

`hub` holds the library, and several homes stream from it. `hub` is the **Manager** of each home, so it can connect the homes to each other without a code.

```text
        hub
      ╱  │  ╲
 home1 home2 home3
```

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `hub` | each home | **Push** | Movies, Shows | Turn on **Allow linking** |
| each home | `hub` | **Pull** | None | Map Movies and Shows, and set their **Storage** to **Link**. Under **Settings > This server**, set **Manager** to `hub` |

Each home joins `hub` with a code, and nothing else. When two homes should share with each other too, introduce them from `hub`. Each accepts at once, since `hub` is its manager.

## Friends Who Stream From Each Other, Without a Depot

`alice`, `bob`, and `carol` each keep their own films and stream the others' instead of copying them.

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| each server | each other server | **Sync** | Movies | Turn on **Allow linking**. Map the other's Movies to a local library of its own, such as Friends' Movies, and set its **Storage** to **Link** |

* A linked film plays from whichever server holds it and rates the viewer's server highest. See [Choosing a Server](Links.md#choosing-a-server).
* When a friend's server is off, its films cannot play, unless another server holds the same file or the film is in this server's link cache.
* Map the friends' films to a library of their own, not the one with local films. A file each server holds itself is then never also a link.

## Friends Who Stream From Each Other, With a Depot

The same friends, plus `depot`, an always-on server with a large drive and no users. `depot` keeps whole titles from each friend ahead of time, so a film still plays when its own server is off or busy.

```text
 alice ◄──► bob ◄──► carol
    ╲        │        ╱
     ╲       │       ╱
          depot
```

Connect the friends as in the example before this one. Then connect each friend to `depot`.

**On `depot`**

* Under **Settings > This server**, set **Role** to **Depot**.
* Make a Jellyfin library for each friend's films, such as `/media/alice`, `/media/bob`, and `/media/carol`. The depot keeps its links there.
* Under **Settings > Synchronization > Content**, turn content sync on, set a **Cache size** and **Cache location** on the large drive, set **Pool share (%)** to 100, and set **Holders per title**. See [Depots](Depots.md#settings).

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| each friend | `depot` | **Push** | Movies | Turn on **Allow linking**. The **Plays as** user must be allowed to download |
| `depot` | each friend | **Pull** | None | Map the friend's Movies to that friend's library here, and set its **Storage** to **Link**. Under **Linking**, set **Link streams at once** and **Link speed (Mbps)** for what `depot` may serve that friend |

* `depot` scores each friend's titles by how new they are and how much they are watched, and fills the best ones until its pool share is full.
* When a friend plays a film held by `depot`, every piece `depot` sends is checked against the source's piece list. See [Playing From a Holder](Depots.md#playing-from-a-holder).
* A friend can be a holder too. A **Pool share (%)** above 0 on any server with a link cache makes it hold titles for the others, and the holders spread titles between them without asking each other.
* With two holders or more, such as two depots, or a depot and a friend with a pool share, each title is kept on up to **Holders per title** of them. The default, 2, keeps a title playable while one holder is off.

## A Family Library on a Remote Site

`home` holds everything. `parents` and `kids` each stream from it. A small `edge` server near `parents` and `kids` holds what they watch, so streams cross the internet once.

| On | Connection | Direction | Offered libraries | Other settings |
| :--- | :--- | :--- | :--- | :--- |
| `home` | `parents`, `kids`, and `edge` | **Push** | Movies, Shows | Turn on **Allow linking** |
| `parents` and `kids` | `home` | **Pull** | None | Map Movies and Shows, and set their **Storage** to **Link** |
| `parents` and `kids` | `edge` | **Sync** | None | Nothing to map. `edge` serves its pool cache over this connection |
| `edge` | `home` | **Pull** | None | Map Movies and Shows, and set their **Storage** to **Link**. Set a **Cache size** and a **Pool share (%)** under **Settings > Synchronization > Content** |
| `edge` | `parents` and `kids` | **Sync** | None | Under **Linking**, set the stream limits for each |

`edge` can be a **Server** with its own users or a **Depot** with none. Either way it holds titles because of its pool share. On `parents` and `kids`, rank `edge` above `home`, so a tie goes to the nearer server.

## Choosing Between Them

| You want | Use |
| :--- | :--- |
| A full copy somewhere else, that follows the original | [Parent and Child](#parent-and-child) |
| A copy somewhere with little room | [A Child That Streams](#a-child-that-streams) |
| Everyone's files everywhere | [Two Equals](#two-equals) or [Three Equals in a Circle](#three-equals-in-a-circle) |
| One library, many homes, no copies | [A Hub With Children](#a-hub-with-children) |
| To share without copying, while servers come and go | [Friends Who Stream From Each Other, With a Depot](#friends-who-stream-from-each-other-with-a-depot) |
| Fewer streams over a slow link | [A Family Library on a Remote Site](#a-family-library-on-a-remote-site) |
