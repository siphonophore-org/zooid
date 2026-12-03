# Sync Types

Zooid syncs three types between connected servers, which are Content, Metadata, and People.

| Type | Matched by | Live with Push or Sync | Details |
| :--- | :--- | :--- | :--- |
| Content | File path under the library's root folder | Added files, files rewritten in place, and files that leave the library | [Content](Content.md), and [Links](Links.md) for libraries that stream instead of copy |
| Metadata | File path | Edits and provider work, by stamp | [Metadata](Metadata.md) |
| People | Name | Edits and provider work, by stamp | [People](People.md) |

Content, Metadata, and People each have their own tool, **Content**, **Metadata**, and **People**, with that type's table. A tool shows while its type is on. Live changes show in the **Queue** tool. See [Live Changes](LiveChanges.md).

## Scheduled Tasks

Two scheduled tasks do the work. Each runs every 6 hours by default, and each reads from every enabled connection whose **Direction** is **Pull** or **Sync**.

* **Sync content** scans every source for added, edited, and missing files, downloads what is queued, handles files gone from a source, reads what each connection's pool cache holds, then syncs collections. It does nothing while **Enable content sync** is off.
* **Sync information** scans and applies Metadata, then scans and applies People. It runs only the types that are on, and does nothing while both are off.

A scan that fails skips the apply that follows it, and the task still runs its other steps before it shows as failed. A source that cannot be reached is skipped for that run, and the others still run.

Two daily housekeeping tasks, **Empty recycling bin** and **Clean temporary folder**, tidy up after them. On a holder, **Fill pool cache** runs daily at 6:00 and fills the pool cache, up to **Files per run** and **Size per run (GB)**. See [Depots](Depots.md#how-fills-run).

A task is listed under **Dashboard > Scheduled Tasks** only while a sync type it serves is on. **Sync content** and **Empty recycling bin** need Content, **Sync information** needs Metadata or People, and **Clean temporary folder** needs any of the three. **Fill pool cache** needs Content and a pool share. They come and go with the sync types without a restart.

## Connections and Rank

Every sync runs over a connection. See [Connections](Connections.md).

* A connection's **Direction** is **Pull**, **Push**, or **Sync**. **Pull** reads from that server on a schedule. **Push** sends changes made here as they happen. **Sync** does both.
* The scheduled tasks read only from connections set to **Pull** or **Sync**. Live changes go only to connections set to **Push** or **Sync**.
* A server takes a live change only from a connection it has set to **Pull** or **Sync**.

A connection's Rank is its place in the **Connections** table, where 1 is the highest. Set it with **Rank** in the connection's editor. Every scan reads its sources in Rank order, and Rank decides who speaks for an item whenever stamps do not. See [Several Servers](#several-servers).

## The Sync Table

Each row is one item and its status, such as **Synced**, **Queued**, **Errored**, or **Ignored**. Filter the table by status. Select rows to act on them together from the toolbar. **Ignore** keeps a row from syncing, and **Queue** marks it to sync on the next run.

Select a row to open its details in a sidecar that slides in from the trailing edge. Its title and close button stay at the top, and its buttons, such as **Ignore** and **Queue**, stay at the bottom. The details scroll between them. They show what was found on the source and what happens next. A Metadata or People row compares the source and this server in a table, with an **After sync** column. A changed row is marked, and **Show only changes** hides the rows that match.

An action that deletes something asks first, in a small dialog whose title names the action and its target. Deleting one file shows **Delete file** with the file's poster and name.

| Sync table | Item details |
| :---: | :---: |
| ![Sync table](screenshots/Sync%20Table.png) | ![Item details](screenshots/Item%20Detail.png) |

## Several Servers

A server can pull from one source, pull from several ranked sources, sync with one server, sync with several, and sync with servers that have connections of their own that it has never heard of. The same rules cover all of them.

**Who is heard.** When more than one server holds the same thing, one of them speaks for it on each scan. Metadata and People each have a **Precedence** setting in **Settings**.

| Setting | Who speaks |
| :--- | :--- |
| Newest | The server that holds the newest stamp for it, wherever it ranks. Rank decides only when stamps cannot, such as when no stamp exists, two servers hold the same stamp, or a server's stamps cannot be read |
| Ranked | The highest ranked connection that holds it, whatever the others hold. A lower ranked connection only speaks for what the ones above it do not have |

Content has no **Precedence** setting. Rank and the server a file first came from decide which connection supplies it, and each library mapping's **Version rule** decides which version of a title it keeps. See [Content](Content.md#servers-that-sync-with-each-other).

| Type | How the newest change is known |
| :--- | :--- |
| Metadata, People | Each hand made edit is stamped with the server that made it and when. A copy carries the stamp of the edit it came from, so a copy never looks newer than its original. Provider work carries no stamp, so any stamped edit beats it |

**One hop.** A server announces the changes made on it, and never passes on one it received. A hint must name the connection that signed it as its origin and as the maker of its stamp, and a server refuses any other. A change reaches every server that syncs with the server it was made on as it happens. A server further away takes it on its next scan of a server that has it, still stamped with where it was made.

**No loops.** A change cannot go round a ring of servers and come back:

* Only the server a change was made on announces it.
* Applying a change raises no announcement.
* A server offered a change it already holds, or an older one, writes nothing.
* Something announced more than ten times in ten minutes, each time right after it was applied here, is held, and the scheduled scan carries it. A file that leaves the library is never held.

**Self correcting.** Announcements are a shortcut. The scheduled scan compares everything with every source and settles whatever an announcement missed, including a change made on the server every other server ranks last.
