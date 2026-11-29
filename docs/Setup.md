# Setup

This page walks through a first setup, from opening the Zooid page to the first sync between two servers. Install the plugin on both servers first, as described in [Installation](Installation.md). The examples call the two servers `source-a` and `local`.

## The Zooid Page

Open **Zooid** from the dashboard menu. Zooid is one page with a sidebar of tools, and it opens on the **Dashboard**. The button at the top of the sidebar folds it to its icons. A tool with nothing to show is left out of the sidebar, and joins it as soon as it has something. The sidebar stays in view under Jellyfin's top bar while a tool scrolls, and scrolls on its own when the window is too short for every tool.

| Tool | What it holds | Shows while |
| :--- | :--- | :--- |
| **Dashboard** | A card for the connections, the queue, and each sync type, and the recent activity. A card opens its tool | Always |
| **Queue** | The changes sent between servers as they happen | Always |
| **Content** | The content sync table | Content sync is on |
| **Metadata** | The metadata sync table | Metadata sync is on |
| **People** | The people sync table | People sync is on |
| **Connections** | Join codes, what waits, and each connection | Always |
| **Storage** | What each mapped library holds, how it keeps its files, and which items it syncs | Content or metadata sync is on, and a connection set to **Pull** or **Sync** has library mappings |
| **Statistics** | How the synced files are kept, the pool space, what the last scans found, and the link streams served | A sync type is on, or a connection may link to this server |
| **Settings** | This server, bandwidth, processing, and one section for each sync type | Always |
| **Troubleshooting** | Resets that forget Zooid's tracking, and a new identity for this server | Always |

On a phone the sidebar is hidden. The heading over the tool becomes a title menu that lists every tool, and it stays in view while the tool scrolls.

A sync item's details open in a sidecar that slides in from the trailing edge of the page. Its header and buttons stay in place while its body scrolls. Every confirmation is a small dialog whose title names the action and its target, such as "Disconnect source-a".

## Give Each Server Its Address

![This server](screenshots/settings/This%20Server.png)

On each server, open **Settings > This server** and fill in **Server URLs** with the addresses other servers use to reach it, the main one first, such as `http://source-a:8096`. Select **Save** on the section's Save Bar.

A join or an introduction hands these addresses to the other server, which calls this one at the first of them. A server with no **Server URLs** cannot use a join code or accept an introduction. It can make a join code only when the **Make join code** sidecar names a **Server URL**. Until it has one, the **Connections** page says "Add this server's address under Settings, This server, before you make a join code."

Set **Plays as** while you are there. It is the local user that the other servers' reads, plays, and downloads show under. See [Plays As](Connections.md#plays-as).

## Connect Two Servers

1. On `source-a`, open **Connections**, select **Make join code**, leave **Accept on use** on to connect as soon as the code is used, and select **Make join code** in the sidecar.
2. Hand the code to `local`'s admin.
3. On `local`, open **Connections**, select **Use a code**, paste the code into **Join code**, turn on **Allow private network address** when the code's address is a loopback or LAN address, and select **Join**.
4. Both servers list each other as **Connected** in the **Connections** table. Compare the fingerprint each shows for the other with the one under **Settings > This server** on that server.

With **Accept on use** off, the join shows as **Waiting** on `source-a` until its admin opens it and selects **Accept**. The join then finishes on `local` within 5 minutes, or at once with **Try again** on its **Joining** row. A code works once and runs out after 24 hours.

