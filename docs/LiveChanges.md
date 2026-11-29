# Live Changes

Connected servers tell each other about changes as they happen. A change travels as a hint that says what changed, never the value, and the receiving server reads the value itself through the same code its scans use. Hints go to every enabled connection whose **Direction** is **Push** or **Sync**, and show in the **Queue** tool.

* **No echoes.** A write made because of a hint is never announced back, and a value that already matches is never written. A change announced more than ten times in ten minutes, each time right after it was applied here, is held for the scheduled scan. A file that leaves the library is always announced.
* **Conflicts.** The newest stamp wins a hint. When this server holds the newer edit, it keeps its value and announces it. A scan follows **Precedence**. See [Several Servers](SyncTypes.md#several-servers).
* **Signed calls.** Every call between connected servers is signed with keys Zooid makes itself. The receiving server checks that the call is addressed to it, comes from an accepted connection that is on, comes from an address the connection's **Address lock** allows, is unchanged, is fresh, and is not a repeat. A refused call gets the same answer whatever the reason. See [Connections](Connections.md).
* **Only what is wanted.** Each connection tells this server which sync types it has on and which libraries it maps, with their filters. A hint it would not use is never sent.
* **Compatible versions only.** Servers on different Zooid versions exchange changes while their protocols overlap. Changes for a server whose protocol does not overlap wait in the queue until it does. See [Versioning](Versioning.md).

## What Raises a Hint

* **A hand made edit** to an item's metadata or images, or to a person, made from the dashboard. It travels as a recorded edit, stamped with this server and the time of the edit.
* **Provider work**, such as a metadata download or an image refresh during a library scan. It travels marked as provider work and carries no stamp, so it never replaces a stamped edit or a locked item on the receiving server. The **Queue** shows it with a **Provider** badge. What this server's own Zooid provider filled from a source is not announced.
* **A media file** added to the library, rewritten in place, or leaving the library. A file arriving because Zooid downloaded or synced it raises nothing. A link and any other `.strm` raise nothing.

A change waits until its item has gone untouched for **Send changes after (seconds)**, 60 by default, under **Settings > Processing**. Every edit to the same item restarts the wait, so several edits send one hint. Meanwhile it shows in the queue as **Gathering**. A file that leaves the library waits ten minutes instead, so the file of a rename or another container goes first. A file back at the same path within those ten minutes is not announced as gone.

A change gathers only when some **Push** or **Sync** connection maps its path and takes its type. When a change matched no library mapping on any of them, the **Queue** says so above the table, with **Dismiss**. Saving the settings checks those changes again.

## Delivery

* Hints go out up to 100 to a request, and a connection takes up to 500 in one. A connection that accepts them holds them as **Sent** until it reports them finished.
* A **Sent** hint the connection has not finished after ten minutes is checked against that server's queue, at most every five minutes. A hint the server lost is sent again.
* A connection that does not answer, or answers with an error, gets its hints again after **First wait** in the **No answer** column of **Change retries**, 30 seconds by default. Each further try doubles the wait, up to **Longest wait**, 60 minutes by default. After **Max tries** the hint is **Failed**. The default of 0 retries forever.
* A connection that refuses a request as malformed marks its hints **Failed** at once, and they are not retried.
* A connection that refuses this server's calls is **Paused**. See [Paused Servers](#paused-servers).
* A server holds at most 10,000 hints from one connection. Past that it answers busy, and the sender tries again later.

**Change retries** shows under **Settings > Processing** while an enabled connection is set to **Push** or **Sync**.

## Applying a Hint

* The hint must name the connection that signed it as its origin and as the maker of its stamp. A stamp more than five minutes ahead of this server's clock is refused.
* A hint is declined when its sync type is off here, its path is in no library mapped here, the library filter leaves it out, or its row is ignored.
* A hint for an item or person not here yet waits up to six hours, and applies as soon as the item or person arrives.
* A hint that cannot be applied is tried again after 1, 5, and 15 minutes, then every hour, up to 24 tries.

## The Queue

| Queue | On a phone |
| :---: | :---: |
| ![Queue](screenshots/Queue.png) | ![On a phone](screenshots/Queue%20Phone.png) |

The **Queue** tool lists the changes moving between servers in one table. Outbound rows wait for a **Push** or **Sync** connection to finish them, and inbound rows wait to be applied here. Each change is one row for its whole life, and the newest activity comes first. The page reads the table again every 8 seconds, and each kind of row lists its latest 500.

* Each row shows its state. **Gathering** waits out **Send changes after (seconds)**. **Pending** waits to be sent, **Sent** waits for the other server to finish it, and **Received** waits to be applied here. **Failed** was refused as malformed or ran out of **Max tries**.
* The cards above the table count each state.
* A card for each **Push** or **Sync** connection shows when changes last went out, or "Paused, resumes" a time, with what that server applies and the last reason a delivery did not go through.
* **Destination** filters the table by where a change goes. **Local** lists the changes that wait to be applied here, and each connection, server or depot, lists the changes owed to it. A change still gathering goes to every connection, so it shows under each one.
* **State** filters the table by state, and the search finds a title or a server.
* **Run now** sends every gathering change at once, delivers what is due, and applies what was received.
* **Retry failed** tries every failed change again, sent and received. It also ends every pause.
* **Dismiss failed** discards every failed change, sent and received, after a dialog titled **Dismiss failed changes** asks first. The scheduled tasks still carry them.
* Select a row to discard that one change, after a dialog titled **Discard change** asks first. A change still gathering has nothing to discard yet.

Sent and failed rows older than seven days are cleared on their own, and the scheduled tasks carry whatever they held.

## Activity Log

Changes from other servers are summed on the dashboard's **Activity** page rather than listed one by one. Once no change has arrived for 30 seconds, or every 5 minutes during a long sync, one entry is written per outcome:

| Name | Overview |
| :--- | :--- |
| Items synced | Synced 12 items from source-a (9) and source-b (3) |
| Items not synced | Did not sync 3 items from source-a (2) and source-b: filtered out (2) and ignored here |
| Items not applied yet | 4 items from source-a could not be applied yet and will be retried |

With one item the names read "Item synced", "Item not synced", and "Item not applied yet". "Items not applied yet" counts a change on its second and sixth failed try only. The reasons "Items not synced" gives are "filtered out", "not in a mapped library", "ignored here", "sync type off", "another server provides it", "gone from the source", "path not given", "never arrived here", "failed too often", "not supported", "invalid", and "could not apply".

A server's own events are written as they happen:

| Name | Overview |
| :--- | :--- |
| Changes paused | Paused 4 changes to source-a until 3:00 PM because Zooid is not installed on the other server. |
| Changes rejected | Marked 2 changes failed, since source-a rejected the request as malformed |
| Changes resent | Resent 3 changes that source-a lost before finishing |
| Items failed for a day | 3 file items have failed on every run for a day and are still being retried. Filter each sync type's table by Errored to see each one |
| Sync held up | Content sync has been held up on every run for a day. *Reason* |

"Items failed for a day" and "Sync held up" are warnings from a check that runs every 6 hours. "Sync held up" names the sync type, the scan or sync step, and the reason.

"Changes paused" reads "Paused changes to source-a until 3:00 PM because" and the reason when no change is waiting. It is written once for each pause, and again only when the reason differs. Each change is still in the server log, and in the **Queue** tool.

## Paused Servers

A paused connection is left alone, and its changes wait. The pause lasts **First wait** in the **Refused** column of **Change retries**, 15 minutes by default. A change that is refused **Max tries** times in that column is **Failed**. The default of 0 retries forever.

| Reason | What to do |
| :--- | :--- |
| The other server refused this server's connection. Check that the connection is accepted there. | On the other server, accept the connection, turn it on, and check its **Address lock** |
| Zooid is not installed on the other server. | Install Zooid on the other server |
| the connection's direction or types there do not take these changes | On the other server, set the connection's **Direction** to **Pull** or **Sync** |
| its address cannot be used | Correct the connection's **Server URL** |
| Zooid *version* on the peer speaks protocol *n* (oldest *n*) and Zooid *version* on this server speaks *n* (oldest *n*). Update *the peer* so the two overlap | Update the server the reason names, the peer or this server. See [Versioning](Versioning.md) |

These end a pause before it runs out, and the waiting changes go out on the next pass:

* Editing the connection's **Server URL**, **Allow private network address**, or **Direction**, or turning it off and on, on the **Connections** page.
* The connection being accepted again or its keys being renewed.
* **Retry failed** in the **Queue** tool, while there is a failed outbound change.

A server whose protocol does not overlap is asked again every minute, and its changes go out once the two overlap.
