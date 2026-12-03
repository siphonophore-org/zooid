# Depots

A depot is a server with no users that stores files and ships them. A depot, or any server, can give part of its link cache to a pool cache, which keeps whole titles ahead of time for the servers it connects to.

!!! info "Every server takes part"
    Only a holder fills a pool cache, but every server reads what its connections hold. A linking server plays from a holder without any setting of its own.

## What a Depot Is

| Term | Meaning |
| :--- | :--- |
| Depot | A server whose **Role** under **Settings > This server** is **Depot**. It has no users |
| Pool cache | Whole titles a server keeps ahead of time for its connections, inside its link cache's **Cache size** |
| Holder | A server with a **Pool share (%)** above 0 and a link cache that is on, whatever its role. Also a connection that keeps a file in its pool cache |
| Holdings | What a holder's pool cache holds, as it answers its connections |
| Pool fill | Copying a source's file into the pool cache, checked against the source's piece list |

**Role** tells other servers what this one is. A connection whose role is **Depot** is part of the spread before it first answers, with no room until it does. Only a pool share makes a server fill titles, so a **Server** with a pool share holds titles too.

A holder fills only titles it holds as links. On a depot, map each source's libraries under **Library mappings** and set their **Storage** to **Link** on the **Storage** page. See [Links](Links.md#setting-up). The source must offer those libraries to the depot, and the source's **Plays as** user for the depot must be able to see and download each file.

## The Pool Cache

The pool cache keeps its files in a `zooid-pool` folder beside the link cache's `zooid-links` folder, in the **Cache location**. Each file is named by its File ID. An index in the same folder records each file's title, source, size, score, and when it was last read.

* **One budget.** The link cache and the pool cache share **Cache size**. The pool cache may hold at most **Pool share (%)** of it.
* **The link cache comes first.** When the link cache needs room, pool files are dropped before any cached link. A pool fill never drops a cached link.
* **Whole titles.** A title is planned with every episode of a series and every version of a film. A held title that lost a file is filled again, so it is whole.
* **Files stay out of libraries.** Pool files are never in a Jellyfin library. They serve other servers only.

## Settings

On the holder, under **Pool cache** in **Settings > Synchronization > Content**, below **Link cache**. A holder's manager can also change them from its own **Connections** page. See [Managing a Server](Connections.md#managing-a-server). The section shows while **Cache size** is not **Off**. The settings below **Pool share (%)** show while it is above 0.

* **Pool share (%)** is the most of **Cache size** the pool cache may use, from 0 to 100. 0 turns the pool cache off and empties it. The default is 0.
* **Holders per title** is how many holders should keep each title, from 1 to 5. The default is 2.
* **Files per run** is the most files one **Fill pool cache** run adds, swaps included. 0 is no limit. The default is 25.
* **Size per run (GB)** is the most one **Fill pool cache** run adds, swaps included. 0 is no limit. The default is 100.
* **Pool fill speed (Mbps)** caps pool fills. 0 is no limit. A fill keeps to the lower of this and the download speed for the hour, as set under **Settings > Bandwidth**. Fills, Content downloads, and link cache downloads share the download speed, so together they stay under it.
* **Monthly data (GB)** is the most pool fills and pool serving may move together in one month. 0 is no limit. The count starts again on the 1st of each month, in UTC.

The count for **Monthly data (GB)** is kept in `zooid-pool-data.json` in Zooid's data folder, so a restart does not reset it. **Delete cached files** leaves the pool cache alone.

Saving with **Pool share (%)** at 0, with **Cache size** at **Off**, or with another **Cache location** empties the pool cache's folder. The next **Fill pool cache** run sets up a fresh pool cache where the link cache is.

## Which Titles Are Held

Every **Fill pool cache** run turns this server's links into titles. A title is a title folder on the source, which holds one show or film, or the file itself when it sits right in the library. A title is named by the source's server ID and the title folder's path there, so every holder names it the same way.

A link is left out when its connection is off or not set up, its library mapping is gone, or its size is not known yet.

### Scores

Each title gets a score from 0 to 1, made of three parts.

| Part | Weight | How it is measured |
| :--- | :--- | :--- |
| **New** | 0.5 | 1 for a file the source just added, falling evenly to 0 at 30 days. A title takes the value of its most recent file |
| **Watching** | 0.4 | How many of the source's users played each file of the title in the last 30 days, added up, and divided by the count of the most watched title |
| **Random** | 0.1 | A draw for each title that changes on the 1st of each month |

