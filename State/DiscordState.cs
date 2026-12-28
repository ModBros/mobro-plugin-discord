using System.Text.Json.Nodes;
using MoBro.Plugin.Discord.Actions;
using MoBro.Plugin.Discord.Rpc;

namespace MoBro.Plugin.Discord.State;

/// <summary>Order of the people in the slots.</summary>
internal enum UserOrder
{
  Join,
  Alphabetical
}

/// <summary>
/// Everything the plugin knows about Discord. Thread safe. Forgets all of it as soon as the connection is gone, because
/// nobody would tell about changes.
/// </summary>
internal sealed class DiscordState(UserOrder order = UserOrder.Join, bool includeSelf = true)
{
  private readonly Lock _lock = new();

  // in the order they joined, as far as known
  private readonly List<VoiceUser> _users = [];
  private readonly HashSet<string> _speaking = [];
  private string _connection = ConnectionStates.Connecting;
  private string? _error;
  private string? _selfId;
  private string? _selfName;
  private string? _selfAvatar;
  private bool? _muted;
  private bool? _deafened;
  private string? _channelId;
  private string? _channelName;
  private string? _serverName;
  private string? _lastSpeaker;
  private double? _ping;
  private ActionResult _lastAction = ActionResult.Nothing;

  public string Connection
  {
    get
    {
      lock (_lock) return _connection;
    }
  }

  public bool InChannel
  {
    get
    {
      lock (_lock) return _channelId != null;
    }
  }

  /// <summary>Whether the own microphone is off. Discord turns it off with deafen, too. Null if unknown.</summary>
  public bool? Muted
  {
    get
    {
      lock (_lock) return MicrophoneOff;
    }
  }

  public bool? Deafened
  {
    get
    {
      lock (_lock) return _deafened;
    }
  }

  private bool? MicrophoneOff => _muted == null ? null : _muted.Value || _deafened == true;

  public void SetConnection(string connection, string? error = null)
  {
    lock (_lock)
    {
      _connection = connection;
      _error = error;
      if (connection == ConnectionStates.Connected) return;

      _selfId = _selfName = _selfAvatar = null;
      _muted = _deafened = null;
      ClearChannel();
    }
  }

  public void SetSelf(JsonObject? user)
  {
    lock (_lock)
    {
      _selfId = user.Text("id");
      _selfName = VoiceUser.NameOf(user);
      _selfAvatar = VoiceUser.AvatarOf(user);
    }
  }

  public void SetVoiceSettings(JsonObject? settings)
  {
    lock (_lock)
    {
      _muted = settings.Flag("mute") ?? _muted;
      _deafened = settings.Flag("deaf") ?? _deafened;
    }
  }

  /// <summary>Replaces the channel and everybody in it.</summary>
  /// <param name="channel">Answer of Discord, null without a channel.</param>
  /// <param name="serverName">Null for a call without a server.</param>
  public void SetChannel(JsonObject? channel, string? serverName)
  {
    lock (_lock)
    {
      var id = channel.Text("id");
      if (id != _channelId) ClearChannel();
      _channelId = id;
      _channelName = channel.Text("name") is { Length: > 0 } name ? name : null;
      _serverName = serverName;
      _users.Clear();
      _users.AddRange(channel.Objects("voice_states").Select(VoiceUser.Read).OfType<VoiceUser>().DistinctBy(user => user.Id));
      _speaking.IntersectWith(_users.Select(user => user.Id));
    }
  }

  /// <summary>Somebody joined, or changed name, mute or deafen.</summary>
  public void SetUser(JsonObject data)
  {
    if (VoiceUser.Read(data) is not { } user) return;

    lock (_lock)
    {
      if (_channelId == null) return;
      var index = _users.FindIndex(entry => entry.Id == user.Id);
      if (index < 0) _users.Add(user);
      else _users[index] = user;
    }
  }

  public void RemoveUser(JsonObject data)
  {
    lock (_lock)
    {
      if (data.Object("user").Text("id") is not { } id) return;
      _users.RemoveAll(user => user.Id == id);
      _speaking.Remove(id);
    }
  }

