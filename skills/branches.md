# Branches

How work moves between `unstable` and `main`.

## The Two Branches

| Branch | Holds | Releases from it |
| :--- | :--- | :--- |
| `unstable` | Feature work, until it is tested. | None |
| `main` | What is released, and patch fixes. | Every release |

No other branch lives on the remote. Work on a local branch, then merge it into one of these two.

## Which Branch

* **Feature.** A feature, a change in behavior, a refactor, or a raised Stolon version goes to `unstable`. It ships in a feature release, which raises `F` in the version.
* **Patch.** A fix for a released bug goes straight to `main`. It ships in a bug release, which raises `B`.

## Dependencies

Renovate opens its dependency pull requests against `unstable`, so a dependency raise ships with the next feature release.

## Sync

`.github/workflows/sync-branches.yaml` merges `main` into `unstable` on every push to `main`. A patch and the version bump after a release reach `unstable` with no step by hand.

A merge that conflicts opens a pull request from `sync/main-into-unstable` into `unstable`. Resolve it there, merge it, and delete the branch.

To sync by hand, start **Sync Branches** from the Actions tab with `sync`.

## Feature Release

1. Test `unstable` on a server.
2. Set the release on `unstable`, per [release.md](release.md).
3. Start **Sync Branches** from the Actions tab with `promote`. It moves `main` to `unstable` and starts the release draft, build, and test runs.
4. Publish the draft release as usual.

`promote` refuses when `unstable` is missing a commit from `main`. Run `sync` first, and merge its pull request if it opens one.

## Patch Release

1. Commit the fix on `main`.
2. Set the release on `main`, per [release.md](release.md), and publish it.
3. The sync carries the fix and the manifest update to `unstable`.

When `main` holds no commit that `unstable` lacks, and everything on `unstable` belongs in the bug release, such as a raised Stolon version, set the release on `unstable` and move `main` with `promote` instead.
