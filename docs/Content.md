# Content Syncing

Content syncing copies the media files of a connection's offered libraries onto this server, through the library mappings set on the **Connections** page. A library mapping can instead hold them as links that stream from the connection, set by its **Storage** on the **Storage** page. See [Links](Links.md).

Content syncing copies films, episodes, videos, music, audiobooks, and ebooks. Map a Books library to a Books library here, so Jellyfin here lists each copy as an audiobook or a book. Every copy is checked against the source's [piece list](#piece-lists), so an ebook, which the source lists with no size, is checked too.

A connection carries files only while **Content** is on under **Sync types** in its editor. With it off, no scan reads files from that connection, and no live change about a file goes to it or comes from it. See [General](Connections.md#general).

## Settings

Under **Settings > Synchronization > Content**:

* **Enable content sync** turns content syncing on.
* **Detect updated files** checks each synced file on disk against the source's size on a full scan, and downloads it again when it is missing or its size differs. A size difference the source reports is always picked up and follows **Changed files**.
* **Mirror synced collections** recreates the collections whitelisted in a library filter, with their synced items. See [Collection Syncing](#collection-syncing).
* **Include companion files** also downloads each file's external subtitles. Other companions, such as NFO files, local artwork, and external audio tracks, are not copied.
* **Approvals** sets an action for each kind of change. **New files** download on their own with **Enabled**, wait for approval with **Require approval**, or are left alone with **Disabled**. **Changed files** replace the copy here the same three ways. A file already at the path a file would take is kept as the synced copy when it is the source's size. Any other file there follows **Changed files**.
* **Removed files** decides what happens to a local file once its item is gone from the source. **Keep** leaves it. **Delete** deletes it on the next **Sync content** run, and still asks first whenever Zooid cannot be sure the file is its own. **Delete after approval** holds every deletion as Pending deletion until you approve it. **Ignore** keeps the files and, once everything in a title folder is gone from the source, writes an empty `.ignore` file in that folder so Jellyfin hides it on its next scan. A season is never hidden on its own, and a folder that already has a `.ignore` is left alone. A hidden title shows again when it comes back on the source, or when **Removed files** is set to anything else. Switching away from **Delete** cancels the deletions that were still waiting. A link is not a local file and does not follow this setting. See [Links](Links.md#when-the-file-is-gone).
* **Enable recycling bin** moves deleted and replaced files to a folder instead of deleting them. **Recycling bin path** is that folder.
* **Keep for (days)** sets how long a file stays in the recycling bin, from 1 to 365 days. Only the files and trickplay folders Zooid put there expire. Each carries the time it was moved in its name, and anything else in the folder is left alone. The **Empty recycling bin** task clears them once a day.
* **Remove empty folders** deletes the folders a deletion leaves holding nothing but files Zooid wrote. A folder that still holds anything else, such as artwork Jellyfin saved, stays. A file deleted from the **Content** tool also takes its title's artwork and `.nfo` files, as Jellyfin's own delete does.
* **Downloads at once** limits how many files download at the same time, from 1 to 10.
* **Temporary folder** is where files download before they move into place. Leave it blank to use a `zooid` folder in Jellyfin's cache folder.
* **Minimum free space (GB)** keeps this much space free on a library's disk. Downloads running at the same time hold space for each other, so several large files cannot together fill a disk that each would fit on alone. A file that fits only once another download finishes waits for it.
* Converting files has its own **Conversion** section, covered in [Converted Downloads](#converted-downloads) and [Converted Streams](#converted-streams).
* The **Links** and **Link cache** settings are covered in [Links](Links.md#the-link-cache).

Elsewhere:

* Each connection's editor on the **Connections** page holds its **Offered libraries** and **Library mappings**. See [How Files Match](#how-files-match).
* The **Storage** page holds each library mapping's **Storage**, **Always keep**, and **Library filter**, and lists every synced file with how it is kept. Its **Content** table filters by **Copied**, **Linked**, or **Cached**.
* **Downloads** under **Settings > Bandwidth** caps the total rate of every download to this server, in Mbps, where 0 is no limit. With **Scheduled speed** on, the **Scheduled** rate applies during the set **Hours**, on the server's clock.
* **Failed item retries** under **Settings > Processing** sets how many times a failed download is tried within one run. See [When Something Goes Wrong](#when-something-goes-wrong).
* **Full scan every (hours)** under **Settings > Processing** sets how often a scan lists everything and checks each synced file on disk. It is 24 by default.
* The **Statistics** page charts how the synced files are kept, as copies, links, and cached links, under **Usage**, beside what the last scans of each sync type found.

![Statistics](screenshots/Statistics.png)

## How Files Match

A connection reads another server's catalog, never its whole library. The server lists only the libraries it offers to that connection, set under **Offered libraries** in its editor for the reader. It answers as that connection's **Plays as** user when one is set, so only items that user can see are listed, and a file is served only when that user may download.

A library mapping pairs one offered library with a library here. Each mapping in the **Library mappings** list of the connection's editor has these fields:

* **Their library** is the offered library the files come from.
* **Local library** is the library here that fills.
* **Their folders** lists the folders of **Their library** on the other server, each with a checkbox. Every folder is taken unless you untick it. An unticked folder is left alone. A folder added to their library later is taken by the next **Scan content**, which writes a "Source folders taken" entry on the **Activity** page, and shows here ticked. Unticking every folder takes nothing from that library, and a folder added to it later stays out too.
* **Local folders** are the folders here the files go under, the main one first. With none, the files go under the local library's first folder. Two or more split the library across them. See [Splits](#splits).
* **Split rule** is **Balanced** or **Fill in order**, and shows once a mapping has two local folders or more.
* **Version rule** is **Highest quality**, **Smallest**, **Newest**, **Ranked**, or **Keep what I have**. See [Versions](#versions).
* **Versions per title** is **As they came**, or 1 to 5.
* **Enabled** turns the mapping on or off. A mapping turned off keeps its rows and its files.

Files match by their path under each library's root folder. On the other server that is whichever of **Their folders** holds the file, and here it is the main one of **Local folders**. A file at `Film (2020)/Film (2020).mkv` under any of their folders goes to `Film (2020)/Film (2020).mkv` under the local folder, so their folders fill one folder here. Both servers must keep the same folder and file structure under those roots. Keep each title in one of their folders. A path held by two of them names one file here, so only the file under the folder listed first syncs, and the server log warns about the other. Picking another library under **Their library** ticks every folder again and clears the mapping's library filter and **Always keep** picks, which name items of the library it left.

A `.strm` on the other server is never copied or linked, whether Zooid wrote it or a user made it.

A file renamed or given another container on the source gets another item ID there. When it sits in the same folder as the old file and has the same size, or is the same episode, or is the same film by a provider ID and the same version label, the row here follows it. A copy is moved to the other name without a download, or replaced under **Changed files** when its bytes differ. A file moved to another folder, or one that cannot be paired, downloads again at its path, and the old copy follows **Removed files** as soon as the source answers that the old file is gone.

!!! note "Sizes must match exactly"
    A local file counts as the source's file only when its size is exactly the source's. Servers on different file systems can report a size slightly differently, which makes the file download again. If a file keeps downloading between two servers, compare the sizes each reports for it.

## Splits

A split is a library mapping that fills more than one path here, the first of its **Local folders** and then each of the others. Each path's room is its disk's free space less **Minimum free space (GB)**.

* A title folder is the first folder under a mapped path, which holds one show or one film. A title folder is never split, so every file of a show or film stays on one path.
* A title that no path has room for waits in the **Content** table as Ignored, with the reason "No room". A file already synced stays as it is. The next scan that finds room takes the title under **New files**.
* The **Split rule** picks the path for a title folder the first time a file of it arrives. **Balanced** picks the path that is least full by share, so every path fills at the same rate. **Fill in order** picks the first path in the list that has room. Zooid remembers the path, and every later file of that title joins it there.
* A title folder that outgrows its path moves whole to another path of the split when its next file does not fit. The target is the least full path with room for the folder, the file, and a tenth of the folder's size to spare. Zooid copies the folder, checks each file's size, and only then deletes the old folder. A folder moves at most once in 30 days, and each path takes at most one moved folder in a run. A folder that cannot move leaves the download failed, and it is tried again on the next run.
* Each user's watch state goes with a moved folder. The played mark, the resume position, the play count, the last played date, and the favorite are kept for every file, and put back when Jellyfin lists the file at its path on the target.

A file that sits directly in a mapped path, outside any title folder, always goes to the first of the **Local folders**.

## Versions

The **Version rule** decides which file a mapping keeps when connections offer different files for the same title:

* **Highest quality** ranks by resolution, then dynamic range, with Dolby Vision above HDR10, HLG, and SDR, then video bitrate, then the most audio channels, then lossless audio, then the connection's rank. Bitrates within about a fifth of each other count as equal.
* **Smallest** keeps the smallest file.
* **Newest** keeps the file added most recently on the connection that offers it.
* **Ranked** keeps the file from the highest ranked connection.
* **Keep what I have** keeps the file this server holds. Between files it does not hold yet, it keeps the one added first.

The rule applies in three places:

* Two connections offer a file for the same path here. This applies to shows and films alike.
* Two connections offer the same film under different folder names, such as `Film (2021)` and `Film (2021) [tmdbid-11]`. Zooid matches the film by its provider ID, first TMDb, then IMDb, then TVDB, and keeps one folder per film in each local library. The files of the losing folder are left out.
* **Versions per title** is set to a number. A film's title folder keeps at most that many versions, the best by the rule. **As they came** keeps every version. **Versions per title** applies to films only.

A file this server holds is replaced only by one the rule ranks strictly higher, and never within seven days of arriving, so two connections cannot trade a title back and forth. A file that plays during the scan is never replaced in that scan. A tie keeps the file this server holds.

## Piece Lists

A piece list is the SHA-256 of each 1 MiB of a file. A file ID is the file's size and a hash of its piece list, so it is the same on every server for the same bytes.

* A server hashes a file the first time a connection asks for its piece list, one file at a time in the background, and keeps the list until the file's size or modified time differs. A library is never hashed whole.
* Every copy is checked against the source's piece list before it replaces anything. A copy whose file ID differs is thrown away and the download fails with "The file that arrived does not match the source's piece list". It is tried again like any failed download.
* A source still making its piece list answers that it is not ready, and that one copy is trusted on its size. A converted file always has its list.
* This server keeps the piece list of each file it downloads, so it can serve that list to another connection without hashing the file again.

Each copy also records where it came from, the connection it arrived through and the server it was first added on. See [Servers That Sync With Each Other](#servers-that-sync-with-each-other).

## Converted Downloads

A source can convert a file before it sends it, so a 4K HEVC film can arrive as a smaller AVC one. Both servers take part. The source converts only when it is told to, and each server that copies from it picks its own format. A source that does not convert sends its own files, whatever this server asks for.

### On the Source

**Convert files for other servers**, under **Settings > Synchronization > Conversion**, lets this server's connections ask for converted files. It is off by default, and needs no content sync on this server.

* Downloads convert one at a time with Jellyfin's ffmpeg. See [Hardware Encoding](#hardware-encoding).
* Converted files wait in Zooid's temporary folder until the server that asked has downloaded them. Two servers that ask for the same file in the same format share one. **Space for converted files (GB)** is the most they may take, and conversion pauses while it is full.
* A file nobody asks about for a while is deleted, and its conversion stops.
* **Converted streams at once** limits how many videos convert while they play. At 0, this server converts downloads only.
* The source's own files are never changed.

![Converting for other servers](screenshots/settings/Converting.png)

### On the Server That Copies

The settings under **Converted files**, in the same section, can be used while at least one **Pull** or **Sync** connection converts files. The line above them names the ones that do.

* **Convert** picks what is asked for: **Downloads**, **Streams**, or **All**. Streams are videos played through links.
* **Fallback** picks between files when no server has or makes the format. See [When Converted Files Are Wanted](Links.md#when-converted-files-are-wanted).

**Video profile** and **Audio profile** describe what the players here play, like a device profile. Pick everything that may stay as it is. Anything else is converted, and only the part of a file that does not fit changes.

* To keep files that play, pick every format your players read.
* To have everything in one format, pick one choice in each list.
* A list with nothing picked allows everything. With nothing picked and no limit set, nothing is converted.

**Convert others to** sets what anything outside a list becomes. It offers only what is picked, and shows while there is more than one choice.

| Video profile | Can stay | Can be converted to |
| :--- | :--- | :--- |
| **Containers** | MP4, MKV, WebM, MOV, TS, and AVI | MP4 or MKV |
| **Video codecs** | AVC, HEVC, AV1, VP9, MPEG-2, and VC-1 | AVC, HEVC, or AV1 |
| **HDR** | SDR, HDR10, HLG, and Dolby Vision | SDR |
| **Audio codecs** | AAC, AC3, EAC3, Opus, FLAC, MP3, DTS, and TrueHD | AAC, AC3, EAC3, Opus, or FLAC |
| **Maximum audio channels**, **Maximum resolution**, and **Maximum bitrate (Mbps)** | Anything up to the limit | The limit |

**Audio profile** covers music and audiobooks. The sound of a video follows the **Video profile**.

| Audio profile | Can stay | Can be converted to |
| :--- | :--- | :--- |
| **Formats** | AAC, MP3, Opus, FLAC, ALAC, and Vorbis | AAC, MP3, Opus, or FLAC |
| **Maximum bitrate (kbps)** | Lossy music up to the limit, and all lossless music | The limit, or 256 kbps with no limit |

* A file in a container that is picked stays in it. A new container only repackages the file, with no loss in quality.
* MP4 cannot hold image subtitles, such as those from a Blu-ray or a DVD, or DTS, TrueHD, and VC-1. With **MKV** picked too, such a file becomes an MKV that keeps them. With **MP4** alone, the image subtitles are left out and the rest is converted.
* SDR always stays. HDR10+ counts as HDR10. Dolby Vision that is not picked is taken out, which leaves the HDR10 or HLG under it.
* FLAC is for lossless sound, so lossy sound is never converted to it.
* An audiobook in M4B stays an M4B, so it keeps its chapters. An Opus file carries no cover.
* A file that fits already arrives as it is, and a file in the wrong container with the right video keeps its video untouched.
* AC3 and EAC3 hold up to 5.1, so a 7.1 track converted to one of them becomes 5.1.
* With **Video codecs** picked, AVC stays only in 8 bits and SDR, which is what players of it read.
* Dolby Vision profile 5 has nothing under it that other screens can show, so it becomes SDR when it has to be converted, or when **Dolby Vision** is not picked.

A file the source is still converting shows in the **Content** table as Queued, with the reason "Being converted on" and the source's name. Zooid asks again every 20 seconds and downloads it once it is ready. Waiting uses up no retries.

![Converted files](screenshots/settings/Converted%20Files.png)

A link always stands for the source's own file, and so does everything in the pool cache.

### Hardware Encoding

Downloads and streams convert on the source's video hardware when Jellyfin there is set to use it. Zooid has no setting of its own for it.

1. On the source, open **Dashboard > Playback > Transcoding** in Jellyfin.
2. Pick the **Hardware acceleration** and check **Enable hardware encoding**.

* The hardware encodes the picture, and reads the codecs picked under **Enable hardware decoding for**. Scaling, deinterlacing, and turning HDR into SDR run on the processor.
* A file the hardware cannot convert is converted in software. That holds for a codec it has no encoder for, and for a device that is missing or busy.
* A picture that keeps its Dolby Vision is always encoded in software, since no hardware encoder writes it.
* In software, a long film in HEVC or AV1 can take hours and use the whole processor.

### How Converted Copies Match

A converted copy has another size than the file it was made from, and often another extension. Each one records the size of the source's file it was made from, and that is what scans compare.

* A converted copy stays as it is until the source's file differs. It is then converted and downloaded again under **Changed files**, and the old copy is deleted or moved to the recycling bin, also when the new one has another extension.
* Files already here stay when the profile or a limit differs later. Queue a row after deleting its file to fetch it in the new format.
* A file that would take the name of another file here is not converted. The original arrives in its place.
* Metadata, people, history, live changes, and media segments match a converted copy to its original by name.

Each converted copy also carries a record of how it was made: the size of its original and the profile. The record travels along with the file, so every server that gets it knows what it is, however many servers it passed through. The details of a row in the **Content** table show it under **Converted with**, and so does the **Storage** page.

With several sources, one that already holds a copy in the wanted format gives it, so no server converts the same file twice. A server asked to convert a file keeps the job until it is done or fails. Such a copy is used only when its record names the very original this server follows, and the row keeps following that original.

A converted copy is never taken for the original by another server. Say A has the original, B copies it from A converted, and C copies from B:

* When C also has a connection to A, C follows A's file. B may hand over its converted copy when it was made from that very file, and it still counts as converted. While A does not answer, C waits for it.
* When C has no connection to A, it takes B's converted copy as it is.
* A copy made from an older file on A is passed over until B has converted the new one.
* When C connects to A later, its next scan replaces that copy with A's file under **Changed files**.
* A never takes a converted copy of its own file back.

## Converted Streams

With **Convert** set to **Streams** or **All**, a video played through a [link](Links.md) is converted by its source while it plays. A slow connection then carries the smaller video, and the linking server has nothing heavy to do. It uses the same profile and limits as converted downloads.

* The source converts a video only when its picture does not fit the profile, such as its codec, resolution, or HDR. Every other video streams as it is, and the linking server repackages its container or sound for the player as usual.
* The source sends each part as it is made and starts again where a viewer jumps to. It stops a minute after the last read, and keeps nothing once the viewer has been gone for half an hour.
* When another source holds a converted copy in the wanted format, that copy streams and nothing is converted. Every press of play picks the source again, by its work, ratings, and rank.
* The original plays when the source does not convert streams, is at its limit, or fails to convert the video. It also plays when the link is cached here, for a player that only takes files as they are, and for a user without Jellyfin's permission to remux videos.
* Dolby Vision is never kept in a stream. The HDR10 or HLG under it stays where the profile keeps HDR.
* Text subtitles are read from the original. Selecting an image subtitle plays the original, since a converted stream cannot hold one.
* Music links always play the original.

Nothing about a converted stream is saved as a file. The link keeps the size and details of the original, and no scan, cache, or other server sees a difference.

## Deleted Here by Hand

A file a user deletes from this server's library, outside Zooid, is deleted here by hand. No connection brings it back on its own.

* This applies to files of mappings whose **Storage** is **Copy**.
* When the whole title folder is gone, the title is recorded instead of the file, so no version of that show or film comes back either.
* The row stays in the **Content** table as Ignored, with the reason "Deleted here by hand".
* Queue the row to bring the file back. Queuing one file clears the record for it and for its title.

Files Zooid deletes itself, such as under **Removed files** or with **Delete local file**, are never recorded as deleted here by hand.

## Collection Syncing

Each library mapping has a **Library filter** on the **Storage** page. Its **Filter mode** is **Allow All**, **Whitelist**, or **Blacklist**, and a list picks **Files**, **Collections**, or **Playlists**. It applies to content and metadata alike.

A source collection can be used as a sync list. On the **Storage** page, select a library, set its **Filter mode** to **Whitelist**, select **Collections**, select the collection, and select **Save**. Then:

* Everything in the collection syncs as any other file does. A show in the collection picks up each episode as it arrives, since membership is read again on every scan.
* Anyone who manages collections on the source can add or take out items in Jellyfin, with no Zooid access needed. An item taken out of the collection leaves the whitelist. Its copy here waits for approval to be deleted when **Removed files** is **Delete** or **Delete after approval**, since a membership edit is not a deletion on the source.
* A collection can span libraries, such as films and shows. Each mapping syncs only the members under its own source root. Whitelist the same collection under a mapping for each library it draws from.
* A source lists only the members in libraries it offers to this connection.
* With **Mirror synced collections** on, which is the default, the last step of **Sync content** recreates the collection here with the copies of its synced members. A mirror is tagged with the source collection's ID, and its membership follows the source. An empty local collection of the same name is taken over as the mirror, and one with members of its own is left alone. When a collection is gone from the source, its mirror stays as it is and is never emptied.
* A whitelist entry that cannot be read during a scan holds back every deletion from that scan, and the other entries are still read. Take a dead entry out of the whitelist to let deletions resume. A whitelist that is empty on purpose still settles as usual.

### Playlists

Playlists work the same way as collections. Whitelist a playlist to sync its members, or blacklist one to leave them out. Membership is read again on every scan. Playlists differ from collections in two ways:

* A playlist belongs to a user on the source. The source lists playlists and their members as this connection's **Plays as** user there, so that user must be able to see the playlist.
* Playlists are not mirrored here, since a mirror cannot carry their owners. Use a collection when the list should appear on this server too.

### Blacklisting a Collection

In **Blacklist** mode a selected collection leaves out its members, so the library syncs everything except what is in the collection. Membership is read again on every scan, so an item added to the collection is left out on the next run. Items a blacklist edit leaves out wait for approval to be deleted even when **Removed files** is **Delete**, since narrowing the filter is a settings change and not a deletion on the source. If the collection cannot be read during a scan, that mapping is skipped for the run rather than syncing the items it leaves out.

A filter applies to one mapping. Blacklisting a collection in one mapping has no effect on any other mapping, and an item reachable through another enabled mapping still syncs there.

## Live Changes Between Servers

When a connection's direction is **Push** or **Sync**, a file that appears here is announced to that server as soon as this server's library picks it up. That server downloads it the same way **Sync content** does, with its own approvals, library mappings, and library filter. When a server it ranks higher already provides the file at that path, the announcement is left to that server. Downloads run in their own lane, so a large file never holds up a metadata change arriving at the same time, and the receiving library refreshes that file's folder once the file is in place.

A file that leaves this server's library is announced ten minutes later, so the replacement from a rename or another container reaches the other servers first and moves their copies instead of deleting them. A file back in the library within those ten minutes is not announced as gone. A server that holds a link to it moves the link to another server that holds the file, or deletes the link when none does. A server that holds a copy of it applies **Removed files** at once. A file rewritten in place keeps its ID, so it is announced by its file time. A server that holds a copy replaces it under **Changed files** when its size differs, and a server that holds a link writes the link and its `.nfo` again. A `.strm` is never announced, so a link is never passed on to a third server.

A server also keeps a record of the files that left its library, for 30 days. A server reading it asks for that record on every scan, so a deletion is settled on the next scan rather than the next full scan, whether or not the announcement arrived. A copy another connection still offers waits for the full scan, and so does every deletion from a server that names more than half its files as gone. The full scan remains the check on both. See [Live Changes](LiveChanges.md).

## Servers That Sync With Each Other

Each copy remembers where it came from, the connection it arrived through and the server it was first added on, its origin. A server that downloads a file records the origin its source names for it, or the source itself when the file is the source's own. The rules below apply to files a library copies. A **Link** library works the other way round. A film is there for as long as any server it reads from holds a real copy, so every holder's offer counts. See [Links](Links.md).

* A file first added on this server is this server's to decide about. Another server's copy of it is never downloaded back, so a film deleted here stays deleted, and the other servers handle their copies under their own **Removed files**.
* A file first added on another server that this one syncs the same folder from is that server's to decide about. A copy of it on a third server is not taken as a file of its own, so once the origin deletes the film, its copies on the other servers stop keeping each other in place.
* Any other offer counts. A file still reaches a server through one in between when that server does not sync from the origin, or when the origin does not answer.
* Edit or replace a file on the server it was first added on. A copy edited on another server is that server's local edit, and its next sync puts the origin's file back when **Detect updated files** is on.

A server goes on naming the origin of a copy for a day after deleting it, since Jellyfin lists a deleted file until it next scans the folder. It names a deleted copy only to a connection with no **Plays as** user, since a deleted copy has no item to check that user against.

An origin is recorded when a file is downloaded. A file that was already on a server when it was matched to another server's has none, and counts as that server's own.

## When Something Goes Wrong

Zooid is meant to be set up and left alone. What fails is tried again without anyone asking, and only what cannot settle itself is brought to an administrator.

* **Every failed item is retried on the next run**, once the tries set by **Failed item retries** are used up. A full disk, a source that was down, or a network that dropped clears on its own. A retry picks up where the failed download stopped, and starts over when the file on the source differs since.
* **An item that has failed on every run for a day is raised once** on Jellyfin's Activity page, as "Items failed for a day", with how many items of each kind are failing. It goes on being retried. Filter the **Content** table by **Errored** to see each one.
* **A copy that does not match the source's piece list never lands.** It is thrown away before it replaces anything and tried again.
* **A file that was already here is this server's own.** A file on this server before it was matched to a connection's file stays when that connection deletes its file, whatever **Removed files** is set to. Only files this server downloaded follow **Removed files**.
* **When both servers already hold a title as different files, the direction decides.** A **Pull** connection is a source to mirror. Its file replaces this server's under **Changed files**, and from then on is a downloaded file like any other. A **Sync** connection is an equal. Each keeps its own file, the row is settled and says the two differ, and only what each lacks is filled in. Queue the row in the **Content** table to take the other server's file by hand. A [Link library](Links.md#versions) keeps this server's own file the same way, whatever the direction.
* **A copy is kept above all else.** A download interrupted while replacing a file puts the old file, its subtitles, artwork, and `.nfo` back on the next run. A download that does not match the size the source reported never replaces a file that is already here.
* **A connection that does not answer holds only its own files.** Deletions are still settled for the connections that answered. The same goes for a connection whose library filter names a collection it does not have.
* **A scan that would delete most of a large table stops.** A listing that would take out more than half the rows of a table of 50 or more is taken as a cut short answer, and nothing is deleted.
* **A full disk does not stop deletions.** Files waiting to be deleted are deleted before the run gives up for lack of space.
* **Leftovers are cleared.** A half copied download left in a library folder is deleted after a day, and the **Clean temporary folder** task clears what failed downloads left in the temporary folder.

## Deleting From the Sync Table

**Delete** in a row's details, or **Delete local file** on the toolbar for the selected rows, deletes the file from disk, or moves it to the recycling bin when that is on. A dialog asks first. For one file it is titled **Delete file** and shows the file's poster and name. For several it is titled with the count, such as **Delete 3 items**.

The row stays as Ignored, so the next run does not download it again. Queue the row to download it again.

## Library Refresh

After a **Sync content** run that downloaded or deleted files, or an announcement that downloaded, moved, replaced, linked, or deleted a file, Jellyfin refreshes only the folders that differ, the same way its library monitor reports a change it saw. A run that touched more than 250 folders, such as a first run that copies a whole library, runs one full library scan instead. So does a run into a library Jellyfin has not scanned since it was empty, since Jellyfin does not record an empty library's folder. A file that arrives through an announcement queues a library scan in that case.
