# Code

How to write, comment, and test code in this plugin. It covers C#, JavaScript, HTML, CSS, Python, shell, and YAML.

## Layout

Folders inside `Jellyfin.Plugin.Zooid/` set the namespace, so a file in `Services/Queue/` is in `Jellyfin.Plugin.Zooid.Services.Queue`.

| Path | Holds |
| :--- | :--- |
| `Plugin.cs` | The plugin class and its pages. |
| `PluginServiceRegistrator.cs` | DI registration. |
| `Api/` | Controllers, their attributes, and their guards. |
| `Configuration/` | `PluginConfiguration` and the C# classes it is made of. |
| `Web/` | The dashboard pages, as HTML, JS, and CSS, embedded by a wildcard. |
| `Assets/` | The logo. |
| `Localization/` | The plugin's own strings, one file per language. See [translations.md](translations.md). |
| `Models/` | Data classes, records, and enums, in one subfolder per sync type. |
| `Services/` | Stores, clients, merge services, links, the queue, and peers, in one subfolder per area. |
| `Tasks/` | Scheduled tasks. |
| `Utilities/` | Static helpers, extension methods, and streams. |

At the repository root, `tools/integration/` holds the Docker pool and matrix, `docs/` the documentation site, and `skills/` the guides.

## Stolon First

