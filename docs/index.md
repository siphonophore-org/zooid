# Zooid

![Zooid](https://raw.githubusercontent.com/siphonophore-org/siphonophore/main/brand/zooid/banner.svg)

Zooid is a Jellyfin plugin that keeps several Jellyfin servers in step. Servers connect with a one time join code and sign every call to each other. It syncs **Content**, **Metadata**, and **People** across them, on a schedule and as changes happen.

!!! warning "Use at your own risk"
    This plugin modifies live data on your Jellyfin server. While extensively tested, I maintain this plugin for my personal use case and I do not account for every server configuration. **Always maintain backups of your Jellyfin data and configuration.** By using this plugin, you accept full responsibility for any data loss or issues that may occur.

## How It Works

Zooid runs on every server in the pool. Two servers connect with a one time join code, or through an introduction from a server both are connected to, and both must accept. Every call between connected servers is signed with keys Zooid makes itself, so no Jellyfin API key, password, or username crosses between them. See [Connections](Connections.md).

Each server decides what each connection may read. It offers chosen libraries to each connection, and the connection's reads, plays, and downloads show under one local user, its **Plays as** user. A server is a **Server**, with users that play and sync, or a **Depot**, with no users, that stores files and ships them.

The reading server maps the offered libraries to its own libraries and paths, and two scheduled tasks, **Sync Content** and **Sync Information**, do the syncing. Content is matched by file path under each mapped library's root folder, so the plugin can track what to download, update, or remove. A library mapping can split a library across several paths, and picks between different versions of a title by its version rule. Every copied file is checked against the source's piece list. See [Content](Content.md).

A connection set to **Push** or **Sync** is told about changes as they happen, such as a metadata edit, a person edit, or a file added to a library. It pulls each change once it settles, after 60 seconds by default, as set by **Send changes after (seconds)**. The scheduled tasks remain the safety net. See [Live Changes](LiveChanges.md).

A library can also hold the source's files as **links** instead of copies. A link is a small `.strm` file that appears at once, uses almost no disk, and streams from the source when played. The source decides which libraries may stream and shows each play under its **Plays as** user. See [Links](Links.md).

A depot, or any server, can give part of its link cache to a **pool cache**. It keeps whole titles ahead of time, chosen by how recent and how watched they are, and spread across every server that holds them. A link can then play from a holder, with every piece checked against the source's piece list. See [Depots](Depots.md).

A connection's place in the **Connections** table is its rank. For metadata and people, **Precedence** decides which server speaks for an item that several hold. For content, each library mapping's **Version rule** decides which file it keeps. See [Sync Types](SyncTypes.md#several-servers).

## What It Syncs

| Syncs | Leaves alone |
| :--- | :--- |
| Files, as copies or as links that stream from the source | Users, passwords, and API keys, which never cross between servers |
| Metadata and images, with the newest edit winning | Each user's watch state, favorites, and playlists |
| People, with their bios and images | Jellyfin's own settings and plugins |
| Collections a library syncs by, mirrored with the copies here | Anything in a library a connection is not offered |

Each connection turns **Content**, **Metadata**, and **People** on or off for itself under **Sync types**.

## Setups

A pool can be two servers or many. A parent can feed children that copy or stream, equals can sync in a circle, and friends can stream from each other with a depot holding the most watched titles ahead of time. [Examples](Examples.md) walks through each, with what to set on every side. A server behind a reverse proxy needs the proxy to pass Zooid's signed calls unchanged. See [Reverse Proxy](ReverseProxy.md).

## Before You Start

**Matching libraries is the core rule.** Zooid matches files by their path under each mapped library's root folder. Both servers must keep the same folder and file structure under that root.

| Source | Local | Matches |
| :--- | :--- | :--- |
| `/media/Movies/Film (2020)/Film (2020).mkv` | `/data/Movies/Film (2020)/Film (2020).mkv` | Yes, with roots `/media/Movies` and `/data/Movies` |
| `/media/Movies/Film (2020)/Film (2020).mkv` | `/data/Movies/Film/Film.mkv` | No, the names differ |

* On the source, files match under each folder of the library the mapping takes.
* A file renamed or given another container on the source follows to its name here when it stays in the same folder. A file moved to another folder is downloaded again, and the old one follows **Removed files**.
* A download that drops partway resumes on retry.
* Servers in a pool need compatible Zooid protocols, not the same version. A server whose protocol does not overlap is left alone until it does.

Next: [Installation](Installation.md).