  public void SetSpeaking(JsonObject data, bool speaking)
  {
    lock (_lock)
    {
      if (data.Text("user_id") is not { } id) return;
      if (!speaking)
      {
        _speaking.Remove(id);
      }
      else if (_users.Find(user => user.Id == id) is { } user)
      {
        _speaking.Add(id);
        _lastSpeaker = user.Name;
      }
    }
  }

  public void SetConnectionStatus(JsonObject data)
  {
    lock (_lock)
    {
      _ping = data.Text("state") == "VOICE_CONNECTED" && data.Number("average_ping") is { } ping ? Math.Round(ping) : null;
    }
  }

  public void SetLastAction(ActionResult result)
  {
    lock (_lock) _lastAction = result;
  }

  private void ClearChannel()
  {
    _channelId = _channelName = _serverName = _lastSpeaker = null;
    _ping = null;
    _users.Clear();
    _speaking.Clear();
  }

  /// <summary>The current value of every metric. Null means unknown or not in use.</summary>
  public Dictionary<string, object?> GetValues()
  {
    lock (_lock)
    {
      var connected = _connection == ConnectionStates.Connected;
      var inChannel = _channelId != null;
      // filled in before the connection counts as connected
      var self = connected ? _users.Find(user => user.Id == _selfId) : null;
      var listed = connected ? Listed(self) : [];
      var values = new Dictionary<string, object?>
      {
        ["connection_state"] = _connection,
        [Ids.Connected] = connected,
        ["connection_error"] = _error,

        [Ids.VoiceConnected] = connected ? inChannel : null,
        ["voice_channel_name"] = connected ? _channelName : null,
        ["voice_server_name"] = connected ? _serverName : null,
        ["voice_user_count"] = connected ? (double)_users.Count : null,
        ["voice_user_names"] = connected && inChannel ? Names(listed) : null,
        ["voice_user_overflow"] = connected ? (double)Math.Max(0, listed.Count - Ids.UserSlots) : null,
        ["voice_speaking_count"] = connected ? (double)_speaking.Count : null,
        ["voice_speaking_names"] = connected && inChannel
          ? Names(_users.Where(user => _speaking.Contains(user.Id)).ToList())
          : null,
        ["voice_last_speaker_name"] = connected ? _lastSpeaker : null,
        ["voice_ping"] = connected ? _ping : null,

        ["self_name"] = connected ? _selfName : null,
        ["self_avatar_url"] = connected ? _selfAvatar : null,
        [Ids.SelfMuted] = connected ? MicrophoneOff : null,
        ["self_microphone_on"] = connected ? !MicrophoneOff : null,
        [Ids.SelfDeafened] = connected ? _deafened : null,
        ["self_speaking"] = connected ? _selfId != null && _speaking.Contains(_selfId) : null,
        ["self_server_muted"] = self?.ServerMuted,
        ["self_server_deafened"] = self?.ServerDeafened,

        ["last_action"] = _lastAction.Code,
        ["last_action_id"] = _lastAction.ActionId,
        ["last_action_at"] = _lastAction.At,
        ["last_action_error"] = _lastAction.Error
      };

      for (var slot = 1; slot <= Ids.UserSlots; slot++)
      {
        var user = listed.ElementAtOrDefault(slot - 1);
        values[Ids.User(slot, "name")] = user?.Name;
        values[Ids.User(slot, "avatar_url")] = user?.AvatarUrl is { Length: > 0 } url ? url : null;
        values[Ids.User(slot, "speaking")] = user == null ? null : _speaking.Contains(user.Id);
        values[Ids.User(slot, "muted")] = user?.Muted;
        values[Ids.User(slot, "deafened")] = user?.Deafened;
        values[Ids.User(slot, "is_self")] = user == null ? null : user.Id == _selfId;
      }

      return values;
    }
  }

  /// <summary>One text to read, with as many people as there are slots: MoBro cuts long texts.</summary>
  private static string Names(List<VoiceUser> users)
  {
    var names = string.Join(", ", users.Take(Ids.UserSlots).Select(user => user.Name));
    return users.Count > Ids.UserSlots ? $"{names} +{users.Count - Ids.UserSlots}" : names;
  }

  private List<VoiceUser> Listed(VoiceUser? self)
  {
    var others = _users.Where(user => user != self);
    if (order == UserOrder.Alphabetical) others = others.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase);
    return includeSelf && self != null ? [self, ..others] : [..others];
  }
}