The source answers the plays through `POST /zooid/content/plays`. It counts every one of its users, but answers only items it offers this server that the **Plays as** user can see. A source that cannot be asked counts its titles as unwatched for that run.

The part that weighs most in a title's score is why it is held, shown as **New**, **Watching**, or **Random** on the **Storage** page. A tie goes to **Watching**, then **New**.

### Spreading Titles Across Holders

Each holder plans the spread for every holder it knows. That is itself, every connection that answered with a pool cache, and every connection whose role is **Depot**. It then acts only on its own part of the plan.

1. **Titles that left.** A held title that is not among this server's titles is dropped. That happens when its links are gone or its connection is off.
2. **First holders first.** Titles are placed in rounds, best score first. Every title gets a first holder before any gets a second, up to **Holders per title**.
3. **A stable order.** Each title has its own order of holders, from weighted rendezvous hashing. A holder with a larger pool cache comes first more often. A title goes to the first holder in its order that links it, does not hold it, and has room. Each holder tells the others which titles it links, so no title is planned on a holder that cannot fill it.
4. **Room as each holder says.** A holder's room is its pool cache less what it says it holds, so titles this server does not know still count.
5. **Too many holders.** A title held by more holders than **Holders per title** is let go by the holder last in its order.

Two holders plan the same way, so they hold different titles without asking each other.

### Swaps When Full

Once a holder is full, the best title that no holder keeps and that it links may replace the holder's lowest scored title of the same kind. A film replaces a film, and a series replaces a series. The swap happens only when the incoming title scores higher and fits in the room the outgoing one leaves.

* Swaps count against **Files per run** and **Size per run (GB)**, like any fill.
* A holder swaps in at most one film a day.
* A holder swaps in at most one series every 30 days.
* A title counts as a series when any of its files sits in a folder below its title folder, such as a season folder.

The plan never drops a title that was read in the last 10 minutes, so a title being played stays.

### Making Room for a Fill

Before each file, the pool cache makes room for it. It drops its own files, lowest score first and then the one read longest ago, until the file fits both **Pool share (%)** and **Cache size**. The title being filled keeps its files, and so does any file read in the last 10 minutes. A file that still does not fit is not filled that run. The link cache makes room the same way, and keeps a pool file read in the last 10 minutes too.

## How Fills Run

**Fill pool cache** is a scheduled task under **Zooid** in Jellyfin's **Scheduled Tasks**. It runs every day at 6:00 by default, and the schedule can be changed there. The task shows only on a holder with content sync on. Each run adds up to **Files per run** and **Size per run (GB)**, so the pool cache fills a bounded amount each run, and the next run picks up where it stopped.

1. **Holdings.** The holder asks each of its connections what its pool cache holds, through `POST /zooid/depot/holdings`. It sends a vouch from each source it pulls content from, and each holder answers only titles from this server and from those sources. A connection that cannot be asked keeps what it last answered. Every server also reads holdings on each **Sync content** run, in its **Read pool holdings** step, so a play can find a holder without asking.
2. **Tidy.** On a holder, part files cut short and files the index does not list are deleted from the pool's folder. A part file kept for **Monthly data** stays.
3. **Plan.** The holder scores its titles and plans the spread.
4. **Drops.** The titles the plan gives up are dropped.
5. **Fills.** A title with a part file kept for **Monthly data** goes first. Then the titles the plan gives this holder are filled best first, swaps among them, then held titles that lost a file. Files are filled one at a time. A kept part file of a title this run does not fill is deleted.
6. **Run limit.** The run stops before a file that would pass **Files per run** or **Size per run (GB)**. A file already held does not count. The first file of a run always fills, so a file bigger than **Size per run (GB)** still fills on a run of its own. A title cut short is filled whole on later runs.

Each file is filled the same way.

