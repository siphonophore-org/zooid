# Connections

A connection is two servers that accepted each other. Servers connect with a one time join code, or through an introduction from a server both are connected to. Every call between two connected servers is signed with keys Zooid makes itself, so no Jellyfin API key, password, or user crosses between them.

The **Connections** page shows count cards for **Connections**, **Waiting**, **Joining**, **Codes**, and **Blocked**, the **Use a code** and **Make join code** buttons, and one table of every server this one knows of. The table lists the connections in rank order, then what waits here, the joins this server started, and the blocked servers, each with its state: **Connected**, **Disabled**, **Waiting**, **Ignored**, **Joining**, or **Blocked**. Search finds a server by name, address, or fingerprint, and the state filter narrows the table. The page reads the cards and the table again every 15 seconds while the browser tab shows and no sidecar is open. Select a row to open it in a sidecar. [Setup](Setup.md) walks through a first connection.

| Connections | On a phone |
| :---: | :---: |
| ![Connections](screenshots/Connections.png) | ![On a phone](screenshots/Connections%20Phone.png) |

While this server has no address of its own, the page says "Add this server's address under Settings, This server, before you make a join code."

## This Server

**Settings > This server** describes this server to the servers it connects to. Select **Save** on its Save Bar after a change.

* **Fingerprint** is the short form of this server's ID, such as `K7Q2-M4XW-Z5R3`. Compare it with what the other server shows before you accept a join.
* **Role** is **Server** or **Depot**. A depot has no users. It stores files and ships them. See [Depots](Depots.md).
* **Server URLs** are the addresses other servers use to reach this one, the main one first. A join code carries the first one unless you name another, and a join or introduction hands all of them to the other server.
* **Plays as** is the local user that reads, plays, and downloads from other servers show under. Each connection can name its own user instead. See [Plays As](#plays-as).
* **Manager** is the one connection that may introduce this server without asking, and change its cache settings and connections from its own **Connections** page. Its introduction requests and introductions are accepted as they arrive. **None** leaves every one to you. See [Managing a Server](#managing-a-server).
* **Default offered libraries** are the libraries here offered to every connection that takes the default. A connection that joins takes it.

## Server IDs and Fingerprints

Zooid makes this server's identity the first time it needs one. The identity is a signing key, a key exchange key, and a random install marker, kept encrypted in Jellyfin's data folder.

* The server ID is a hash of the signing key. A server cannot claim an ID without holding its key.
* The fingerprint is the first twelve characters of the server ID. Both sides see the other's fingerprint in the table and in each sidecar.
* Resetting the sync database never touches the identity.

**Troubleshooting > Identity > Renew** makes a new identity, with a new server ID. Every connection must then accept this server again by hand, through a new join code or introduction.

## Join Codes

**Make join code** opens a sidecar that makes a code another server uses once to connect to this one.

![Making a join code](screenshots/settings/Join%20Code.png)

1. Optionally enter a **Server URL**, where the other server reaches this one. Leave it blank to use the first of **Server URLs**.
2. Leave **Accept on use** on to connect as soon as the code is used, or turn it off to accept the join by hand once it waits here.
3. Select **Make join code**, and hand the code shown to the other server's admin. The sidecar stays open so you can copy it.

A code starts with `zooid1.`. It names this server's ID, the address to call, and a one time secret. It works once and runs out after 24 hours.

**Codes**, in the same sidecar, lists the codes that have not run out, with when each expires, whether it accepts on use, and whether it was used. **Withdraw** a code to stop it working.

Making a code needs an address. Without a **Server URL** on the form or under **Server URLs**, the sidecar shows "Set this server's address under Settings first."

## Use a Code

**Use a code** opens a sidecar that connects to the server that made a code.

This server needs an address of its own under **Settings > This server > Server URLs** first, since the other server calls it back there.

1. Paste the code into **Join code**.
2. Turn on **Allow private network address** when the code's address is a loopback or LAN address.
3. Select **Join**.

| Message | What it means |
| :--- | :--- |
| Connected to *server*. | Both servers accepted each other |
| Waiting for the other server's admin to accept. | The code does not accept on use. The join finishes on its own once the other admin accepts |
| The other server could not be reached. This server tries again every few minutes. | The code's address did not answer, or is a private address and **Allow private network address** is off |
| That is not a join code. | The text pasted is not a code |
| That join code has run out. Ask for a new one. | The code is older than 24 hours |
| That join code is this server's own. | The code was made on this server |
| Set this server's address under Settings first. | This server has no **Server URLs**, so the other server could not call it back |
| The other server refused the join. | The code was withdrawn, used by another server, or did not match, or this server is blocked there |
| The server that answered is not the one that made the code. | The server at the code's address has another server ID |
| The server that answered could not prove it made the code. | The answer did not prove it knows the code's secret |

The join proves both sides hold the code's secret, and covers both servers' keys, so a server in between cannot swap a key. Using the code again from another server is refused.

A join that waits on the other server shows in the table as **Joining**, with the last answer. This server tries each one again every 5 minutes until it connects or the code runs out. Open the row and select **Try again** to ask at once, or **Withdraw** to stop. The code itself stays on this server.

## Waiting

![A waiting join](screenshots/settings/Waiting.png)

What waits for an answer here shows in the table as **Waiting**.

| Kind | What waits |
| :--- | :--- |
| **Join** | A server used a code made with **Accept on use** off |
| **Introduction request** | A connection asks this server to agree to meet another of its connections |
| **Introduction** | A connection carried another server's agreement to meet this one |

Each row shows the server's name and fingerprint and, for an introduction, who made it. Open the row to see when it arrived and to answer it.

* **Accept** connects, or agrees to go on. A join shows "Accepted. The join finishes the next time that server asks." and finishes within 5 minutes. An introduction request shows "Agreed. The introduction goes on." An introduction shows "Connected." once both servers hold the connection. A join whose code ran out or was withdrawn cannot be accepted. It shows "That join's code has run out or was withdrawn. Make a new join code for that server." and is dropped.
* **Reject** drops the row.
* **Ignore** marks the row **Ignored**. Select **Show again** to bring it back. An ignored row can still be accepted, and the **Waiting** filter shows it.

## Introductions

A connection can introduce two of its connections to each other, so they connect without a join code. Both must agree, and the introducer only carries their answers.

1. On the introducer, open one of the two connections, select the other under **Introduce to** in its **Introduce** section, and select **Introduce**.
2. The first server is asked to agree. It agrees at once when the introducer is its **Manager**, and otherwise shows an **Introduction request** that waits. While it waits, the introducer shows "*server* will be asked first." When it agrees at once, the introducer goes straight on and shows "Introduced *server* to *other server*." A server that says no shows "*server* refused the introduction."
3. Once the first server agrees, it signs a ticket that names the second server and the introducer. A ticket lasts 14 days and works once.
4. The introducer carries the ticket to the second server, which shows an **Introduction** that waits, or accepts at once when the introducer is its **Manager**.
5. On accept, the second server joins the first with the ticket, and both add the connection.

The introducer cannot swap a key, since only the first server's signature makes the ticket good. An address an introduction carries may be private only when the second server's own connection to the introducer allows private network addresses.

## A Connection

A connection's row shows its rank, name, fingerprint, and Server URL, with a badge for its Direction, a **Depot** badge for a depot, a **Manager** badge for this server's manager, and a **Managed** badge for a server that names this one as its manager. Select it to open its editor in a sidecar, then select **Save**.

![A connection's editor](screenshots/settings/Connection.png)

A connection that joins starts as **Sync** and **Enabled**, takes the other server's **Server URLs** as its **Server URL** and **Alternative URLs**, and offers it the **Default offered libraries**.

### General

* **Name** names the connection in tables and logs. Empty uses the server's own name.
* **Enabled** keeps the settings and skips this connection while off. Calls from it are refused while it is off.
* **Direction** is **Pull**, **Push**, or **Sync**.
* **Sync types** holds a switch for **Content**, **Metadata**, and **People**. A type turned off here is never scanned from this connection, its live changes from there are refused, and this server sends it none. A type also needs its switch on under **Settings**.
* **Rank** is the connection's place in the list. Higher ranked connections win ties. See [Several Servers](SyncTypes.md#several-servers).
* **Reader rating** is **None**, **Low**, **Medium**, or **High**. It sets how gladly this server serves that one. A server reads first from those that rate it highest. See [Choosing a Server](Links.md#choosing-a-server).
* **Plays as** names the local user this connection's reads, plays, and downloads show under. **Default** uses the one under **Settings > This server**.

| Direction | What happens |
| :--- | :--- |
| Pull | This server reads from that one on a schedule |
| Push | Changes made here are sent to that one as they happen |
| Sync | Both, for equals |

### Offered Libraries

**Offered libraries** lists the libraries here that this connection may map. A library that is not offered is never listed to that server, and no file, image, item, link, copy, or segment of it is served or named.

**Offer the default libraries** offers the **Default offered libraries** set under **Settings > This server**, and follows each change to them. A connection that joins starts with it on. Turn it off to pick this connection's own libraries in the list below it.

### History

**History** is grayed out until **Direction** is **Sync** and history sync is on under **Settings**. **Offered users** picks the users here that connection may sync, and **Matched users** picks who each user it offers is here. Their history then syncs both ways, while the other server is set to **Sync** too. See [History](History.md#choosing-users).

### Linking

![Linking](screenshots/settings/Linking.png)

**Linking** shows for **Push** and **Sync**. **Allow linking** lets that server stream files from here for libraries it maps as **Link**, and shows **Honor remote bitrate limits** and **Compatibility mode** under it. **Compatibility mode** lets that server stream links for its clients that send no token. See [Compatibility Mode](Links.md#compatibility-mode). **Limits** holds **Link streams at once**, **Link speed (Mbps)**, and **Scheduled link speed (Mbps)**, and shows while linking is allowed. See [Links](Links.md#on-the-source). When this server keeps a pool cache, **Limits** shows for every connection, since it also holds for the pool files this server sends. See [Depots](Depots.md).

### Server URLs

* **Server URL** is the main address this server uses to reach that one.
* **Allow private network address** lets the **Server URL** be a loopback or LAN address. Cloud metadata and link local ranges are always refused.
* **Alternative URLs** are more addresses for that server, each with its own **Allow private network address**. Every call tries the **Server URL** first, then each alternative in order, and passes over an address that failed in the last minute. A write that timed out is not sent again to another address, since it may have arrived.
* **Address lock** lists the addresses, ranges such as `203.0.113.0/24`, and host names such as `example.com` that server may call this one from. A signed call from anywhere else is refused, except a disconnect. An empty list accepts any address.
    * A host name allows the addresses it resolves to in DNS. Zooid looks it up again every 5 minutes, so a home address that changes is followed. A name that does not resolve allows nothing.
    * The lock checks the address the call arrives from. That is the other server's outgoing address, which is not always the one its name points to, such as behind a tunnel or a CDN. Behind a reverse proxy, see [Reverse Proxy](ReverseProxy.md).
    * Under the list, **Last called from** shows the address of the other server's last call since this server started, and says when the address lock refused it. Lock to that address when a host name does not match.

### Library Mappings

![Library mappings](screenshots/settings/Library%20Mapping.png)

**Library mappings** maps that server's offered libraries to libraries and paths here. Each mapping has **Their library**, **Local library**, **Their folders**, **Local folders**, **Split rule**, **Version rule**, **Versions per title**, and **Enabled**. See [Content](Content.md#how-files-match). Each mapping takes every folder of their library but the ones unticked under **Their folders**, so a folder that server adds later is taken by the next **Scan content**. **Storage**, **Always keep**, and the library filter are on the **Storage** page.

When that server cannot be read, the section says "Could not read that server's libraries. Its library mappings stay as they are." **Try again** reads them again.

### Disconnect and Block

The **End the connection** section at the end of the editor says what each does.

* **Disconnect** ends the connection on both servers, after a dialog titled **Disconnect** *server* asks first. This server tells the other one, which drops the connection too, and the two stop syncing. On each, the synced rows, queued hints, and links of that connection go. Downloaded files stay. Either server can connect again with a new join code.
* **Block** saves the block first, then disconnects on both servers the same way. It refuses every call and join from that server until it is unblocked.

When the other server cannot be reached, refuses, or does not answer within 10 seconds, the connection ends on this server only, and the server log says so. The other server keeps it, and its calls here are refused. Closing the page before the disconnect finishes still ends the connection here.

The other server takes a disconnect even when it has this server turned off or outside its **Address lock**. When both servers disconnect at the same moment, each one shows the connection as ended.

Either one can be undone only with a new join code or introduction.

## Managing a Server

A server that names this one under **Manager** can be set up from here, so it needs no visits of its own once it is connected. A depot is the usual case.

| Its editor | Manage |
| :---: | :---: |
| ![Manage section](screenshots/settings/Manage%20Section.png) | ![Manage sidecar](screenshots/settings/Manage%20Sidecar.png) |

1. On the managed server, set **Manager** under **Settings > This server** to this server, and select **Save**. It tells this server at once, again every two minutes until this server hears, and every six hours after.
2. Here, its row shows a **Managed** badge. Select the row, open **Manage** at the top of its editor, and select **Manage**.
3. The **Manage** sidecar shows the managed server's **Connections** and its **Pool cache**.

From the sidecar:

* **Connections** lists its connections in rank order, with their Direction and a **Manager** badge on this server. Select one to open it in the connection editor, then select **Save**. The editor has every section it has here except **Introduce** and **End connection**, and each library mapping has its **Storage**, **Copy** or **Link**. Their libraries are read through the managed server.
* **Pool cache** shows how much of the pool cache is used and how much moved this month, then the managed server's **Cache size**, **Cache location**, **Cache retention (days)**, **Pre-cache episodes**, **Removal order**, and every **Pool cache** setting. Select **Save** on the sidecar to save them there. See [Depots](Depots.md#settings).

Each save runs the same checks and clean up there as a save on its own **Settings** page. So turning its pool cache off, or moving its **Cache location**, empties the pool cache there.

* **Its connection to this server stays reachable.** An edit of the managed server's own connection to this server keeps it on and keeps its **Address lock**, so a save never shuts this server out.
* **Only what it has.** An offered library or a mapping to a library the managed server does not have is dropped, and a **Plays as** user it does not have becomes **Default**.
* **Only inside its libraries.** A mapping's **Local folders** must sit inside the chosen library's own folders on the managed server. A mapping with a folder outside them is dropped, so a manager can never have files written elsewhere there.
* **Pick a manager you trust.** A manager can turn the managed server's other connections on and off, change their Server URLs, and point its **Cache location** at any folder.
* **Not from here.** Its history users, role, Server URLs, **Manager**, blocking, identity, introductions, and disconnecting stay on the managed server.
* **The badge follows its last word.** When the managed server names another manager or none, it tells this server, and the badge goes. A server that cannot be reached then is checked again the next time **Manage** opens, which says "That server does not name this one as its manager." A refusal from its **Address lock** shows that reason instead, and leaves the badge.
* **Each change is on its Activity page.** The managed server writes "Settings changed by manager" with what changed.

## Blocked Servers

A blocked server shows in the table as **Blocked**. A blocked server's calls, joins, and introductions are all refused, and what it had waiting is dropped. Select its row and confirm **Unblock** to let it connect again.

## Plays As

Usernames never cross between servers. A connection's reads, plays, and downloads show here under one local user, its **Plays as** user. It is the user set on the connection, or the one under **Settings > This server** when the connection says **Default**.

* Catalog reads list only the items that user can see in the offered libraries.
* A file is served only when that user may download.
* A link plays only when that user may play the item, and the play shows under that user. See [Who the Source Streams As](Links.md#who-the-source-streams-as).
* The other server names its viewers only by a viewer ID it makes for this connection, and by the type of client playing.

A **Plays as** user needs only these, and no admin rights:

* Access to the offered libraries, with a parental rating that allows their items.
* **Allow media playback**, for links.
* **Allow media downloading**, for copies and pool fills.
* Not disabled.

Zooid never signs in as the user, so a user without **Allow remote connections to this server**, or with no password, works the same.

With no **Plays as** user anywhere, a connection reads everything in the libraries it is offered. A **Plays as** user that was deleted allows nothing, so the connection reads no item, file, or image until another user is picked.

## Signed Calls

Every call between two connected servers is signed, and every answer is signed back.

* The two servers work out a shared key from their key exchange keys. Neither ever sends it.
* A request is signed over its method, path, query, range, body, both server IDs, a one time value, and the time.
* A request must come from an accepted, enabled connection that is not blocked, from inside its **Address lock**. A disconnect is the one call a connection that is turned off or outside its lock may still make.
* A request whose one time value was seen in the last ten minutes is refused, so a request cannot be replayed.
* A request whose time is more than five minutes from this server's clock is refused with this server's signed time. The caller learns the difference and signs again, so clocks that drift still work.
* A refused call gets `403` and no reason. The reason goes to the server log.
* An answer is signed over its status, its body, both server IDs, and the request's one time value, so it fits one request only. File streams are not signed. A copied file is checked against the source's piece list instead. See [Piece Lists](Content.md#piece-lists).

The routes and headers are in [API](API.md#signed-requests).

## Troubleshooting

| What you see | What to do |
| :--- | :--- |
| Set this server's address under Settings first. | Add an address under **Settings > This server > Server URLs**, or enter a **Server URL** in the **Make join code** sidecar |
| Waiting for the other server's admin to accept. | Ask the other admin to accept the join in **Waiting**. The join finishes within 5 minutes, or at once with **Try again** |
| The other server refused the join. | Ask for a new join code. Check that this server is not blocked there |
| The introduced server did not answer. Try again later. | Accept the introduction again once that server is up |
| A connection shows **Cannot be reached** on the **Dashboard** | Check its **Server URL** and **Allow private network address**, and that its **Address lock** on the other server covers this server's address |
| Every call to a connection is refused | Check that both servers still accept each other, that neither is blocked or turned off, and that the address lock allows the address |
| **Last called from** says the address lock refused it | Add that address to the connection's **Address lock**, or empty the lock. The server log names each refused address once an hour |
