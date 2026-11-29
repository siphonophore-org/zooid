# People Syncing

People syncing copies each person's biography, provider ids, and images from the connections this server pulls from onto the person of the same name here.

A connection carries people only while **People** is on under **Sync types** in its editor. With it off, no scan reads people from that connection, and no live change about a person goes to it or comes from it. See [General](Connections.md#general).

## Settings

![People settings](screenshots/settings/People.png)

People settings live under **Settings > Synchronization > People**.

* **Enable people sync** turns people syncing on. It copies each person's biography and images, matched by name.
* **Precedence**, under **Several servers**, chooses which server is heard for a person that several servers know, either **Newest**, the one whose edit is newest, or **Ranked**, always the highest ranked connection. See [Several Servers](SyncTypes.md#several-servers).
* **Images** syncs each person's photo, along with any backdrops a person carries.
* **Enable metadata provider**, under **Metadata provider**, lets a library fill people from the connections this server pulls from, where Zooid is on in its metadata or image fetchers. It is on by default and works only while **Enable people sync** is on. See [Metadata Provider](MetadataProvider.md).

## Images

When a person's images differ from the source, this server downloads the full source set for that image type, then replaces its own set for that type with it. If a download fails, the existing images are kept and the row is marked **Errored**. That matters most for backdrops, where a person can hold several. Replacing the whole set stops the next library scan from picking up a leftover backdrop and bringing the difference back.

A scan tells whether an image differs from the tag the source gives it, which moves whenever the source writes the image again. Once an image here has been matched to the source's, an unchanged tag means no change, and a different tag means the image is fetched. An image that has never been matched is compared by file size, so images already on both servers are matched without being downloaded.

**Refresh parallelism** and **Deep image verification** apply to Metadata and People and live under **Settings > Processing**. **Deep image verification** measures every source image on every scan and compares by size, which also catches an image file swapped on the source's disk before the source has noticed.

## Live Changes Between Servers

When a connection's **Direction** is **Push** or **Sync**, an edit to a person made here is announced to that server as it happens, and that server reads the person's details and images through the same code its scan uses. See [Live Changes](LiveChanges.md).

* A hand made edit travels stamped with this server and the time of the edit.
* Provider work travels marked as provider work with no stamp, so it never replaces a stamped edit on the receiving server. What this server's own Zooid provider filled from a source is not announced.
* A hint for a person who does not exist on the receiving server waits up to six hours there, and applies when the person arrives.

As with metadata, the newest stamp wins when two servers disagree, unless **Precedence** is set to **Ranked**, which a scan follows.
