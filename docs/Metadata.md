# Metadata Syncing

Metadata syncing copies item details and images from the connections this server pulls from onto matching local items.

A connection carries metadata only while **Metadata** is on under **Sync types** in its editor. With it off, no scan reads metadata from that connection, and no live change about an item goes to it or comes from it. See [General](Connections.md#general).

## Settings

![Metadata settings](screenshots/settings/Metadata.png)

Metadata settings live under **Settings > Synchronization > Metadata**.

* **Enable metadata sync** turns metadata syncing on. It copies titles, descriptions, ratings, and images.
* **Precedence**, under **Several servers**, chooses which server is heard for an item that several servers hold, either **Newest**, the one whose edit is newest, or **Ranked**, always the highest ranked connection. See [Several Servers](SyncTypes.md#several-servers).
* **Metadata** syncs core fields such as the title, overview, ratings, dates, and ids.
* **Genres** syncs each item's genres.
* **Tags** syncs each item's tags.
* **Studios** syncs each item's studios.
* **People** syncs who appears in each item. It is off by default. A full scan reads an item's cast only when no cast is stored for it, the source saved it since the last scan, or its other details differ from the last scan, since building a cast is most of the source's work. A live change always reads it.
* **Images** syncs item images such as posters, backdrops, and logos.
* **Folder items** also syncs shows, seasons, albums, artists, and collections. It is off by default.
* **Enable metadata provider**, under **Providers**, lets a library fill items from the connections this server pulls from, where Zooid is on in its metadata or image fetchers. It is on by default and works only while **Enable metadata sync** is on. See [Metadata Provider](MetadataProvider.md).
* **Enable media segment provider** lets Jellyfin's media segment scan copy intros, credits, and other segments from the same file on the connections this server pulls from. It is off by default and works only while **Enable metadata sync** is on. See [Media Segments](MetadataProvider.md#media-segments).
    * **Replace existing segments** replaces the segments another provider gave a file with the ones copied from a server, type by type. It is off by default.
    * **Remove segments no server has** removes the segments Zooid copied to a file when no server this one pulls from has any for it. Segments another provider made here always stay. It is off by default.
    * **Consolidate duplicate intros** shrinks intros that overlap to the part they share, so 0:00 to 0:30 and 0:05 to 0:45 become 0:05 to 0:30. It is off by default.
    * **Consolidate duplicate outros** shrinks outros that overlap to the part they share, the same way as intros. It is off by default.
    * **Consolidate other segments** joins overlapping segments of the same type, other than intros and outros, into one that covers both, so 1:00 to 1:30 and 1:05 to 1:45 become 1:00 to 1:45. It is off by default.

The library filter on the **Storage** page applies to metadata as it does to content.

## Images

When an item's images differ from the source, this server downloads the full source set for that image type, then replaces its own set for that type with it. Each type downloads to a temporary file first, so if a download fails, the existing images are kept and the row is marked **Errored**. The whole set is replaced because an item can hold several of them. A source with two backdrops over a local five has to take away the extra three files. Otherwise the next library scan picks them up again and the difference comes straight back.

A scan tells whether an image differs from the tag the source gives it, which moves whenever the source writes the image again. Once an image here has been matched to the source's, an unchanged tag means no change, and a different tag means the image is fetched. An image that has never been matched is compared by file size, so images already on both servers are matched without being downloaded.

**Refresh parallelism** and **Deep image verification** apply to Metadata and People and live under **Settings > Processing**. **Refresh parallelism** also sets how many requests a Metadata scan sends to a server at once, so lower it for a slow server. **Deep image verification** measures every source image on every scan and compares by size, which also catches an image file swapped on the source's disk before the source has noticed.

## Live Changes Between Servers

When a connection's **Direction** is **Push** or **Sync**, a metadata edit made here is announced to that server as it happens, and that server reads the item through the same code its scan uses, images included. See [Live Changes](LiveChanges.md).

* A hand made edit travels stamped with this server and the time of the edit.
* Provider work, such as metadata a provider downloads or images it refreshes, travels marked as provider work with no stamp. The receiving server applies it only where it holds no stamped edit and the item is not locked, so it never replaces curated values. What this server's own Zooid provider filled from a source is not announced.
* A hint for an item that has not arrived on the receiving server waits up to six hours there, and applies when the item arrives.

When two servers disagree, the newest stamp wins, unless **Precedence** is set to **Ranked**, which a scan follows. Each server remembers where and when every tracked value was last edited, and a copy carries the stamp of the edit it came from rather than the time it landed. Against a source that keeps stamps, a scan keeps a local value that was edited more recently than the source's, marks the row with that reason, and tells the other server to pull it. A source that answers that it keeps no stamps wins. When a source's stamps cannot be read, a local value that carries a stamp is left alone for that scan.
