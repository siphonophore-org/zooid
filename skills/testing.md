# Testing

How to test this plugin, from a single method to a pool of real servers. A change is done when the tests for every layer it touches pass.

## The Rule

Every source file has a test file, and every test proves that given inputs produce the expected output. A bug fix starts with a test that fails without the fix.

## Layers

Test each behavior at the lowest layer that can prove it. Go up a layer only for what the lower one cannot reach.

| Layer | Proves | Runs | Time |
| :--- | :--- | :--- | :--- |
| Unit | One class or function gives the right output for each input | `dotnet test` | Seconds |
| Store | SQL and schema against a real SQLite file | `dotnet test` | Seconds |
| Controller | A route's status codes, guards, and response shape | `dotnet test` | Seconds |
| JavaScript | Page logic, such as formatting, filters, and state | `node --test` | Seconds |
| Pool scenario | Servers sync with each other end to end | `tools/integration/run.py` | Minutes to an hour |
| Matrix | Every pool shape ends up holding what the main server holds after file changes | `tools/integration/matrix.py` | Hours |

| A change to | Needs |
| :--- | :--- |
| A utility, model, or decider | Unit |
| A store, table, or the schema | Store |
| A controller or route attribute | Controller |
| A config page script | JavaScript |
| A `SourceServerClient` call | Unit, against a fake server in `Fakes/`, and a pool scenario |
| Hints, connections, signed calls, or links | Pool scenario |
| How content or links follow file changes | Matrix |

## Layout

Mirror the source folders inside the test project so a missing test is easy to spot.

| Source | Test |
| :--- | :--- |
| `Jellyfin.Plugin.Zooid/Services/Queue/VersionDecider.cs` | `Jellyfin.Plugin.Zooid.Tests/Services/Queue/VersionDeciderTests.cs` |
| `Jellyfin.Plugin.Zooid/Api/HintsController.cs` | `Jellyfin.Plugin.Zooid.Tests/Api/HintsControllerTests.cs` |
| `Jellyfin.Plugin.Zooid/Web/zooid_shared.js` | `Jellyfin.Plugin.Zooid.Tests/js/zooid_shared.test.mjs` |

* Shared fakes live in `Jellyfin.Plugin.Zooid.Tests/Fakes/`.

## C# Tests

Tests use xUnit with plain `Assert`. There is no mocking library.

```csharp
/// <summary>
/// Equal values adopt the incoming version without a write.
/// True: a copy that already matches raises nothing and ends the loop.
/// False: every hint would be written back and re-hinted forever.
/// </summary>
[Fact]
public void Decide_EqualValues_Adopts()
{
    var local = Version("source-a", 1);
    var incoming = Version("source-b", 2);

    var result = VersionDecider.Decide(local, incoming, valuesEqual: true);

    Assert.Equal(VersionDecision.Adopt, result);
}
```

### Naming and Comments

* Name the class `<Subject>Tests` and each method `Method_Scenario_Expectation`.
* Give the class a one sentence summary of what its subject must guarantee.
* Give each test the three line summary. What it proves, what passing means, and what failing would cause.

### Writing a Test

* Arrange, act, and assert, separated by blank lines.
* Assert one behavior per test. Several asserts are fine when they check one outcome.
* Use `[Theory]` with `[InlineData]` for one rule over several inputs.
* Test the edges. Null, empty, the largest value, a cancelled token, a peer that answers with an error, and a peer that never answers.
* Never sleep. Pass a clock or a delay in, and control it from the test. `ManualTimeProvider` in `Fakes/` is the clock.
* A test that must use real time joins `RealTimeCollection`, which runs its members one at a time. Real timing fails under parallel load.
* A test that fails once in many runs has found a race. Fix the source or the test, and never run it again until it passes.
* A test never reaches the network. Use a stub `HttpMessageHandler`.

### Stores

* Use a real SQLite file in a temp folder, and delete it in `Dispose`.
* Open it through `SyncSchema` so the test creates the same schema as the plugin.
* When a schema version is added, test its step by writing the schema before it by hand, opening it, and checking the result.

### Fakes

Write fakes by hand and share them.

