# Documentation

How to write the README, the docs site, screenshots, and release notes for this plugin. It applies to every page under `docs/`, to `README.md`, and to the `changelog` in `build.yaml`.

## The One Rule

Documentation describes the release it ships with. It reads as if this version were the only one that ever existed.

* Write what the plugin does. Never write what it used to do, what it no longer does, or what it now does.
* Write how a feature works. Never write that a bug was fixed, a problem is gone, or a limit was lifted.
* History belongs in the release notes. See [Release Notes](#release-notes).

| Do not write | Write |
| :--- | :--- |
| Links now survive a restart. | Links survive a restart. |
| The Stream direction was removed. | Leave it out. |
| The page no longer asks twice. | The page asks once. |
| Fixed an issue where scans missed items. | A scan hears every server that holds an item. |
| New in this release, Precedence decides... | Precedence decides... |

Quote an on-screen message exactly as the code writes it, even when it reads "the file is no longer on the source". Everywhere else, leave out "now", "no longer", "new", "changed", and "fixes".

A version number belongs in docs only when the reader needs it to act, such as the minimum Jellyfin version. Keep those facts in [Installation](../docs/Installation.md) and [Versioning](../docs/Versioning.md), and name the version outright instead of "this release". Example version strings in samples are `12.4.0.0`.

Leave out compatibility notes for peers the plugin does not support. The plugin requires Jellyfin 12.4, so text about 12.2 peers describes servers that cannot be in the pool.

## Writing Style

### Sentences

* Use present tense and plain declarative sentences.
* Describe the system in the third person. "Zooid copies the file."
* Address the reader in the second person only in steps. "Turn on **Zooid** in the library's metadata settings."
* State one fact per sentence. Aim for 20 words or fewer and split anything over 30.
* Use no contractions. Write "cannot", not "can't".
* Use no em dashes, en dashes as dashes, or semicolons. Split the sentence, or join it with a comma and "and".
* Use colons only to introduce a list or a code block.
* Use parentheses rarely. Move the aside into its own sentence.
* End every sentence with a period.
* Write compounds as separate words the way the UI does, such as "one time setup" and "sign in".
* Write one paragraph per line. Never hard wrap prose.
* Use no marketing words such as "powerful", "seamless", "easily", or "simply".
* Write examples with generic names. Use `source-a`, `source-b`, `local`, and `viewer`, never a real server, person, or address.

### Headings

* Use Title Case for every heading. "## Live Changes Between Servers".
* Page titles are `#` and appear once per page.
* Name the thing, not the action, unless the section is a procedure. "## Settings" and "## Add the Plugin Repository" are both correct.
* Never rename a heading without fixing its anchors. `mkdocs build --strict` fails on a broken anchor.

### UI Names

* Write a label exactly as the page shows it, in bold. **Send changes after (seconds)**.
* Write a path through the UI with `>` between the steps, in bold. **Dashboard > Plugins > Zooid > Settings**.
* Write a tab as its label, in bold. **Content**, **Connections**, **Storage**, **Statistics**, **Settings**.
* Quote activity log names and on-screen messages in double quotes. "Zooid needs attention".
* Write routes, files, settings keys, and values in code. `POST /Zooid/Tasks/{taskKey}/Run`.

A docs page and the UI must use the same word for the same thing. When a label changes, search `docs/` for the old one and change it everywhere in the same commit.

## Site Structure

The docs site is MkDocs with the Material theme, built from `docs/` by `mkdocs.yml` and published to `https://zooid.siphonophore.org/`.

### Navigation

Keep the nav in this order.

1. **Overview** (`index.md`). What the plugin is, the risk warning, and the key ideas.
2. **Getting Started**. Installation, Setup, and Examples, which walks through whole setups of several servers, such as a parent and child, equals in a circle, and friends with a depot.
3. **Sync Types**. One page per sync type.
4. **Features**. One page per feature that spans sync types.
5. **Reference**. Connections, Reverse Proxy, API, and Versioning.
6. **Development**. [Architecture](../docs/Architecture.md), then building and testing.

Name page files in PascalCase with no spaces, such as `LiveChanges.md`.

## Architecture

[docs/Architecture.md](../docs/Architecture.md) maps how the parts of the plugin connect and the rules that hold across all of them. It is the page a new contributor reads first.

Review it after every change, and update it in the same commit when the change affects any of these.

* A part is added, removed, renamed, or moved to another folder.
* A part calls a different part, or data takes a different path.
* A scheduled task, hosted service, controller, or database table is added or removed.
* A rule that holds everywhere changes, such as no echoes, one hop, or how versions decide.
* The protocol or schema version changes.

Name classes and files exactly as the code does, in code format, with the folder when it is not obvious. Never link to source files, since the docs build refuses links outside `docs/`. A wrong name on this page sends every reader to the wrong file, so check each one against the code.

### Page Templates

A sync type page follows this shape.

```markdown
# Content Syncing

One sentence that says what this sync type copies.

## Settings

* **Setting Name** does one thing.

## <Feature Sections>

## Live Changes Between Servers
```

A feature page opens with one sentence on what the feature is, then one section per question a reader asks, then **Security** and **Limitations** where they apply.

An API route follows this shape. Write every Zooid path in lowercase, on every page, since Jellyfin's routes match without regard to case. JSON field names keep their own case, since they are matched exactly. `ApiDocsTests` fails on an uppercase path, and on a route the page misses or names wrongly.

````markdown
### POST /zooid/example?serverkey={key}

One sentence on what the route does and who calls it.

```json
{ "Example": true }
```

| Status | Meaning |
| :--- | :--- |
| `200` | The change was saved |
````

### Settings References

List settings as bullets in the order the page shows them. Start each with the label in bold and follow it with a verb.

```markdown
* **Detect updated files** downloads a file again when its size changes on the source.
```

When a page has many settings with defaults, use a table instead.

| Setting | What it does | Default |
| :--- | :--- | :--- |
| **Detect updated files** | Downloads a file again when its size changes on the source | On |

Table cells have no closing period. Keep them to one sentence.

### Troubleshooting

Write trouble as a table of what the reader sees and what to do.

| Reason | What to do |
| :--- | :--- |
| linking is not allowed for *server* here | Turn on **Allow linking** in the source's editor for the linking server's connection |

Put the exact on-screen text in the first column. Use italics for a placeholder inside it, such as *server*.

### Admonitions

Give every admonition a short title.

```markdown
!!! warning "Use at your own risk"
    One or two sentences.
```

* `note` for a detail the reader needs.
* `tip` for a better way to do something.
* `warning` for anything that can lose data or break a server.
* `info` for a requirement, such as both servers running the plugin.

### Links

* Link pages relatively with their `.md` name, such as `[Links](Links.md#the-link-cache)`.
* End a Getting Started page with one "Next" line, such as `Next: [Setup](Setup.md).`
* Link to Stolon's README for a shared component instead of describing it again.

## README

The README is a landing page. The docs site holds the detail.

1. The icon, `<img src="docs/assets/icon.png" alt="Zooid" width="96" align="left">`, then a one paragraph pitch and `<br clear="left">`.
2. `## Documentation`. One sentence on what the docs cover, a bold link to the site, then the repository URL for Jellyfin in a code block.
3. `## Use At Your Own Risk`. The same words as the warning on `docs/index.md`.

Use `##` for README headings. Keep the README under 40 lines.

## Screenshots

### How to Take Them

Take every screenshot with the kit in [tools/screenshots](../tools/screenshots/README.md). It serves the plugin's real pages with jellyfin-web's real styles and a stand-in server that holds a generic pool, and writes each PNG to `docs/screenshots/`. Its README says how to run it, how to retake every shot, and how to retake only some.

* Capture every page, dialog, and sidecar a docs page describes. A new subject is one more entry in the kit.
* Capture the dark theme only, which is Jellyfin's default.
* Keep every name generic. New sample data goes in the kit's stand-in server.
* Fill lists, counts, and badges so each shot shows what the text around it describes.
* Hide nothing with editing. When a value is private, change the sample data instead.
* Look at every PNG the kit writes before committing it.

### Sizes

| Kind | Size | How |
| :--- | :--- | :--- |
| Page or section | 800 wide at 2x | The page at 800 px, cropped to the content or to the section |
| Dialog or sidecar | 800 wide at 2x | The page at 800 px, cropped to the dialog or sidecar |
| Phone | 375 wide at 2x | The page at 375 px |

The kit crops out the Jellyfin header.

### Names and Placement

* Save a whole page to `docs/screenshots/`, and a section, sidecar, or dialog of a page to `docs/screenshots/settings/`.
* Name the file in Title Case after what it shows, with spaces. Add ` Phone` to the name of a phone shot.
* Link with `%20` for spaces and alt text that names the subject. `![Page Name](screenshots/Page%20Name.png)`.
* Place two related shots side by side in a table whose header row holds the captions.

```markdown
| Page Name | Page Name on a phone |
| :---: | :---: |
| ![Page Name](screenshots/Page%20Name.png) | ![Page Name on a phone](screenshots/Page%20Name%20Phone.png) |
```

### When to Retake

Retake a screenshot in the same commit as any change that alters what it shows, including a label, a tab, a layout, or the Jellyfin version in the header. A new Stolon version can change how every component looks, so retake every screenshot when it is raised. Then compare each PNG with the one before it. The stand-in pool is dated from the day of the run, so dates and times differ on every run, and any other difference comes from Stolon or the plugin. A screenshot that shows a tab or label the plugin does not have is a bug.

## The Docker Pool

The pool runs three Jellyfin servers with the plugin built from this checkout. Use it for manual checks and for the scenarios in [testing.md](testing.md#pool-scenarios).

Docker and the dotnet SDK must be on the path. The scripts use only the Python standard library.

```bash
python3 tools/integration/run.py up
```

| Server | Address |
| :--- | :--- |
| `source-a` | http://localhost:8111 |
| `source-b` | http://localhost:8112 |
| `local` | http://localhost:8113 |

The admin user is `admin`, and the password is in `tools/integration/.state/credentials.json`. A `viewer` user exists on every server. The servers reach each other at `http://<name>:8096`.

```bash
python3 tools/integration/run.py down
```

```bash
python3 tools/integration/run.py reset
```

`down` stops the pool and keeps its state. `reset` deletes the state, the media, and the credentials.

* Run `reset` before a full `test` run. Leftover link rows trip the prune safety limit.
* Never sign in as admin from another script while `test` or `scenarios` runs. It revokes the harness token.
* Never open `sync.db` with sqlite on the host while the pool is up. The container gets disk I/O errors.

`up` on a running pool rebuilds the plugin into it. Reload the page afterward, since the dashboard caches scripts.

## Installing a Build by Hand

```bash
./build.sh
```

The zip lands in `dist/`. Unzip it into `<config>/plugins/Zooid_<version>/` on any Jellyfin 12.4 server and restart the server.

## Building the Docs

```bash
pip install mkdocs==1.6.1 mkdocs-material==9.7.7
```

```bash
mkdocs serve -a 127.0.0.1:8765
```

```bash
mkdocs build --strict
```

Run the strict build before every docs commit. CI runs the same build and refuses broken links, anchors, and nav entries.

## Release Notes

Release notes live in the `changelog` of `build.yaml`, under four keys. The release notes take them, and the Siphonophore manifests copy those, so every line reaches users' plugin catalogs.

| Key | Holds | Voice |
| :--- | :--- | :--- |
| `added` | A feature that did not exist | The feature name, then what it does |
| `changed` | Behavior a user will notice | The new behavior, in present tense |
| `fixed` | A bug | What went wrong in past tense, then the fix in present tense |
| `developer` | Routes, schema, tests, and tooling | Plain statements for other developers |

```yaml
changelog:
  added:
    - Precedence, for metadata and people. Newest lets a lower ranked server be heard
  fixed:
    - A scan only heard the highest ranked server. Every server that holds an item is heard
```

* This is the one place that may say "now", "no longer", and "was".
* Write full sentences with no closing period.
* Write one entry per change a user would notice. Fold internal steps into the change they serve.
* Name UI labels exactly as the page shows them, without bold or backticks.
* Name the Stolon version in `developer`, with what it replaced locally.
* Give a new or changed route or query parameter a `developer` line, and document it in [API](../docs/API.md) in the same commit.

## Commit Messages

* Write an imperative sentence in sentence case with no closing period. "Take provider ids that differ only by case as one id".
* Describe the behavior, not the files. Use no prefixes such as `fix:` or `feat:`.
* Add a body of plain paragraphs, wrapped at 72 characters, when the reason is not obvious.
* Commit docs and screenshots with the change they describe.

## Checklist

* [ ] Nothing describes an earlier version, a removed feature, or a fixed bug.
* [ ] Every UI label matches the page exactly and is bold.
* [ ] Every heading is Title Case.
* [ ] No em dashes, semicolons, or contractions.
* [ ] Every screenshot matches the current UI and comes from the screenshot kit.
* [ ] [Architecture](../docs/Architecture.md) was reviewed and matches the code.
* [ ] Every term matches [glossary.md](glossary.md).
* [ ] `mkdocs build --strict` passes.
* [ ] `build.yaml` has a changelog entry for any change a user would notice.
