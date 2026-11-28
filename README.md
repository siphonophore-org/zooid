<img src="https://raw.githubusercontent.com/siphonophore-org/siphonophore/main/brand/zooid/banner.svg" alt="Zooid: Part of the Siphonophore project" width="100%">

A Jellyfin plugin that keeps several Jellyfin servers in step. Servers connect with a one time join code and sign every call to each other. It syncs **Content**, **Metadata**, and **People** across them, on a schedule and as changes happen.

## What It Does

* **Connects servers with a join code**, and signs every call between them. No API key, password, or user crosses between servers.
* **Syncs Content, Metadata, and People**, on a schedule and as changes happen, each switchable per connection.
* **Copies or links files.** A link streams from the source and takes almost no disk.
* **Depots and pool caches** keep the most watched titles ahead of time on always-on servers, with every piece checked against the source.
* **Works across any shape of pool**, from a parent and child to equals in a circle.

## The Name

A [zooid](https://en.wikipedia.org/wiki/Zooid) is "an animal that is part of a colonial animal." A siphonophore is a colony of zooids that live and work as one, and each Jellyfin server running Zooid is one member of that colony.

## Documentation

Installation, setup, connections, every sync type, and the API are covered in the **[Zooid documentation](https://zooid.siphonophore.org)**.

Plugin repository URL for Jellyfin, from [Siphonophore](https://github.com/siphonophore-org/siphonophore), which also has an unstable channel:

```
https://repo.siphonophore.org/stable
```

## Use At Your Own Risk

This plugin modifies live data on your Jellyfin server. While extensively tested, I maintain this plugin for my personal use case and I do not account for every server configuration. **Always maintain backups of your Jellyfin data and configuration.** By using this plugin, you accept full responsibility for any data loss or issues that may occur.