| Fake | Stands in for |
| :--- | :--- |
| `FakeConfigManager` | The plugin configuration |
| `FakeClientFactory` | The factory that builds a `SourceServerClient` |
| `StubHandler` | An `HttpMessageHandler` that answers from a function |
| `ScriptedHandler` | An `HttpMessageHandler` that answers in sequence |
| `ManualTimeProvider` | The clock, moved by the test |
| `InterfaceStub` | Any interface a test needs but does not exercise |
| `ActivityLogStub` | Jellyfin's activity log, read back by `ActivityFeed` |
| `ConnectNetwork`, `ConnectNode` | Servers that join, introduce, and call each other. Signed calls go through each node's real `RequestSigner` and `ZooidSignedFilter` |
| `ControllerTestHarness` | The services a route needs, with a signed caller, for calling a controller straight |
| `NoLinks` | A link registry in which no path is a link |

* Keep each fake in `Fakes/`, one per file, with a header comment like any other class.
* Never copy a fake into a test file. Extend the shared one.
* A fake records what it was asked so the test can assert on it. A handler the code calls in parallel records under a lock, since a plain `List` can lose an entry.

```bash
dotnet test
```

## JavaScript Tests

JS tests run on node's own test runner with Stolon's fake DOM and no dependencies.

```js
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { formatLag } from '../../Jellyfin.Plugin.Zooid/Web/zooid_shared.js';

test('formatLag shows minutes for a lag under an hour', () => {
    assert.equal(formatLag(90), '2 minutes');
});
```

```bash
node --test 'Jellyfin.Plugin.Zooid.Tests/js/*.test.mjs'
```

* Name each test as a sentence about the behavior.
* Test logic, not layout. Move logic out of event handlers into exported functions so a test can call them.
* Use Stolon's `fake-dom.mjs` when a function needs elements.
* The tests load Stolon's bundle from `../stolon/dist/`. Keep that checkout on the Stolon version the csproj names, or the tests run against a different Stolon than the plugin ships.
* Test a page through `installPage` and `loadScript` in `support.mjs`. Dispatch `viewshow` on the view, since Stolon sets the tabs and loads the page when it shows.
* Answer the page's requests by replacing `ApiClient.fetch` before the script loads, and assert on the requests it recorded.
* Read a status line with `statusText`, which leaves out the icon Stolon adds.
* The fake DOM keeps a table cell's content as markup and fills rows on a timer the tests stub, so a test finds a row by the data the route answered for it, not by its text.
* A paginated table shows nothing until its first `load()`. A page that redraws its table calls `load()` the first time and `refresh()` after.
* Count card labels are one word, and a page test checks it.
* Assert on what a Stolon component shows or saves, such as its text and the saved config. Never assert on Stolon's inner markup beyond a documented class.

## Cross Checks

Two tests tie the code to the pages and the docs, so a rename cannot leave a page or a doc behind.

* `Api/PageRouteTests.cs` reads every path a page in `Web/` calls through `apiRequest(...)` or an `endpoint:` and fails when no controller answers it with that method. Write a page's paths as literals, or as a literal followed by `+`, so the test can read them.
* `Api/ApiDocsTests.cs` fails when `docs/API.md` misses a route, names one that does not exist, or writes a `/zooid/` path in anything but lowercase.

When either fails, fix the page or the doc, never the test.

## Signed Routes

* A route behind `ZooidSignedFilter` is tested through the filter, not around it. `ConnectNetwork` delivers every call through the real filter, and `Api/ZooidSignedFilterTests.cs` covers the filter on its own.
* A route that throws answers unsigned, since the error is written after the filter. Test that a failure reads as the server's error, never as "did not match its signature".
* A peer route that reads a file or an item needs a test for a **Plays as** user that was deleted. It must read nothing, as `CatalogService.TryViewer` says.
* A route that lists anything about items, even removed ones, needs a test that a library not offered to the caller stays out.
* Every connection pick honors the connection's **Sync types** through `SourceServer.Takes`. A test of a new pick turns one type off on one connection and checks it is left out.

## Pool Scenarios

