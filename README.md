# mobro-plugin-discord

![GitHub tag (latest by date)](https://img.shields.io/github/v/tag/ModBros/mobro-plugin-discord?label=version)
![GitHub](https://img.shields.io/github/license/ModBros/mobro-plugin-discord)
[![MoBro](https://img.shields.io/badge/-MoBro-red.svg)](https://mobro.app)
[![Discord](https://img.shields.io/discord/620204412706750466.svg?color=7389D8&labelColor=6A7EC2&logo=discord&logoColor=ffffff&style=flat-square)](https://discord.com/invite/DSNX4ds)

**Voice Control for Discord**, a plugin for MoBro

Show who is in your current Discord voice channel and who is speaking on your [MoBro](https://mobro.app) dashboard,
and mute or deafen yourself with a tap.

Requires MoBro 1.8 or later.

> Not released yet. Until Discord approves the app, it only works for invited testers.

---

## Documentation

For more information, features, setup and configuration, please refer to
the [MoBro Marketplace Page](marketplace.md).

- [Privacy](PRIVACY.md)
- [Metric contract](docs/metric-contract.md) for widget packs and layouts
- [Tools](tools/README.md) for development without a real Discord

## Which data it reads

The plugin talks to the Discord app on the same PC through the official
[RPC interface](https://docs.discord.com/developers/topics/rpc) and logs in as a public client (PKCE, no client secret).

| Permission | Used for |
|---|---|
| `rpc` | Connect, read the current voice channel and the name of its server |
| `rpc.voice.read` | Who is in the channel, who is speaking, own mute and deafen |
| `rpc.voice.write` | Mute, deafen and leave the channel with a button |

Nothing is sent to ModBros or saved, except the login: encrypted for the Windows user, in
`%LOCALAPPDATA%\ModBros\MoBro\plugin-data\modbros_discord`. IDs, names and tokens never end up in the log. Together with the channel
Discord also sends its latest chat messages, the plugin ignores them.

## Development

```
dotnet build
dotnet test tests/Plugin.Discord.Tests
```

A debug build connects to nothing until `MOBRO_DISCORD_CLIENT_ID` or `MOBRO_DISCORD_FAKE` is set.

| Folder | Content |
|---|---|
| `Rpc` | The pipe to the Discord app: frames, commands, events |
| `Auth` | Login, renewal, encrypted storage |
| `State` | Everything the plugin knows, turned into metric values |
| `Metrics` | List of all metrics, publishing of changed values |
| `Actions` | What dashboard buttons can do |
| `tools` | A made-up Discord and a test program for the real one |

Discord accepts about two connections per minute and answers further ones up to 30 seconds late. So the plugin waits instead of
trying again, and renews the login before it connects.

### Release

Discord only lets invited testers use the app "MoBro" until it approves it. The app is a **Public Client** with the redirect
`http://127.0.0.1:8765/callback`. Never create a client secret for it. Discord does not allow its Application ID in the code of an open
source project, so the build takes it from the environment. Never write it into this repository. Without it nobody can log in. Forks
need an app of their own.

1. Set `VersionPrefix` in `Plugin.Discord.csproj` and the date in `CHANGELOG.md`.
2. Copy the Application ID from the [developer portal](https://discord.com/developers/applications), set it as
   `MOBRO_DISCORD_RELEASE_CLIENT_ID` and build the package: `mobro publish .`
3. Create a Git tag with the version.

## Disclaimer

This plugin is created and provided by ModBros, with no affiliation to or endorsement by Discord Inc. Discord is a trademark of
Discord Inc.

## SDK

This plugin is built using the [MoBro Plugin SDK](https://github.com/ModBros/mobro-plugin-sdk).  
Developer documentation is available at [developer.mobro.app](https://developer.mobro.app).
