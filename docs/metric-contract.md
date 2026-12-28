# Metric contract: Discord plugin

Contract version **0.1**, may still change until the first release. This is what the plugin `modbros_discord` offers to
widget packs and layouts. The full ID in a layout is `modbros_discord.<id>`. A test compares the tables with the plugin.

## Rules

- **One value per metric.** People are 25 fixed slots with two digits. Listen to `voice_user_count` and show only the slots in use.
- **Unknown is `null`**, never `0`, `-1` or an empty text (only `voice_speaking_names` is empty while nobody speaks). Every field of an empty slot is `null`. Without a connection
  everything is `null` except the connection and the last action. Without a voice channel the counts are `0`.
- **Text is shown as it is, except for `<`.** MoBro removes HTML tags from text values and drops values that are JSON. So the
  plugin sends `‹` instead of `<`, and an invisible character in front of a name such as `[1]`.
- **Only the voice channel the user is in.** Discord does not tell who is in other channels.
- **People keep their place** while they stay. If somebody leaves, everybody below moves up. The user is always slot 1, or not
  in the list at all (plugin setting "Show yourself"). For people who were there first, the order is the one Discord sends.
- **Speaking** changes the moment Discord reports it. A widget should fade the ring itself, short pauses in a sentence count
  as silence.
- **No IDs of their own.** Channels and servers come without an ID. The address of a profile picture contains the number of the
  Discord account, Discord offers no other one.
- **Lists as text** (`*_names`) are for reading, separated by commas. Never take them apart, a name can contain a comma: use the slots.
- **Categories, groups and labels** can change, IDs do not. The builder filters by category and searches labels and descriptions.

## Connection

| ID | Type | Description |
|---|---|---|
| `connection_state` | Text | `closed` (Discord does not run on this PC), `connecting` (can take 30 seconds, Discord slows down frequent connections), `unreachable` (Discord does not answer), `waiting_for_user` (Discord shows the question), `login_required` (the user said no or logged out: offer the action `login`), `not_allowed` (the account is no tester of the app), `connected` |
| `connected` | Boolean | `true` only while connected. |
| `connection_error` | Text | Reason in English, `null` if there is none. |

## Voice channel

| ID | Type | Description |
|---|---|---|
| `voice_connected` | Boolean | Whether the user is in a voice channel or call. |
| `voice_channel_name` | Text | `null` for a private call without a name. |
| `voice_server_name` | Text | `null` in private calls. |
| `voice_user_count` | Numeric | Everybody in the channel, including the user. |
| `voice_user_names` | Text | Everybody of the list as one text, `Alex, Sam`. At most 25, then `+3`. |
| `voice_user_overflow` | Numeric | People that do not fit into the slots, for "+3". |
| `voice_speaking_count` | Numeric | People speaking right now. |
| `voice_speaking_names` | Text | Everybody who speaks right now as one text. Empty text while it is quiet, `null` without a channel. |
| `voice_last_speaker_name` | Text | Who started to speak last. Stays until the channel changes. |
| `voice_ping` | Numeric | Milliseconds, average of the last pings. Updates every 5 seconds. |

## The user

| ID | Type | Description |
|---|---|---|
| `self_name` | Text | Display name, not the name on the server. |
| `self_avatar_url` | Text | Address of a PNG with 128 pixels. |
| `self_muted` | Boolean | Whether the microphone is off. Also `true` while deafened, as in Discord. Works without a voice channel. |
| `self_microphone_on` | Boolean | The opposite of `self_muted`, for widgets that show `true` in green. |
| `self_deafened` | Boolean | Whether the sound of Discord is off. Works without a voice channel. |
| `self_speaking` | Boolean |  |
| `self_server_muted` | Boolean | Muted by a moderator, the user cannot change that. `null` without a voice channel. |
| `self_server_deafened` | Boolean | Deafened by a moderator. `null` without a voice channel. |

## People

`NN` is `01` to `25`.

| ID | Type | Description |
|---|---|---|
| `voice_user_NN_name` | Text | Name on the server, otherwise the display name. |
| `voice_user_NN_avatar_url` | Text | Address of a PNG with 128 pixels. People without a picture get the one of Discord. |
| `voice_user_NN_speaking` | Boolean |  |
| `voice_user_NN_muted` | Boolean | By themselves or by a moderator. |
| `voice_user_NN_deafened` | Boolean | By themselves or by a moderator. |
| `voice_user_NN_is_self` | Boolean |  |

## Actions

| ID | State | Description |
|---|---|---|
| `mute_toggle`, `mute_on`, `mute_off` | `self_muted` | Turning the microphone on also ends deafen, as in Discord. |
| `deafen_toggle`, `deafen_on`, `deafen_off` | `self_deafened` | |
| `channel_leave` | `voice_connected` | Leaves the voice channel or call. |
| `login` | `connected` | Shows the question in Discord again. Only in `login_required` and `not_allowed`. |
| `logout` | `connected` | Ends the access at Discord and deletes the login on this PC. The plugin does not ask again on its own until it restarts. |

How the last action went:

| ID | Type | Description |
|---|---|---|
| `last_action` | Text | See below. |
| `last_action_id` | Text | For example `mute_toggle`. |
| `last_action_at` | DateTime | When it started or ended, in UTC. Changes with every press. |
| `last_action_error` | Text | The reason in English, `null` if it did not fail. |

`last_action` uses the codes that the ModBros plugins share:

- `-`: no action yet since the plugin started.
- `busy`: started, no answer yet.
- `ok`: Discord did it. For `login`: Discord is about to ask, `connection_state` tells the rest.
- `not_connected`: there is no connection to Discord, or it broke.
- `not_possible`: not in this state, for example no voice channel, or Discord ignored the change because another
  program controls the voice settings.
- `no_reaction`: Discord did not answer in time.
- `failed`: anything else, for example Discord refused it.