1. **Piece list first.** The holder reads the file's piece list from the source. A file the source has not hashed yet waits for a later run, and the source starts hashing it.
2. **Room.** The pool cache makes room for the file, as in [Making Room for a Fill](#making-room-for-a-fill).
3. **Download.** The file downloads from the source into a part file. A read that drops, or that sends nothing for 2 minutes, picks up where it stopped, up to 3 times.
4. **Check.** The whole file is hashed and compared with the source's piece list. Only a file that matches goes into the pool cache.

### Waiting While Streams Run

A play never waits on a fill. While this server streams anything to another server, a link stream or a pool file, no fill reads. A fill in progress closes its read as soon as a stream starts, and picks up where it stopped once every stream ends. A stream counts until 90 seconds after its last read. A waiting fill looks again every 15 seconds.

### Monthly Data

Each byte a fill downloads counts against **Monthly data (GB)**. When the month's data is used up, the fill in progress stops and keeps its part file. No more fills run until the 1st, and the server log says "Monthly data is used up, so pool fills wait until the 1st and then pick up where they stopped".

On the first run of the new month, the kept part file's title fills first. The fill picks up from the part file's end, as after a dropped read. A file that changed on the source starts over.

* The last bytes of a file finish it, even when they pass the month's data.
* A kept part file counts against **Pool share (%)** and **Cache size** while it waits.
* A kept part file is deleted when its title is no longer one this holder fills, or when the file no longer fits.

## Storage Offline

A marker file, `zooid-pool.id`, ties the pool cache's folder to its drive. Its value is saved in the plugin's settings when the pool cache is set up. The pool cache is online only while that file is there and matches.

While it is offline, the pool cache reads as **Storage offline**, never as empty.

* Nothing is filled, dropped, or tidied.
* `POST /zooid/depot/holdings` and every pool file answer `503`. Connections keep the holdings it last answered, and a play from it falls back to another server.
* The **Storage** page shows "Storage offline. Plug the pool cache's drive back in to fill and serve it."
* Each **Fill pool cache** run logs a warning that the pool cache's storage is offline.

The pool cache is set up on the first **Fill pool cache** run after it gets a share. Until then the **Storage** page shows no warning, and the pool cache holds nothing.

## Playing From a Holder

On the linking server, a connection whose holdings list a link's file stands in for that link. The file must come from the same source, with the same item and the same size.

### Choosing a Holder

When a holder keeps the file, every server that can play it is asked at once and scored, as in [When Any Source Rates It Otherwise](Links.md#when-any-source-rates-it-otherwise).

* A holder is added without being asked, while this server's **From** limit for it has room.
* Its rating is the **Reader rating** the holder gives this server, from its last holdings answer.
* Its rank is its place in this server's **Connections** list.
* A holder that rates this server **None** is used only when no other server can play the file.

A holder is never used for a download, for the media probe, for a request with no signed in user, or for a link whose own server is not set up here. A holder that did not answer is passed over for the next minute.

### Every Piece Is Checked

A holder is not trusted with the bytes. Each piece is checked against the source's piece list.

1. The linking server reads the file's piece list and a permit from the link's own server. It keeps them for 10 minutes, so one play reads them once.
2. It asks the holder for the whole 1 MiB pieces that cover the range the player wants.
3. Each piece is checked against the source's piece list before any of it reaches the player.

When a holder sends a piece that does not match, or a range it was not asked for, it serves nothing more of that play. The rest is asked for from where it stopped, from the next server that can play the file or from the source. This is tried up to three times for one read. When the link's own server cannot give the piece list, no holder is used for that play.

### Playback

A holder has no users, so the play is reported to the link's own server. The session shows on the source as for any link. See [Playback on the Source](Links.md#playback-on-the-source).

On the holder, each read of a pool file counts against the settings on its connection for the linking server.

* **Link streams at once** limits the pool files that server reads at once. A read past it is refused with "the holder's stream limit is reached".
* **Link speed (Mbps)** and **Scheduled link speed (Mbps)** cap each read.
* Each byte served counts against **Monthly data (GB)**. Once it is used up, pool files are refused, and a stream in progress stops and falls back to another server.
* Each read marks the title as read, which the **Storage** page shows and which keeps the title from being dropped while it plays.

These limits apply whether or not **Allow linking** is on. On a holder, the **Linking** section of every connection shows them, whatever its **Direction**. See [Linking](Connections.md#linking).

## Security

* **A holder serves a file only with a permit its source signed.** The source gives a permit with the piece list, only to a connection it offers the file to and whose **Plays as** user may see and download it. The permit names the source, the connection, and the File ID, and lasts one hour.
* **The holder checks the permit with the source's key.** A permit for another connection, another file, or one that ran out is refused with `403`. A holder must be connected to the source to check its permits, which it is since it filled the file from there.
* **The holder's own offered libraries do not matter.** A connection reads a pool file with the source's permit, whatever the holder offers it.
* **The source decides every play.** A holder stands in only when the link's own server allows that play for that viewer. So **Allow linking**, **Honor remote bitrate limits**, and the source's per-user rules hold for a play from a holder too. The source is asked even when this server already takes all the streams it can from it.
* **Holdings name only shared sources.** `POST /zooid/depot/holdings` answers any accepted connection that is on. It names only titles whose source is the caller, or a source whose vouch the caller sends, each by its source's server ID and title folder path.
* **Each source vouches for the caller.** A vouch is a source's signed word, good for one hour, that the caller is its accepted connection that is on. A source gives a vouch only to the connection it is about, so nobody can ask a source who else it is connected to.
* **The holder checks each vouch itself.** A vouch counts only when its source is one of the holder's own connections that is on, it is signed with that source's signing key, it is about the caller, and it has not run out. The holder calls no source, so a source that is down holds up nothing. A caller that names a server it is not connected to learns nothing held from it.
* **Vouches are kept until 10 minutes before they run out.** The caller asks each source it pulls content from for a new vouch when the one it has is that close to its end. A source that cannot be reached then gives no vouch, so its titles are left out until it answers. A source that disconnects a caller or turns it off gives it no new vouch, so the caller loses that source's titles within the hour.

## The Storage Page

While a library here links and **Cache size** is on, a bar above the **Content** table shows how much of the cache is used. With a pool share, the bar is titled **Cache size** and splits into **Link cache** and **Pool cache**.

The **Pool cache** section shows below it while this server has a pool share. It lists the titles this server holds for its connections, and why.

* A warning shows while the pool cache is offline. See [Storage Offline](#storage-offline).
* A line says how much moved this month, as "*n* moved this month.", or "*n* of *m* moved this month." with **Monthly data (GB)** set.
* The table lists each title, best scored first. **Item** shows the title folder's name, with the source and the size below it. **Why** shows **New**, **Watching**, or **Random**. **Last read** shows when a connection last read any of its files.
* Search by the title's name, and filter by **Why**.

The table says "The pool cache holds no titles yet." while it is empty.

The **Statistics** page shows the pool space of this server and of each connection in its **Space** section. See [Setup](Setup.md#statistics).

## Troubleshooting

| What you see | What to do |
| :--- | :--- |
| The **Pool cache** settings do not show | Set **Cache size** to something other than **Off** |
| The **Pool cache** section does not show on the **Storage** page | Set **Pool share (%)** above 0, and map a library as **Link** |
| The pool cache holds no titles | Map the sources' libraries as **Link**, and wait for a **Fill pool cache** run, or run it from **Scheduled Tasks**. A file waits until its source has hashed it |
| **Storage offline** on a drive that is gone for good | Set **Pool share (%)** to 0 and save, then set it again and save. The next **Fill pool cache** run sets up a fresh pool cache |
| The copy of *file* from '*server*' does not match its piece list, so it was not taken into the pool cache | The download differs from the source's file. It is filled again on a later run |
| Monthly data is used up, so pool fills wait until the 1st and then pick up where they stopped | Raise **Monthly data (GB)**, or wait for the 1st. The fill cut short keeps its part file and picks up from there |
| A holder answers no titles from a source | The holder names only titles from sources that vouch for this server. Connect to that source as **Pull** or **Sync** with **Content** on, and keep the connection on at both ends. The source must be reachable from this server, and the holder must be connected to that source too |
| Fills take a long time | Fills wait while this server streams to another server. Raise **Pool fill speed (Mbps)** or the download speed. Each **Fill pool cache** run adds at most **Files per run** and **Size per run (GB)**, so raise those, or run the task more often |
| This run filled *n* files (*size*), as much as Files per run and Size per run allow, so the next run goes on | The run reached **Files per run** or **Size per run (GB)**. The next **Fill pool cache** run goes on |
| '*server*' sent a piece of *file* that does not match its source's piece list, so another server sends the rest | That holder's copy is damaged. It serves nothing more of that play |
| A holder is never used for a play | Check that the link's own server can be reached, since its piece list checks every piece. Check that the source's **Plays as** user for this server may download |
| A play from a holder is refused with the holder's stream limit | Raise **Link streams at once** on the holder's connection for this server |

## Limitations

* **The source must answer.** A holder stands in only while the link's own server can give the file's piece list, or gave it in the last 10 minutes.
* **Only links fill.** A holder fills only titles in its own libraries mapped as **Link**, which hold video only.
* **Each holder plans from what it knows.** Holders that link different titles, or know different connections, can plan different spreads.
* **No downloads.** Jellyfin's **Download** button and the media probe never read from a holder.