[Siphonophore.Stolon](https://github.com/siphonophore-org/stolon) holds everything two plugins could share. Its README lists every component and helper. Read it before you write anything new.

### Use What Stolon Has

* Use the Stolon type or component when one fits. Never write a local version, a wrapper that renames it, or a CSS override of a `stolon-` class.
* When Stolon almost fits, change Stolon. Never patch around it locally.
* Delete a local copy as soon as Stolon offers the same thing. Do it in the commit that moves to that Stolon version.
* Never shadow a Stolon name. A local `FormatUtilities` beside Stolon's `FormatUtilities` is ambiguous.
* Read Stolon from the package this plugin builds against. The C# source is in `~/.nuget/packages/siphonophore.stolon/<version>/src/`, and the JS typings are in `assets/stolon.d.ts` beside it.
* Treat the local Stolon checkout as read only. Stolon has its own owner and its own release, so report a gap and wait for the version that closes it.
* When Stolon differs from the local code it replaces, keep the local behavior in a small step around the Stolon call, and cover it with a test. `ConfigurationUtilities` refuses `..` in a Server URL before it asks `SsrfGuard`.

| Need | Use from Stolon |
| :--- | :--- |
| Plugin class and config lock | `PluginBase<TPlugin, TConfiguration>` |
| Scheduled task | `PluginScheduledTask` |
| Outbound HTTP | `StolonHttp` and `HttpResult` |
| HTTP handlers | `StolonRetryHandler` with `StolonRetryOptions`, and `RedirectRefusingHandler` |
| Addresses another server or a user supplied | `SsrfGuard`, with `requireHttpsForPublic: true` |
| Retry and backoff | `RetryPolicy`, `BackoffPolicy`, `CircuitBreaker` |
| Whether a cancel is a stop or a slow server | `CancellationChecks`, as `ex.IsUnreachable(token)`, `IsTimeout`, and `IsCancelledBy` |
| A loop that runs on an interval or when woken | `StolonWorker` |
| Remembering things for a while, with a limit | `ExpiringMap<TKey, TValue>` |
| Counting calls in a moving window | `SlidingWindowLimiter<TKey>` |
| What kind of network an address is on | `IpAddresses` |
| Progress of one step inside a longer run | `ScaledProgress` |
| Parallel work | `ConcurrentTaskRunner` |
| Secrets | `SecretProtector`, `AddPluginSecretProtector` |
| Comparing a presented secret | `SecretCompare.FixedTimeEquals` |
| Writing a file whole or not at all | `AtomicFile`, with `ownerOnly: true` for a key or secret |
| Paths inside a folder | `PathContainment` |
| Streams | `StreamUtilities.CopyWithIdleTimeoutAsync` and `CopyThrottledAsync`, `SpeedBucket`, `ThrottledReadStream`, `CappedReadStream`, `MeteredReadStream`, `ProgressReportingStream`, `StreamLimits` |
| One answer per key for a run | `PerRunLookup<TKey, TValue>` |
| Whether two Server URLs name one server | `UrlUtilities.SameServer` |
| Whether a folder can be written, and its free space | `FolderProbe.CanWrite`, `DiskSpace.TryGetFreeBytes` |
| Hashes and sizes | `HashUtilities`, `ByteSize` |
| The clock | `TimeProvider`, and `UtcTime` for stored times |
| Activity log | `ActivityLogger`, `ActivitySummary`, `ActivityText` |
| Paged lists | `PagedResult<T>`, `PagedQuery` |
| SQLite connections and versioning | `SqliteConnections.Open`, `DatabaseSchema` |
| JSON state file | `JsonFileStore<T>` |
| Formatting and names | `FormatUtilities`, `ItemTitles`, `RateUtilities`, `FileNameSanitizer` |
| Config page lifecycle | `createConfigPage`, through `createZooidPage` in `zooid_shared.js` |
| Page helpers | `createShared` |
| Tables | `createPaginatedTable` |
| Lists and row editors | `createCheckboxList`, `createRepeater`, `createSortableCardList` |
| Charts | `createPieChart`, `createUsageMeter`, `createBarChart` |
| Fields built in script | `createCheckboxField`, `createSelectField`, `createChoiceGroup` with `choices`, `make` |
| Dots and section tiles | `setDotColor`, `setCollapsibleTile`, `bindTileToSwitch` |
| Tools that a setting hides | `visibleWhen` on each tool, through `zooidTools` |
| Counted text | `t.plural` |
| A column of blocks with the standard gap | `stolon-stack`, `stolon-flow`, `stolon-narrow` |
| Dialogs and sidecars | `openSidecar` and `bindSidecar` for item details and inputs, `confirmDialog` and `openDialog` for confirmations, `createDialogItem` for a poster and name context |

### Move Code Into Stolon

Code belongs in Stolon when another plugin could use it unchanged. A helper with no Zooid types in its signature is a candidate.

1. Add it to `../stolon/src/`, one file per component, following Stolon's [code guide](https://github.com/siphonophore-org/stolon/blob/main/skills/code.md).
2. Add tests in `Siphonophore.Stolon.Tests/`, and JS tests in `Siphonophore.Stolon.Tests/js/`.
3. Document it in Stolon's docs site inventory.
4. Pack it locally with `scripts/pack.sh` and build this plugin against it with `-p:RestoreAdditionalProjectSources=<base>/nupkg`.
5. Commit and push to Stolon, then run Stolon's **Release** workflow.
6. Raise the `Siphonophore.Stolon` version in this plugin's csproj, delete the local copy, and add a `developer` changelog line naming the Stolon version.

Never commit this plugin against an unreleased Stolon package.

## Comments

### The Rules

* Every class, method, function, and component gets a header comment.
* The header is the name, then a summary of one or two sentences, leaning to one.
* List inputs and outputs when there are any. One line each, as `name [type]: What or why`.
* Write no inline comments, with one exception. A branch whose reason is not obvious gets one short line above it.
* A branch comment says why, not what. Keep it under 15 words.
* Never comment what the code already says. `// Check if values differ` is noise.
* Never leave commented out code, TODO, FIXME, or HACK. Open an issue instead.
* Never describe history. "Used to", "now", and "was changed to" belong in commit messages.
* Use no em dashes or semicolons in comments.

```text
<Name>
<What it does, in one sentence.>

Inputs
name [type]: What it is or why it is needed.

Output
[type]: What comes back.
```

Leave out **Inputs** when there are none, and **Output** when nothing comes back.

### C#

C# uses XML docs so the compiler and IntelliSense read them. The member name is the title. The type comes from the signature, so a `param` gives only the what or why.

```csharp
/// <summary>
/// Decides what to do with a value a peer offers.
/// </summary>
/// <param name="local">The version this server holds, or null when the object was never versioned here.</param>
/// <param name="incoming">The version the peer's value carries.</param>
/// <param name="valuesEqual">Whether the two values already match.</param>
/// <returns>The decision to apply.</returns>
public static VersionDecision Decide(ObjectVersion? local, ObjectVersion incoming, bool valuesEqual)
{
    ArgumentNullException.ThrowIfNull(incoming);

    if (valuesEqual)
    {
        return VersionDecision.Adopt;
    }

    if (local is null)
    {
        return VersionDecision.Apply;
    }

    // Same edit with different values means a copy drifted, so the arrival wins.
    if (SameVersion(local, incoming))
    {
        return VersionDecision.Apply;
    }

    return IsNewer(incoming, local) ? VersionDecision.Apply : VersionDecision.Keep;
}
```

* Every type and every member that is not private gets `<summary>`, every `<param>`, and `<returns>` when it returns a value.
* Private members get a `<summary>` when the name does not say enough.
* Use `<inheritdoc/>` on an interface or override member.
* Write `true` and `false` as `<c>true</c>` and `<c>false</c>`.
* A constructor summary is "Initializes a new instance of the <see cref="Name"/> class."
* Skip tautologies. `<param name="item">The item.</param>` says nothing, so write what the item is for.
* Put one type in each file, named after the type. A small enum used by one class may share its file.
* Match the namespace to the folder.

### JavaScript

```js
// createSyncTableModule
// Builds the Content tool's table and its filters.
//
// Inputs
// view [HTMLElement]: The page that holds the table.
// shared [object]: The helper bag from createShared.
//
// Output
// [object]: A handle with reload and destroy.
export function createSyncTableModule(view, shared) {
```

* Comment every top level function, every function assigned to `shared`, and every exported function.
* Do not comment the methods inside a returned handle. List them in the Output line instead.
* Open each file with a header naming the file and saying what it holds in one sentence. Use no `// ====` banners.
* Only `zooid_shared.js` imports Stolon, by the relative path `./configurationpage?name=zooid_stolon.js`. It exports each Stolon builder a page uses, and every page imports from `zooid_shared.js`.

### HTML

```html
<!-- Library Mapping -->
<!-- Pairs each source library with a local one. -->
<div class="verticalSection">
```

* One comment line naming each section or dialog where it starts, and an optional second line saying what it is for.
* Use no inline `style` attributes.

### CSS

```css
/* healthCard */
/* Rounded card showing one sync type's last run and counts. */
/* Example: <div class="healthCard"><span class="healthCard-count">5</span></div> */
.healthCard { ... }
```

* Three lines above each component, the name, what it looks like, and one example.
* Prefix every class with `zooid-` in kebab case. `stolon-` is reserved for Stolon.
* Use Stolon tokens such as `--stolon-border` and `--stolon-fg` for colors. Never write a hex value for something Stolon already colors.

### Python, Shell, and YAML

* A Python module opens with a docstring that names it and lists its commands. Each function gets a one line docstring.
* A shell script opens with a comment saying what it does and how to run it.
* A YAML file opens with a comment saying what it is for. Comment a step only when its reason is not obvious.

## C# Conventions

* Target `net10.0` with `Nullable` on, `TreatWarningsAsErrors` on, and `AnalysisMode` set to `AllEnabledByDefault`.
* Keep `jellyfin.ruleset` identical across plugins. Raise a rule change in every plugin at once.
* Suppress a rule only at the narrowest scope, with a reason. `#pragma warning disable CA2100 // SQL is internal and parameterized.`
* Use file scoped namespaces, `sealed` classes, and records for data.
* Name private fields `_camelCase`.
* End every async method name in `Async`, pass the `CancellationToken` through, and use `ConfigureAwait(false)` on every await.
* Guard public arguments with `ArgumentNullException.ThrowIfNull`.
* Log through `ILogger<T>` with static, named templates. Pass untrusted text through `FormatUtilities.SanitizeForLog`.
* Catch a specific exception, or filter with `when`. Rethrow `OperationCanceledException` when the token was cancelled.
* Check the token again right after a `SemaphoreSlim.WaitAsync(token)` returns. A wait cancelled just as a place frees can still take that place.
* Read the clock once in a method and reuse the value. Two reads can straddle a second and disagree.
* Take a `TimeProvider` wherever time decides an outcome, so a test can move it.
* Register services with `[PluginService]`. A hosted service also needs `AddHostedService(sp => sp.GetRequiredService<T>())` in `PluginServiceRegistrator`, or it is built and never started. `PluginServiceRegistratorTests` fails when one is missing.
* A hosted service that tells another server something at start must try again until that server hears, since the other server may still be starting.
* Save a change another server asks for, such as a manager's, with `IPluginConfigurationManager.ReplaceConfiguration` on a copy, so it runs the same checks and clean up as a save from the settings page.
* Save the settings only through `IPluginConfigurationManager` or `Plugin.UpdateConfiguration`, which write through `SettingsFile`. A file that does not read makes Jellyfin start the plugin from defaults and lose every connection, so never write it another way, and keep every string in it to characters XML can hold.
* Never take a source item id to mean the same bytes. A file replaced in place keeps its id, so anything kept by that id, such as a cached file, is dropped when the source announces a change.

## JavaScript Conventions

* Each config page is an ES module whose default export calls `createZooidPage`, which wraps Stolon's `createConfigPage` and holds the tab list.
* Keep one handle for each Stolon component a page draws. Call `destroy` before drawing it again, and `setValue` when only its numbers change.
* Drop an answer that arrives after the page moved on. Remember the picked key before the request and compare it when the answer lands.
* Use `const` and `let`, never `var`. Arrow functions are fine for callbacks.
* Escape every value placed in HTML with `escapeHtml`.
* Report results with `shared.setStatus`, and errors with `shared.errorText`.
* Register every poller and observer with the page handle so `viewhide` stops it.

## Inside Jellyfin

The plugin runs in Jellyfin's process. Its threads, memory, disk, and database are the server's, so a slow or stuck plugin slows every stream on the server. These rules keep its cost small and bounded. See [profiling.md](profiling.md) to measure a cost.

### Threads

* Never block on a task with `.Result`, `.Wait()`, or `GetAwaiter().GetResult()`. Await it all the way up.
* Never start long work with a bare `Task.Run` or a discarded `_ =` task. Hand it to a service or queue that owns it, logs its failure, and stops it on shutdown. A short call that catches its own failure, such as `ActivityLogger.Log`, is the exception.
* Never call `Thread.Sleep`. Wait with `Task.Delay` and the token.
* The build fails on the blocking calls in Stolon's ban list. Rewrite the call. Where blocking is right, such as inside a synchronous Jellyfin interface, turn `RS0030` off for that line only, with the reason in the same comment.
* Stop every loop, wait, and child process when its token is cancelled, so Jellyfin never waits on the plugin to shut down.
* Hold a lock for the shortest time, and never across an `await`.

### Jellyfin Events

* A handler for a library, playback, session, or task event checks whether the event concerns it, queues the work, and returns. A library scan fires thousands of events, on Jellyfin's own thread.
* Capture in the handler only what is true at that moment, such as the time and whether this plugin made the change. Read the database, the disk, and the library in the `StolonWorker` that works through the queue, as `LocalChangeObserver` does.
* Do work inside the handler only when a later event would otherwise win over it. `LocalChangeObserver` stamps an edit made by hand before it returns, so an older edit from another server never replaces it.
* Batch or debounce what the handler queues, so a scan of 10,000 items is one pass and not 10,000.
* Never throw from a handler. Catch, log, and return.
* Subscribe in `StartAsync` and unsubscribe in `StopAsync` or `Dispose`. A handler left behind keeps its service alive and runs after it stops.

### Library Queries

* Narrow every `InternalItemsQuery` with `IncludeItemTypes`, a parent, or ids. Use `Recursive = true` only with one of those.
* Set `Limit` and page through anything that grows with the library. Never load a whole library into a list.
* Ask only for what the code reads. Leave `DtoOptions` fields and images off unless a page shows them.
* Ask once per run, not once per item. Use `PerRunLookup` when the answer does not change inside a run.

### Calls to Other Servers

* Send every call through `StolonHttp` or a named client from `IHttpClientFactory`. Call a connection only through the clients in [Security](#security). Never build an `HttpClient` per call.
* Give every call a timeout and the token. Retry only through `RetryPolicy` or `StolonRetryHandler`, with backoff, and stop calling a host that keeps failing with `CircuitBreaker`.
* Cap every response body, and stream a download through Stolon's stream helpers. Never read a large body into memory.
* Run independent calls with `ConcurrentTaskRunner`, with a limit that respects the other server.

### Child Processes

* Start a process with `UseShellExecute = false` and `ArgumentList`, never through a shell.
* Give every run a time limit, and end it with `Kill(entireProcessTree: true)` on a timeout or a cancel.
* Read its output and errors asynchronously while it runs, so a full pipe never stalls it.
* Track every process the plugin starts, and end it when its work ends or the plugin stops. Leave none running after a restart.
* Limit how many run at once.

### Background Work

* Put heavy or periodic work in a scheduled task through `PluginScheduledTask`, so an admin can see, move, and cancel it. A hosted service only reacts to events or holds a connection open.
* A hosted service with a loop derives from `StolonWorker`, which waits, wakes, logs a failure, and stops. Return `null` from `Interval` while there is nothing to wait for. Add jitter when it calls another server.
* A tool that is off costs nothing. It subscribes to no event, runs no timer, starts no process, and opens no file. Check the switch at start and on every settings change.
* Keep constructors and `StartAsync` cheap. Never scan, call out, or open a large file while Jellyfin starts. Defer it to the first use or the first task run.
* Bound every queue, cache, and degree of parallelism. Nothing grows without a limit. Keep what expires in an `ExpiringMap`, which drops the oldest at its limit.

### Settings and Stored Data

* Save the settings only when a value changes, never in a loop or on a timer. Each save rewrites the file and tells every listener.
* Keep data that grows, such as history, logs, and state, out of the settings. Store it in the plugin's data folder with `JsonFileStore` or SQLite.
* Give every log, history, and cache a limit by count, size, or age, and prune it on a schedule.

### Footprint

* Add a package only when Stolon and Jellyfin have nothing for the need.
* Reference `Jellyfin.*` and `Microsoft.Extensions.*` packages for compiling only, with `ExcludeAssets` set to `runtime`. Jellyfin already loads them, and a second copy can clash with the server's.
* Ship no assembly, tool, or font that nothing uses.

### Pages

* Poll only while the page is shown and the browser tab is visible. Slow the poll down when nothing changes.
* Load a section's data when it opens, not when the page opens.
* Ask the server for one page of a list at a time, never the whole list.

## Security

* Store every key and secret with `SecretProtector`, built by `AddPluginSecretProtector`, through Stolon's `ProtectedJsonFileStore` as `IdentityStore` and `ConnectStore` do. Never write a secret to the config, a file, or a log in plain text.
* Never send this server's private keys or a pair key to the browser or to another server. Two servers work a pair key out with `PairKeyCache`, and neither sends it.
* Pass every value from a request, a peer, or a file through `FormatUtilities.SanitizeForLog` before logging it.
* Call a connection only through a `SourceServerClient` from `SourceServerClientFactory`, or through `PeerCaller` for the steps of an introduction and a disconnect. Their named `HttpClient`s carry the SSRF guard, the redirect refusal, the retry handler, and `ZooidSigningHandler`, so every call is signed. Only `HttpJoinTransport` calls a server before the two share a key.
* Build every handler that calls another server with `ConfigurationUtilities.CreateServerHandler`, which leaves the system proxy out, since a proxy resolves the name itself and passes the SSRF guard by.
* Never follow a redirect to another host, and never call an address a peer supplied without the SSRF guard.
* Check a Server URL with `ConfigurationUtilities.ValidateServerUrlForSsrfAsync`, which refuses plain HTTP to a public address.
* Compare a secret a caller presents with `SecretCompare.FixedTimeEquals`, never `==`.
* Write a key or secret file with `AtomicFile` and `ownerOnly: true`, so it is never readable by others, even for a moment.
* Let only the connection named under **Manager** use a manage route, checked with `ConnectionBook.IsManager` on the signed caller. Never let a manager's edit turn off or lock out its own connection.
* Give a source no control over a viewer on another server. A link session on the source takes no commands, and only the linking server controls its own viewers.
* Put `[AllowAnonymous]` and `[ZooidSigned]` on every route another server calls, and read the caller only with `ZooidSignedFilter.ConnectionOf` or `ZooidCaller`, never from a field in the request. Mark a route that streams file bytes with `ZooidStreamAttribute`. Add `RequireCompatibleProtocolAttribute` to every peer route but `Capabilities`. Guard every operator route with `[Authorize(Policy = "RequiresElevation")]`.
* Answer a connection only from the libraries offered to it, as its Plays as user sees them, with `CatalogService.IsOffered` and `CatalogService.TryViewer` or `ZooidCaller.ReadRule`, before returning or streaming anything. A Plays as user that is set but deleted allows nothing. Never treat a missing user as no user.
* Name nothing from a library the caller is not offered, even an item that is gone. Keep the path of what leaves the library, and filter by the offered folders, as `PeerController.Changes` does.
* Honor each connection's **Sync types** wherever a connection is picked, scanned, asked, or sent to, through `SourceServer.Takes`. A pick of pull servers without it lets a switched off type through.
* Let a `HEAD` take no stream, count no stream, and open no download. It reads no bytes.
* An answer the signed filter cannot cover goes unsigned, never under a signature for another status. A route that throws is answered by Jellyfin after the filter, so the filter signs only an action that finished.
* Rate limit every route that answers before a signature can be checked, as `ConnectController` does with `JoinRateLimiter`.
* Record a grant in `LinkGrants` before streaming a link for a user, as a play does. Without one, `LinkGrants.Hold` counts nothing and this server's own stream limits miss the read.
* Add a field the source must act on, such as `Download`, with an answer field that echoes it. A source on an older build ignores the field, so the caller refuses when the echo is missing.
* Build SQL with parameters only. Never put a value into SQL text.
* Keep files inside the folders they belong to with `PathContainment` and `FileNameSanitizer`.
* Escape every value placed in HTML with `escapeHtml`.
* Never put a secret or a user's data in a URL, except the link secret a `.strm` must carry.

## Tests

Every source file has a test file. See [testing.md](testing.md) for each layer, how to write tests, fakes, the Docker pool, and the matrix.

## Checklist

* [ ] Stolon's source and typings were searched, nothing here duplicates Stolon, and anything reusable went to Stolon first.
* [ ] Every class, method, function, and component has a header.
* [ ] Inline comments appear only above branches, and say why.
* [ ] Every changed source file has tests that pass, per [testing.md](testing.md).
* [ ] The [security](#security) rules hold.
* [ ] The [Inside Jellyfin](#inside-jellyfin) rules hold, and a tool that is off costs nothing.
* [ ] `dotnet build` shows no warnings.