`tools/integration/run.py` runs three Jellyfin servers, `source-a`, `source-b`, and `local`, with the plugin built from this checkout. See [documentation.md](documentation.md#the-docker-pool) for addresses, credentials, and its rules.

```bash
python3 tools/integration/run.py up
```

```bash
python3 tools/integration/run.py scenarios links chaos
```

```bash
python3 tools/integration/run.py reset
```

```bash
python3 tools/integration/run.py test
```

`scenarios` runs every scenario whose title holds any of the words. `test` builds, seeds, and runs every scenario. A full run takes about an hour. Docker must be running first. The pool also runs an nginx reverse proxy in front of `source-a`, set up as `docs/ReverseProxy.md` says, for the reverse proxy scenario.

`up` also rebuilds the plugin into a running pool, which is how to look at a page change at `http://localhost:8113`.

### Writing a Scenario

```python
def scenario_reorder_rehomes(creds, apis):
    local = apis["local"]
    configure_local(creds, local, ["source-b", "source-a"])
    run_task(local, "ZooidUpdateTables")
    rows = content_rows(local)
    expect(rows["Shared Movie (2020).mp4"]["ServerName"] == "source-b", "shared title re-homed to the new first server")
```

* Name the function `scenario_<area>_<behavior>` and give it a one line docstring.
* Add it to `SCENARIOS` as `("<what it proves>", scenario_<name>)`. Start the title with its area, since `scenarios` filters on the words in the title.
* Write each `expect` message as the thing that should be true, in lowercase.
* Leave the pool as you found it. Put back any setting the scenario changed.
* Use the seeded titles and users. Add seed data to `seed_media` rather than inside a scenario.

### Rules

* Run `reset` before a full `test`. Leftover link rows trip the prune safety limit.
* Never sign in as admin from another script during a run. It revokes the harness token.
* Never open `sync.db` with sqlite on the host while the pool is up.
* Run `reset`, then `test`, before every release.
* `GET /Zooid/Items` returns at most 200 rows a page. A scenario that needs more pages through them.
* When one scenario fails, read the server logs for that moment before anything else. Then run it alone with `scenarios`. Call it a timing fault only when the logs show the cause and the scenario passes alone, and report it either way.
* A run on an earlier build proves nothing about this one. Run the pool again after any change to C#, to the Stolon version, or to a page script.
* A run builds the plugin once, when it starts. A failure in a run that started before a fix landed is the old code's. Check the build time in the log before chasing it.
* The pool runs as the compose project `zooidpool`. When `up` fails with "No such container" for a pool container, Docker Desktop holds a broken record of it. Restart Docker Desktop, then run `up` again.
* After a change to the sync database schema, run `reset` first. A pool kept from an older schema tests the migration, not the feature.

## Matrix

`tools/integration/matrix.py` seeds films on `n1`, syncs them out, then changes them the ways a real library changes. A re-encode, a new container, a rename, a moved folder, and a removal. Each other server must end up holding exactly what `n1` holds.

| Shape | Pool |
| :--- | :--- |
| `1:1` | `n2` pulls from `n1` |
| `1=1` | `n1` and `n2` sync with each other |
| `1:2` | `n2` and `n3` each pull from `n1` |
| `1:1:1` | `n1`, `n2`, and `n3` all sync with each other |
| `1+3` | `n2`, `n3`, and `n4` pull from `n1` and sync with each other |

```bash
python3 tools/integration/matrix.py run 1:1 1=1 link hints
```

```bash
python3 tools/integration/matrix.py reset
```

* With no arguments every shape runs as copies and as links with live changes on, and `1:1` also runs with live changes off.
* `interrupt`, `holders`, `own`, and `idle` run single rounds.
* The matrix servers answer on ports 8121 to 8124.
* Run the matrix for any change to how content or links follow file changes.

## Checklist

* [ ] Every changed source file has tests, in the mirrored folder.
* [ ] A bug fix has a test that fails without it.
* [ ] Edges are covered, including null, empty, cancelled, and a failing peer.
* [ ] Fakes come from `Fakes/`.
* [ ] `dotnet test` passes.
* [ ] The JS tests pass.
* [ ] `PageRouteTests` and `ApiDocsTests` pass after any route or page change.
* [ ] Matching pool scenarios pass for any change between servers.
* [ ] The matrix passes for any change to how files follow the source.