A server connected to both `source-a` and a third server can also introduce the two, so they connect without a code. See [Introductions](Connections.md#introductions).

## Set Up the Connection

A connection starts as **Sync** and **Enabled**, and offers the **Default offered libraries** set under **Settings > This server**. Select its row in the **Connections** table to open its editor, and select **Save** when done.

1. On `source-a`, pick the libraries every connection may map under **Settings > This server > Default offered libraries**. To offer `local` other libraries, open its connection, turn off **Offer the default libraries**, and pick them under **Offered libraries**.
2. On `local`, open `source-a`'s connection, and set its **Direction**. **Pull** reads from `source-a` on a schedule, **Push** sends changes made here to it as they happen, and **Sync** does both.
3. On `local`, add a row under **Library mappings** for each offered library to fill here. Pick **Their library** and **Local library**. Every folder of their library is picked under **Their folders**, and with no **Local folders** the files go under the local library's first folder. Both libraries must keep the same folder and file structure under their roots. See [Content](Content.md#how-files-match).
4. For links, turn on **Allow linking** under **Linking** on `source-a`'s connection for `local`, which needs **Push** or **Sync** there. See [Links](Links.md#setting-up).

Every connection has a **Rank**, its place in the table. Higher ranked connections win ties. See [A Connection](Connections.md#a-connection) for every field of the editor.

## Settings

![Settings](screenshots/settings/Settings.png)

Open **Settings**, turn on each sync type you want, and select **Save** on that section's Save Bar.

| Section | What it holds |
| :--- | :--- |
| **This server** | **Fingerprint**, **Role**, **Server URLs**, **Plays as**, **Default offered libraries**, and **Manager**. See [This Server](Connections.md#this-server) |
| **Bandwidth** | **Downloads**, the speed limit shared by every download to this server, in Mbps, where 0 is no limit. With **Scheduled speed** on, the **Scheduled** speed applies during the set **Hours**. Each connection sets its own link speeds |
| **Processing** | **Send changes after (seconds)**, **Change retries**, **Failed item retries**, **Refresh parallelism**, **Full scan every (hours)**, and **Deep image verification** |
| **Synchronization** | One section for each sync type, **Content**, **Metadata**, and **People**. Each has its own switch and its options |

Each sync type's page describes its options. See [Sync Types](SyncTypes.md).

## Storage

| Storage | On a phone |
| :---: | :---: |
| ![Storage](screenshots/settings/Storage.png) | ![On a phone](screenshots/settings/Storage%20Phone.png) |

Open **Storage**. With more than one connection mapping libraries, a tab for each picks the connection. With content sync on, cards at the top count its libraries, copies, links, cached links, the space its copies use, and any errored files. Below them, each enabled library mapping has a row with the icon of its library type, the library it fills, the source library, its **Storage** as a **Copy** or **Link** badge, what it holds, and anything waiting or failed. With no library mapped yet, **Map libraries** opens the **Connections** page.

Select a row to edit that library in a side panel, then select **Save**. The panel shows the two libraries and their root folders above the settings. With content sync off, the page shows no cards, and the panel shows only the filter.

![A library in Storage](screenshots/settings/Storage%20Library.png)

| Setting | What it holds |
| :--- | :--- |
| **Storage** | **Copy** downloads each file and follows that server, so a file it removes is handled by **Removed files** here. **Link** writes a `.strm` that streams from any server that holds the file and allows linking, and goes only when none holds it. See [Links](Links.md) |
| **Link cache** | For a Link library, **Cache this library's links** keeps played links and upcoming episodes in the link cache |
| **Always keep** | For a Link library, the shows and films that are full copies instead of links |
| **Library filter** | **Filter mode** syncs everything, or only what is picked, or everything but what is picked. It applies to content and metadata. See [Content](Content.md#collection-syncing) |

Below the rows, **Content** lists every file that connection syncs here, with its library, its size, and a badge for how it is kept, **Copied**, **Linked**, or **Cached** for a link whose file is in the link cache. A full copy in a Link library also shows as **Copied**, and the badge says why on hover. A file that is not synced also shows its status, and a cached link shows when it was last played. Search by name, and filter by **All**, **Copied**, **Linked**, or **Cached**. While a library links, a **Link cache** bar above the table shows how much of the cache is used. With a pool share, the bar is titled **Cache size** and splits into **Link cache** and **Pool cache**, and a **Pool cache** section lists the titles this server holds. See [Depots](Depots.md#the-storage-page).

Select rows for the bulk actions. **Turn back into links** makes the selected permanent copies links again. **Remove from cache** drops the selected cached links' files from the link cache, and the links keep playing from their sources. See [Links](Links.md#turning-links-into-copies).

## Dashboard

| Dashboard | On a phone |
| :---: | :---: |
| ![Dashboard](screenshots/Dashboard.png) | ![On a phone](screenshots/Dashboard%20Phone.png) |

The **Dashboard** shows how the connections, the change queue, and each sync type stand.

* The **Connections** card counts the connections that are turned on, out of all of them, and how many are depots. Its bar splits them into **Servers** in blue, **Depots** in teal, and **Off** in gray. Its status says how many joins and introductions wait on the **Connections** page. Otherwise it says **Cannot be reached** in red when a connection is down, **Answers without Zooid** in orange when one runs no Zooid, or **Needs update** in orange when one runs a Zooid whose protocol does not overlap this server's. A connection that is down wins over the others.
* The **Queue** card counts the changes gathering, pending, sent, received, and failed.
* Each sync type has a card with its counts, or "Turn it on under Settings." while it is off.

Select a card to open its tool.

**Recent activity**, under the cards, lists Zooid's newest entries in Jellyfin's activity log, newest first, each with how long ago it happened and an icon for its kind. An error is marked red and a warning orange. It reads the latest 500 entries of the activity log and lists up to 20 of Zooid's. The cards and **Recent activity** are read each time the **Dashboard** opens. See [Activity Log](LiveChanges.md#activity-log) for what each entry means.

## Statistics

![Statistics](screenshots/Statistics.png)

**Statistics** opens with **Usage** while content sync is on. It charts how the synced files are kept here, as copies, links, and cached links. Select a part to open a callout under the chart that breaks it down by connection, with each one's count and share. Select it again to close it. Below it, the page has one section for each sync type that is on. Each charts what the last 10 scans of that sync type found.

Between **Usage** and the sync types, **Space** shows while this server or any connection has a pool cache. It has a pie for this server, then one for each connection, with **This server** and **Depot** badges. Each pie splits the pool cache into **Used** and **Free**, with the share used in its middle, or says "No pool cache". A connection's space is what it last answered for its holdings, read on each **Sync content** run.

| Bar | Counts |
| :--- | :--- |
| New | Items the scan tracked for the first time |
| Updated | Items that were in step and that the scan found edited on a source |
| Removed | Items the scan stopped tracking, since no source holds them any more |

A scan of a sync type runs from its scheduled task or from **Refresh** on its tool. An item that is already waiting to sync is not counted again by a later scan.

While a connection may link to this one, the page also charts **Link streams**. It shows how many streams this server started for each such connection on each of the last 30 days, one line for each. A film counts once however often its player seeks. See [Links](Links.md).

## Troubleshooting

![Troubleshooting](screenshots/Troubleshooting.png)

**Troubleshooting** holds resets that forget Zooid's tracking. Media is untouched.

* **Identity** has **Renew**, which gives this server new keys and a new server ID. Every connection must then accept this server again by hand.
* **Reset tables** has a **Reset** for each of **Content sync**, **Metadata sync**, and **People sync**. A table's tile keeps the accent color while the table holds tracking, with a badge before its **Reset** that counts its records, and turns gray with no badge while it is empty.
* **Reset database** has **Reset all**, which forgets the tracking of every sync type.

Each one asks first in a dialog that names what it resets, and none can be undone. After a reset, the next scan starts over.

Next: [Sync Types](SyncTypes.md).
