# Links

A library mapping can hold a source's files as links instead of full copies, so a library is available on this server without storing its files twice.

A link is a small `.strm` file written where the copy would have gone. It appears in the library at once, uses almost no disk, and plays by streaming the file from the source through Zooid on both servers. Each play crosses the network, unless the file is in the [link cache](#the-link-cache).

!!! info "Both servers run Zooid"
    Links need Zooid on the source and on the linking server, joined as a connection. A source that does not allow linking for the linking server never streams a link, and files in a mapping set to **Link** wait until it does.

## What a Link Is

| Term | Meaning |
| :--- | :--- |
| Source | The server that holds the real file |
| Linking server | The server that holds the link. Its library mapping's **Storage** is **Link** |
| Link | A `.strm` Zooid wrote for a source file. A `.strm` a user made is never a link |

A link is one hop. No `.strm` on a server, one of its links or one a user made, is ever copied, linked, or announced to another server, so a link is never passed on to a third server.

The `.strm` holds one line, an address on the linking server itself:

```text
http://127.0.0.1:{port}{base URL}/zooid/videos/{id}?k={secret}
```

A song's link holds `/zooid/audio/` in place of `/zooid/videos/`.

A content scan gives each link the current address, in the `.strm` and in Jellyfin's library, such as after Jellyfin's port changes. Run **Sync content** to do it right away.

No credential for the source is ever written into a file. When someone presses play, the linking server asks the source whether the play is allowed, then streams the file from the source with seeks passed through as byte ranges. Direct play, direct stream, and transcoding all work on the linking server, and the client never sees the link's address.

## Setting Up

### On the Source

On the **Connections** page, open the connection for the linking server. Its **Direction** must be **Push** or **Sync**. **Allow linking** shows only for those two, since a Pull connection only gives this server things to read. The file must also sit in a library listed under **Offered libraries** for that connection.

* **Allow linking** lets that server stream files from here for libraries it maps as Link. It is off until you turn it on.

With **Allow linking** on, these appear:

* **Link streams at once** sets the most streams that server may run at once. 0 is no limit.
* **Compatibility mode** is **Disabled** or **Enabled**. **Enabled** lets that server stream links from here for its clients that send no token. See [Compatibility Mode](#compatibility-mode). The default is **Disabled**.
* **Honor remote bitrate limits** refuses a version above the **Plays as** user's **Maximum remote streaming bitrate**, since the limit is checked against the original, also when the source converts it. A film held in several versions still plays in a smaller version. See [Versions](#versions).
* **Link speed (Mbps)** caps each link stream and each link cache download to that server. 0 is no limit.
* **Scheduled link speed (Mbps)** applies during the scheduled hours set under **Settings > Bandwidth**, while **Scheduled speed** is on there. 0 is no limit.

Each speed is shared by everything sent to that server for one viewer, however many requests a player splits its reading into. Cache downloads for a viewer share a speed of their own. Each speed allows a burst of three seconds of data, so playback starts quickly.

Save the connection. The source then lists the `Link` feature to servers that ask what it offers.

### On the Linking Server

Map the source's libraries under **Library mappings** on its connection on the **Connections** page. Then open the **Storage** page, select the source's tab when there are several, select a library, and set its **Storage**:

* **Copy** downloads each file and follows that server, so a file it deletes is handled by **Removed files** here. This is the default.
* **Link** writes a `.strm` that streams from any server that holds the file and allows linking.

Links are written by **Sync content** like any other file, with the same **New files** approval and the same library filter. A link has the copy's name with only the extension swapped, so `Film (2020) - 4K.mkv` on the source becomes `Film (2020) - 4K.strm`. When the source sends live changes, a file added there is linked as the change arrives, one link for each version, without waiting for a run.

Video and songs are linked, meaning movies, episodes, videos, music videos, trailers, and music. Audiobooks, books, and anything else in a Link mapping is copied, since Jellyfin sends an audiobook's `.strm` to the player as a plain file. A file already copied stays a copy when its mapping changes to **Link**.

### Songs

A song is linked only when the library here is a **Music** library. In any other type of library it is copied.

* **Details.** Jellyfin reads a song's artist, album, and track number from tags inside the file, which a `.strm` does not have. The linking server takes them from the source about 20 seconds after the link is added, then has Jellyfin fill in the album from its songs.
* **Cover.** The cover inside a song is taken from the source while **Take link images from the source** is on.
* **Volume leveling.** A song takes the value its source measured. Jellyfin cannot measure one through a link.
* **Lyrics.** Lyrics inside a song's file do not show on its link.
* **Limits.** All the songs one viewer plays count as one stream, so an album plays through under a limit of 1.

!!! tip "When the source does not allow linking"
    Files added to a Link mapping wait, and the server log says the source does not offer links. Once the source allows linking, the next scan links them.

## Who the Source Streams As

The source never learns who is watching on the linking server. No username crosses between servers.

* **A viewer ID.** For each viewer, the linking server sends a 32 character hash of the user's ID salted with the connection's server ID. The same user gets a different viewer ID on each source, and the source cannot turn it back into a user. The source uses it only to count streams.
* **The client type.** Playback reports carry the kind of client playing, such as Android TV, to name the session on the source.

The source checks every play against its own **Plays as** user for the linking server:

1. The **Plays as** user on that connection's editor, when one is set.
2. Otherwise the **Plays as** user under **Settings > This server**. Selecting **Default** on a connection uses this one.

That user must exist, be enabled, be able to see the item including its parental rating, and be allowed to play media. A download also needs that user's download permission. These are the source's own rules, checked on every play.

!!! warning "No Plays as user"
    With **Plays as** set to **None** under **Settings > This server** and **Default** on the connection, the source checks only that the file is in an offered library. Any viewer on the linking server can stream it, no bitrate limit applies, and playback does not show on the source.

## Compatibility Mode

Some players fetch a stream with no token, even after the app signed in to ask for playback. JellyCon on Kodi and some Android players do this. The linking server cannot tell who such a request is for, so it refuses it on a link unless compatibility mode allows it.

With compatibility mode, a stream with no token that names the play session of a signed-in play reads as the user who pressed play. Jellyfin makes each play session at random when play is pressed. The stream works only while that user's permission to play the link lasts. See [Security](#security).

On the linking server, **Compatibility mode** is under **Settings > Synchronization > Content > Links**:

| Setting | A stream with no token plays |
| :--- | :--- |
| **Disabled** | Never. This is the default |
| **Cached only** | From the link cache only |
| **Enabled** | From the link cache, or else from a source that allows compatibility mode for this server |

A source allows it with **Compatibility mode** on its connection for the linking server. See [On the Source](#on-the-source). With **Enabled** here and **Disabled** on the source, that source's links act as **Cached only**.

A file in the link cache always plays from the cache. A file not yet cached is queued for the cache when such a stream is refused, as when play is pressed. The player is refused with "This player can play this item once it is cached on this server. Try again later." The cache keeps a file only once it is whole, so the first play of a large file waits for the whole download. **Cached only** needs the link cache on and **Cache this library's links** on for the library. See [The Link Cache](#the-link-cache).

## Limits

### On the Source

The source counts a stream from the first request until 90 seconds after the last one ends, so pauses and seeks never count twice. Each viewer and item is one stream, and all of a viewer's songs are one stream. A link cache download counts as no stream, and a media probe counts as none either.

* **Link streams at once** limits all the streams one linking server holds. A play past it is refused with "the source allows *n* link streams at once and all are in use".
* The limit is checked when play is pressed, and again under one lock as the stream opens, so two plays at the same moment cannot pass it together. The play that loses fails over to another server that holds the file, as in [When the Source Cannot Stream](#when-the-source-cannot-stream).
* The source sends one linking server at most two link cache downloads at once.
* A media probe may read at most 512 MB of one file each hour from one linking server. Past that the source answers `429`, so the probe cannot be used to copy files around the stream and speed limits.

### On the Linking Server

Under **Settings > Synchronization > Content > Links**, the **Link streams** table sets what this server takes:

* **All servers** is the most links this server streams at once, in all. At that limit a play is refused until one ends.
* **From** *server* is the most links this server takes from that server at once. A row appears for each connection this server pulls from with a library mapped as Link.

0 is no limit. A play counts from its first read until 90 seconds after its last. A server at its **From** limit is passed over for the next one that holds the file.

## Choosing a Server

A link streams from the server that won its file in sync. When other connections this server pulls Content from map the folder the link sits in, they can stand in for it. A connection is asked for the file at the matching path there, with the same checks as the link's own server. It is used only when it allows the play and its file is the same size.

Every answer from a source carries the **Reader rating** that source gives this server, **None**, **Low**, **Medium**, or **High**. The rating is set on the source, in the connection editor for this server. This server remembers the rating from each source's last answer, and takes **Medium** until a source answers.

### When Every Source Rates This Server Medium

1. The link's own server is asked first. If it allows the play and is idle, it streams.
2. If it takes more than two seconds to answer, the others are asked alongside it, and the first to allow the play wins.
3. If it allows the play but is busy, the first idle server down the **Connections** list that holds the same file takes the play. With none idle, the best score below takes it. A server counts as idle when it streams nothing, converts nothing, and is fast enough for the file.
4. If it refuses, cannot be reached, or is full, the first idle server down the list that allows the play takes it, else the best score below.

### When Any Source Rates It Otherwise

This also applies whenever a connection keeps the file in its pool cache. A holder is scored without being asked. See [Playing From a Holder](Depots.md#playing-from-a-holder).

Every server that holds the file is asked at once, and each that allows the play is scored:

1. **Rating.** **High** scores 9, **Medium** 6, and **Low** 3. A server that rates this one **None** is used only when no other server allows the play.
2. **Rank.** The top connection in this server's **Connections** list scores 3, the second 2, and the rest 1.
3. **Work.** An idle server scores 6, less 2 for every stream it sends and every file it converts, for anyone. A server with no streams free is left out.

The highest score streams. A server whose **Link speed per viewer** is below what the file needs comes after every server that is fast enough. A tie goes to the less busy server, then the link's own, then the one with more streams free, then by server ID. Since rating points outweigh rank, a source that lowers its rating of this server hands its plays to the others.

### When Converted Files Are Wanted

With anything picked in the [**Video profile**](Content.md#on-the-server-that-copies), servers that hold a converted copy of the same original, or that convert, take part too. Downloads and streams share these steps:

1. **The same settings.** A copy converted with the settings wanted here comes first, so no server converts the file again.
2. **Converting.** Next comes a server that has the original and converts.
3. **Fallback.** When no server has or makes the format, this setting picks between the files there are, the original among them:
    * **Closest** takes the file with the fewest parts outside the profile. The container, video codec, HDR, resolution, bitrate, audio codec, and channels each count once. A file with the right video and container but other sound is closer than one where nothing fits.
    * **Highest quality** takes the file with the highest bitrate.
    * **Smallest file** takes the smallest file.
    * **First available** takes whatever the server highest in the **Connections** list has.
4. **Score.** The rating and rank above decide between equals. Work counts toward the score of a stream. A download can wait, so work only breaks its ties.

A converted copy takes part only when it was made from the very original this server follows, which its record proves with the original's size. With nothing picked and no limit set, no converted copy ever takes part. See [Converted Downloads](Content.md#converted-downloads).

### When It Happens

* **When play is pressed.** A server that cannot be reached, is full, or refuses is passed over before playback starts.
* **When the stream opens.** A server that fails or refuses between pressing play and the first read is passed over before any of the file is sent. Later reads of that playback stay on the server that stood in.
* **Partway through.** When a server drops the stream, or sends nothing for 30 seconds while the player waits, the rest is asked for again from where it stopped, from the same server first and then from another that holds the same file. The player gets one unbroken file. This is tried up to three times for one read.

A server that did not answer is passed over for the next minute while another can play the file, so only the first play after a server goes down waits on it. A server is given 15 seconds to answer. When no other server can play the file, a server passed over this way is asked after all.

The server that stood in sees the playback as its own. It shows the session, records the play, applies its own limits, and may control the viewer. Each server applies its own rules, so a viewer one source refuses, such as for a parental rating, plays from another that allows them.

When no server allows the play, the refusal is the first reason given, followed by the others tried, such as `(also tried source-b)`. The link file itself never changes, and the next play starts again from the link's own server.

## Versions

When the source holds a film in several versions, such as `Film (2020) - 4K.mkv` and `Film (2020) - 1080p.mkv`, a Link mapping links every one, and Jellyfin on the linking server shows them as one film with a version to choose. A Copy mapping copies the first version only.

Pressing play asks about every version. The versions refused, such as one above the bitrate limit, are left out of what the player is offered, and the film plays in a version that is allowed. The play is refused only when no version is allowed, with the reason for the first.

* Two versions that differ only by extension would be the same link, so only the first is linked.
* A version outside the mapping's root folder, or left out by a blacklist, is not linked.

## What Gets Written

### The .strm

One line with the link's address. It is written again when it is out of date, such as after this server's port or base URL moves, and when it is deleted. A `.strm` at that path that points somewhere other than Zooid is left alone, and its row shows why.

### The .nfo

An `.nfo` with the same name, from the source's details. It holds the title, original title, year, dates, plot, tagline, parental rating, runtime, genres, studios, tags, and ids such as IMDb, TMDB, and TVDB. For an episode it adds the show, season, and episode number. Jellyfin reads it, so the link is identified as the film or episode it is rather than by its name.

A comment near the top reads "Written by Zooid for a link". Only an `.nfo` with that comment is ever replaced.

* An `.nfo` already there that Zooid did not write is left alone.
* Deleting the comment line keeps your own edits.
* An `.nfo` you delete is not written again.

While Zooid's `.nfo` is in place, a full metadata refresh in Jellyfin can put edits made on this server back to the source's values. Delete the comment line, or the `.nfo`, to hand the metadata to Jellyfin.

### Subtitles

With **Include companion files** on, external subtitle files are downloaded beside the link, as for a copy. Subtitles inside the file are listed from the link, and Jellyfin extracts or burns them in by reading the file through the link.

### Media Info

Jellyfin never probes a `.strm` during a scan. The source already holds the file's runtime, container, streams, attachments, and chapters, so Zooid asks the source for them about 20 seconds after the library adds the link and saves them on the link. It checks again later and asks again if a library scan saved over them, up to three times.

The link's media info shows the size of the source's file, as the link check last recorded it, not the size of the `.strm`.

When the source cannot give the media info, the file is probed through the link instead. The probe may read up to 256 MB of a file, which is far less than a film. Every **Sync content** run gives any link still without media info the source's. A link whose file differs in size on the source is given the source's media info again on that run.

### Trickplay and Chapter Images

Jellyfin makes neither for a `.strm`. With **Take link images from the source** on, which is the default, a link takes the trickplay tiles and chapter images its source made. A source that made none has none to give.

* **Trickplay** works whatever the linking server's library says. Zooid lists a link's trickplay images in the item's details itself, since Jellyfin leaves them out for a `.strm`.
* **Chapter images** are kept only while chapter image extraction is on for the linking server's library. With it off, Jellyfin drops them on its next refresh of the item, and **Sync content** logs a warning naming the library.

## When the Source Cannot Stream

A source that is down, at a limit, or refusing hands the play to another server that holds the same file. See [Choosing a Server](#choosing-a-server). When no server can, the player shows the reason. See [Troubleshooting](#troubleshooting).

A link whose file is in the link cache plays from the linking server and asks no source.

## Playback on the Source

Playback of a link shows on the source as a live session under the client name `Zooid`, with the linking server's Zooid version, for the **Plays as** user. The session is named after the connection and the client type, as in `source-b (Android TV)`. From the source's dashboard:

* The session shows no controls. Only the linking server controls its own viewers, from its own dashboard.
* The activity log and playback plugins on the source see the play.
* Stopping updates played state, play count, and resume position for the **Plays as** user through Jellyfin's own rules.

The session always shows as Direct Play or Direct Stream. The source only sends the file, and any transcode runs on the linking server.

Progress is reported at most every 30 seconds, and at once on a pause or resume. A stop report that fails is tried twice more. If no report arrives for ten minutes, the source stops the playback. The session leaves the source's dashboard 20 minutes after its last report. Nothing the source does to the session reaches the viewer, so the source's housekeeping never stops someone watching elsewhere.

A link that plays from the link cache does not show on the source, since the source sends nothing for it. With no **Plays as** user, nothing shows on the source.

## Downloading a Link

Jellyfin's **Download** button on a link saves the file the link stands in for, under the copy's name. `Film (2020) - 4K.strm` downloads as `Film (2020) - 4K.mkv`. The `.strm` itself is never sent.

* **The user needs download permission on the linking server**, along with everything a play needs there.
* **A cached file is the linking server's own.** It downloads from the cache under the linking server's rules alone. The source is not asked.
* **Any other file needs the source too.** The source's **Plays as** user needs download permission as well as everything a play needs. Another server that holds the same file is asked when the link's own server cannot send it, as for a play.
* **A refused download ends with `403`** and the reason, before any of the file is sent. A browser shows only that the download failed.
* **A download from the source counts as a stream** on both servers while it runs, so the stream and speed limits apply.
* **A download can be resumed.** A request for a byte range gets that range.

## The Link Cache

A link can keep a full local copy of its file in the link cache. The `.strm` never changes, so Jellyfin and players notice nothing when a file is cached or dropped. While a link's file is in the cache:

* It plays from the linking server, under the linking server's own rules. The source is not asked, its limits do not apply, and the link plays while the source is down.
* Playback is not reported to the source.
* The **Content** page shows its row as **Linked (cached)**, and the **Content** table on the **Storage** page shows **Cached**.

The cache is one folder with one size limit, whichever servers its links stream from. It is off until it is given a size. A pool cache can take part of that size. See [Depots](Depots.md#the-pool-cache).

### What Is Cached

* **A link someone plays.** Pressing play queues the file, so a resume or a second watch is local.
* **Episodes ahead.** The episodes after the one a user starts, in order and across a season's end, up to **Pre-cache episodes**. Specials are passed over.

Files download one at a time in the background, from the link's own server only. The source's **Link speed (Mbps)** applies, and so does this server's own download speed and schedule, which cache downloads share with Content downloads and pool fills. A download passes the source's checks, counts as no stream, and is held to two at once by the source. A file is kept only once it is whole and the size the source reports.

* A file of unknown size, or larger than **Cache size**, is never cached.
* A file someone is playing is never dropped to make room.
* A file whose size differs on the source leaves the cache. When the source announces a change to the file, the cached copy is dropped even at the same size. The next play caches the file again.

### Settings

On the linking server, under **Link cache** in **Settings > Synchronization > Content**:

* **Cache size** is the most disk the cache may use across all servers. **Off** empties the cache.
    * **Use all available space** takes what the cache holds plus what is free on its disk, less **Minimum free space (GB)**.
    * **Use up to a fixed amount** takes **Fixed amount (GB)**. 0 uses all available space.
    * **Use a percentage of available space** takes **Share of available space (%)** of that same room.
* **Cache location** is where cached files are kept. Empty uses Jellyfin's cache folder. The cache keeps its files in a `zooid-links` folder of its own there. A location inside a library is not used, and the default is used instead.
* **Cache retention (days)** drops a file this many days after it was last played, or after it was cached if it was never played. 0 keeps it until the space is needed. The default is 30.
* **Pre-cache episodes** is how many episodes are cached ahead. The default is 2.
* **Removal order** decides which file is dropped first when the cache is full. The choices are **Last played, longest ago first**, which is the default, **Oldest in the cache first**, **Newest in the cache first**, and **Largest first**.

The **Pool cache** settings below them give part of **Cache size** to whole titles held for other servers. See [Depots](Depots.md#settings).

Below them the page shows how many files are cached, how much of the size is used, how many wait, and where they are kept. **Delete cached files** deletes every cached file. Links keep playing from their sources.

In a library's side panel on the **Storage** page, with **Storage** set to **Link**:

* **Cache this library's links** lets that library's links into the cache. It is on by default.

In the **Content** table on the **Storage** page, **Remove from cache** drops the selected cached links' files. Their links keep playing from their sources.

### Upkeep

Every **Sync content** run drops files whose link is gone or became a copy, whose library does not cache its links, whose size differs from the source's, or that the link check found the source will not stream. It then applies retention and the size limit.

The cache is kept across restarts. At startup, downloads cut short and files the cache has no record of are cleared, and whole cached files are kept. Only the cache's own files are ever deleted from its folder.

## The Link Check

Every **Sync content** run asks each source about the links that stream from it. A link whose file is gone, or whose source does not allow linking, shows on the **Content** page as **Errored** with a reason starting with `Link check:`, before anyone presses play. The `.strm` stays, and the row is settled again on the first run where the source can stream the file.

A source that cannot be reached flags nothing, since play falls back to another server and the next run checks again. The check also keeps each link's recorded size current, which is how another server's copy is recognized as the same file.

## When the File Is Gone

A link holds nothing a download would bring back, so **Removed files** does not apply to it. When the server a link streams from says the file has left it, through live changes or on a scan, the other servers this one pulls from are asked whether they hold the file at the matching path. The link moves to the first that does, in the order of the **Connections** list. When none does, the link is deleted:

* The `.strm` goes, with every file beside it under the same name, which means its `.nfo`, subtitles, images, and trickplay.
* Each folder this leaves holding nothing but files Zooid wrote goes too, up to the root folder.
* Nothing goes to the recycling bin, and nothing waits for approval, whatever **Removed files**, **Enable recycling bin**, and **Remove empty folders** say.

A source that could not be asked, or that could not read the file, has none of its links deleted.

## Turning Links Into Copies

A link becomes a full copy in three ways:

* **Keep a copy** on the **Content** page's toolbar for the selected rows, or **Download** in a link's details. These are queued at once, whatever **New files** says. When any of them is cached, a **Sync content** run starts at once to move it into place.
* **Always keep**, in a Link library's side panel on the **Storage** page. Picked shows and films, every version included, are full copies instead of links.
* Setting the mapping's **Storage** back to **Copy**.

The run moves the link's cached file into place when the cache holds the whole file, and otherwise downloads the copy. The `.strm` is deleted only once the copy is in place, so the link keeps playing until then. Zooid's `.nfo` and the subtitles stay beside the copy.

### Turning Copies Back Into Links

Removing an **Always keep** pick turns its copies back into links on the next sync. A copy kept with **Keep a copy** or **Download** stays until you select it in the **Content** table on the **Storage** page and choose **Turn back into links**. A sync run starts at once, checks that the source still has each file, writes the link, and moves the copy into the link cache. When the cache is off or cannot hold it, the copy is deleted.

A copy an **Always keep** pick covers is skipped, with "an Always keep pick covers it. Remove the pick on the Storage page instead".

## Matching Across Servers

Every sync type that matches by path matches when one server holds `Film.mkv` and the other `Film.strm`:

* On the linking server, a path that finds no file finds the link standing in for it. A real file at that path always wins.
* When another server reads the linking server's items, it asks which ones are links and matches each by the file it stands in for. Another server's links are never copied or linked as content.

## Security

* **Every call between the servers is signed** by the connection. The source answers only a connection it accepted, and refuses a connection that is off. The source decides who called from the signature, never from a server ID the caller names.
* **The link's address only answers the linking server itself**, from and to its own loopback address. A request carrying `X-Forwarded-For`, `X-Forwarded-Host`, `X-Forwarded-Proto`, `X-Real-IP`, `Forwarded`, `Via`, `X-Original-For`, `X-Original-Host`, or `X-Original-Proto` is refused, so a reverse proxy on the same machine cannot reach it. A router's port forward or a Docker published port arrives on another address and never reaches it.
* **Each link carries a secret** derived from its id and a key only this server holds, so a link cannot be guessed from its id. The key is `zooid-link.key` in Jellyfin's data folder, readable by the server's account only.
* **Only a viewer the source allowed can be read for.** A user is recorded when a source allows them at play, or when they press play on a cached link. A stream request on a link must come from a user who holds that permission. A subtitle or attachment request with no user, which is how players such as webOS ask, is read while a viewer is playing the link and refused otherwise. A permission nobody uses expires after two minutes, and once in use it lasts an hour after the last read.
* **A stream with no token needs compatibility mode.** With it on, such a stream is read as the user whose play opened the play session it names, while that user's permission lasts. A play session Jellyfin did not give a play the source allowed opens nothing. See [Compatibility Mode](#compatibility-mode).
* **The address never reaches a client.** It is cleared from playback info and from every item response. Jellyfin's file route refuses links.
* **Direct play streams for the viewer.** With **Stream direct play of links per user** on, which is the default, Zooid streams a direct play on Jellyfin's own route for the signed in user who pressed play. Transcodes, subtitle extraction, and the media probe read through the loopback address.
* **A cached link follows the linking server's rules only.** Any user there who can see the item can play it, including one the source would refuse, and it plays after the source turns off **Allow linking** until the next **Sync content** run drops the file. Turn off **Cache this library's links**, or use **Delete cached files**, where the source's rules must always apply.

## Troubleshooting

When no server allows a play, the player shows `This item streams from another server, which refused:` followed by the reason.

| Reason | What to do |
| :--- | :--- |
| linking is not allowed for *server* here | Turn on **Allow linking** on the source's connection for the linking server, with **Direction** set to **Push** or **Sync** |
| the file is in a library the source does not offer you | Add the library to **Offered libraries** on the source's connection for the linking server |
| the account you play as on the source is missing or disabled | Fix the **Plays as** user on the source |
| the account you play as on the source cannot see this item | Give the **Plays as** user the library, or a parental rating that allows the item |
| the account you play as on the source may not play media | Turn on media playback for the **Plays as** user on the source |
| the account you play as on the source may not download media | Turn on downloads for the **Plays as** user on the source |
| the file's bitrate is above the *n* Mbps the source allows your account | Raise the **Plays as** user's remote bitrate limit on the source, or turn off **Honor remote bitrate limits** |
| the source allows *n* link streams at once and all are in use | Wait, or raise **Link streams at once** on the source |
| This server is already streaming *n* links, the most it streams at once. | Wait, or raise **All servers** on the linking server |
| This server is already streaming *n* links from *server*, the most it takes from it. | Wait, or raise **From** *server* on the linking server |
| the file is no longer on the source | The link moves to another server that holds the file, or is deleted |
| the item is a link on the source, not a file | The source holds a link too. A link is never streamed from another link |
| *server* could not be reached | The source is down or unreachable from the linking server |
| *server* was slow to answer | The link's own server took too long and no other server allowed the play |
| the source answered *status*: *text* | The source would not check. `403` means it refused the call, such as when the linking server's connection is off there or the signature does not match. `426` means the two Zooid versions share no protocol |
| the server this link streams from is no longer set up here | The source's connection was deleted or turned off on the linking server |
| … (also tried *servers*) | Each server listed holds the folder but refused, was unreachable, had no file at that path, or had a different file there |
| the file is not on this server | Shown for a server tried in place of the source, which has no item at the matching path |
| its copy of the file is a different size | Shown for a server tried in place of the source, whose file at that path differs |
| this server does not let you play this item | The user may not play the item on the linking server |
| this server could not tell who is playing | The request carried no signed in user |
| press play again, so this server can ask the source | The client streamed without asking for playback first, or with no token. See [Compatibility Mode](#compatibility-mode) and [Limitations](#limitations) |

A player with no token under compatibility mode is told "This player can play this item once it is cached on this server. Try again later." when the file is not cached yet and its source does not allow compatibility mode here, or this server is set to **Cached only**. The file is queued for the cache.

A refused download says "This server does not let you download this item" when the user lacks download permission on the linking server.

A link row that errors on the **Content** page says why:

| Reason | Meaning |
| :--- | :--- |
| Link check: *reason* | The last **Sync content** run found the source cannot stream the file. See [The Link Check](#the-link-check) |
| A full copy is already at *path*, so no link is written beside it | A real file has that name |
| Another source file would link to *path*. Two source files differ only by their extension, so only one of them can be linked | Only one of two versions that differ by extension is linked |
| A .strm that Zooid did not write is already at *path*, so it is left alone | A `.strm` there points somewhere other than Zooid |
| *path* is outside every mapped library, so no link is written there | The path escapes the mapping's root folder |

The link cache logs why a file was not cached:

| Log line | Meaning |
| :--- | :--- |
| Did not cache *file*: its size on the source is not known | The link check has not recorded the file's size yet |
| Did not cache *file* (*size*): the link cache has no room for it | The file is larger than **Cache size**, or what is left may not be dropped |
| Did not cache *file*: '*server*' answered *status* | The source refused the download, such as with linking off, or was already sending two |
| Did not cache *file*: what '*server*' sent was not the size of the file, or the file changed there meanwhile | The download was cut short or the file differs. It is tried again when next queued |

## Limitations

* **A source must be up.** A link cannot play while its source is unreachable, unless another server it pulls from holds the same file or the file is in the link cache.
* **Clients must ask before they stream video.** Clients that open a video stream without first asking Jellyfin for playback are refused on links. Jellyfin's own apps ask first. Some DLNA renderers and external players do not. A client that asks first but streams with no token plays only with [Compatibility Mode](#compatibility-mode).
* **Two viewers transcoding one link at once** are both checked by the source, but their reads count under the viewer seen most recently, since Jellyfin's ffmpeg reads a link without saying who for. Direct play is streamed, counted, and limited for each viewer. Turn off **Stream direct play of links per user** for a player that cannot direct play links with it on.
* **Converting on the source is optional.** A link streams the file as it is unless both servers use [converted streams](Content.md#converted-streams). A version over the bitrate limit is refused either way. The linking server can still transcode.
* **Trickplay and chapter images** are only what the source made, and need **Take link images from the source** on.
* **Only video and songs are linked.** Audiobooks and books in a Link mapping are copied, and so are songs outside a **Music** library.
