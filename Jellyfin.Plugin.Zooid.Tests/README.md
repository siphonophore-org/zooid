# Tests

## Unit Tests

Run with no setup:

```
dotnet test
```

The tests use xUnit with plain `Assert` and no mocking library. See [skills/testing.md](../skills/testing.md) for how to write them.

### Layout

Each test file sits in the folder that mirrors the source file it tests, so `Jellyfin.Plugin.Zooid/Services/Queue/VersionDecider.cs` is tested by `Services/Queue/VersionDeciderTests.cs`. The test namespace follows the folder.

| Folder | Tests |
| :--- | :--- |
| `Configuration/` | `PluginConfiguration` |
| `Api/` | Routes and their attributes |
| `Models/` | Models, DTOs, and comparators, in the source's subfolders |
| `Services/` | Stores, connections, clients, links, depots, the queue, and peers, in the source's subfolders |
| `Tasks/` | Scheduled tasks and their base classes |
| `Utilities/` | Helpers and streams |
| `Fakes/` | Shared fakes, one per file |
| `js/` | Page tests, run with `node --test` |

`PluginTests.cs` covers `Plugin.cs`, and `StableSecretProtectionTests.cs` covers the secret protector the plugin builds on Stolon.

### Fakes

`Fakes/` holds the stand-ins tests share, one per file. The ones most tests reach for:

| Fake | Stands in for |
| :--- | :--- |
| `FakeConfigManager` | The plugin configuration manager |
| `ConnectNetwork` and `ConnectNode` | Servers that join, introduce, and sign calls to each other, through each node's real signer and signed route filter |
| `ControllerTestHarness` | The services a route needs, for calling a controller directly |
| `FakeClientFactory` | The client factory, for tests that never reach a source |
| `FixedProvider` | The database provider, handing back one database |
| `StubHandler` | An `HttpMessageHandler` that answers from a function |
| `ScriptedHandler` | An `HttpMessageHandler` that answers in sequence |
| `InterfaceStub` | A large Jellyfin interface, recording every call |
| `ManualTimeProvider` | A clock the test moves by hand |
| `ActivityLogStub` | Jellyfin's activity log, read back by `ActivityFeed` |
| `NoLinks` | A link registry in which no path is a link |

### Cross Checks

Two tests tie the code to its pages and docs.

* `Api/PageRouteTests.cs` reads every path a page in `Web/` calls and fails when no controller answers it with that method.
* `Api/ApiDocsTests.cs` fails when `docs/API.md` misses a route, names one that does not exist, or writes a `/zooid/` path in anything but lowercase.

## Page Tests

```
STOLON_ROOT=../stolon node --test 'Jellyfin.Plugin.Zooid.Tests/js/*.test.mjs'
```

Run from the repository root, with Stolon checked out beside it. The pages load in a small fake DOM.

## Docker Pool

`tools/integration/run.py` runs three Jellyfin servers in Docker, source-a, source-b, and local, with the plugin built from this checkout, plus an nginx reverse proxy in front of source-a. It joins them with join codes and drives every module across them, links and depots included.

```
python3 tools/integration/run.py test        # build, start the pool, and run every scenario
python3 tools/integration/run.py scenarios links chaos   # scenarios whose title has any of these words, on the running pool
python3 tools/integration/run.py up          # build and start the pool, signed in and seeded
python3 tools/integration/run.py reset       # throw the pool away and start fresh
python3 tools/integration/run.py down        # stop it
```

The servers answer on ports 8111, 8112, and 8113, and the admin password is in `tools/integration/.state/credentials.json`. Local has a small 64 MB disk at `/media-tiny`, so a scenario can fill the free space floor for real. The `links` scenarios cover playback, seeking, transcoding, subtitles inside a file, media info and trickplay images from the source, direct play per user, the link check, the link cache and its rules, the stream limit, speed limits, versions under a bitrate limit, hostile requests, a source going down, restarts, renames, removals, and more. The `chaos` scenarios kill the source mid-stream, tamper with links, lose the link key, fuzz every route, and link three hundred films at once.
