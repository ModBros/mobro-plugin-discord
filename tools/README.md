# Tools

Development only, not part of the plugin.

## FakeDiscord

A made-up Discord: named pipe and token endpoint on this PC, with invented people.

```
dotnet run --project tools/FakeDiscord [-- --reset]
```

It prints `MOBRO_DISCORD_FAKE=...`. Set that variable for the plugin or the spike (debug build). With `--reset` it undoes
mute and deafen when the app that changed them disconnects.

## DiscordSpike

Asks the real Discord what its documentation leaves open. Prints no names, IDs, codes or tokens. The login is kept
encrypted for the current Windows user in `%LOCALAPPDATA%\ModBros\MoBro\plugin-data\modbros_discord_dev_spike`.

Set `MOBRO_DISCORD_CLIENT_ID` to the application ID, then `dotnet run --project tools/DiscordSpike -- <command>`:

| Command | What it does | Changes Discord |
|---|---|---|
| `probe` | Finds the pipe and connects | no |
| `pace [seconds]` | Connects again and again, shows how long Discord takes to answer | no |
| `login` | Asks for permission in Discord, exchanges the code without a secret | no |
| `refresh` | Renews the login without a secret and connects twice | no |
| `read [seconds]` | Voice settings, fields of channel and people, number of events | no |
| `hold mute\|deaf [--observer]` | Changes the value, disconnects, shows whether it stays, restores it | yes |
| `lock` | Sets mute to the value it has, to see whether another app blocks it | yes, same value |
| `watch [seconds]` | Runs the plugin without MoBro and prints which values change, without names | no |
| `revoke` | Ends the login and deletes it | no |

Commands that change something need `--allow-changes`.
