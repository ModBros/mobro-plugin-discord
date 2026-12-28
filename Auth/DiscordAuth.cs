using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MoBro.Plugin.Discord.Rpc;

namespace MoBro.Plugin.Discord.Auth;

/// <summary>There is no login that works. The user has to log in again.</summary>
internal sealed class LoginRequiredException(string message) : Exception(message);

/// <summary>Discord refused a token request for a reason that a new login does not solve.</summary>
internal sealed class DiscordAuthException(string message) : Exception(message);

/// <summary>
/// Logs in as a public client: a code from Discord on this PC plus PKCE, no client secret. Never logs tokens or codes. Not
/// thread safe.
/// </summary>
internal sealed class DiscordAuth(DiscordApp app, HttpClient http, TokenStore store, ILogger logger)
{
  /// <summary>How long the user can think about the question Discord shows.</summary>
  private static readonly TimeSpan ConsentTimeout = TimeSpan.FromMinutes(5);

  private Tokens? _tokens = store.Load(app.ClientId);
  private bool _unsaved;

  /// <summary>Deleted here, but Discord could not be told yet.</summary>
  private Tokens? _unrevoked;

  public bool HasTokens => _tokens != null;
  public DateTimeOffset? ExpiresAt => _tokens?.ExpiresAt;

  /// <summary>Asks the user inside of Discord and stores the login.</summary>
  /// <exception cref="RpcException">The user refused, or is no tester of an app that Discord did not approve.</exception>
  public async Task LoginAsync(RpcConnection rpc, CancellationToken token)
  {
    var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
    var challenge = Base64Url(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
    var answer = await rpc.SendAsync("AUTHORIZE", new JsonObject
    {
      ["client_id"] = app.ClientId,
      ["scopes"] = new JsonArray([..DiscordApp.Scopes.Select(scope => JsonValue.Create(scope))]),
      ["code_challenge"] = challenge,
      ["code_challenge_method"] = "S256"
    }, token, timeout: ConsentTimeout);
    var code = (answer as JsonObject).Text("code") ?? throw new DiscordAuthException("Discord sent no login code");

    Accept(await RequestTokensAsync(new Dictionary<string, string>
    {
      ["grant_type"] = "authorization_code",
      ["code"] = code,
      ["redirect_uri"] = app.RedirectUri,
      ["code_verifier"] = verifier
    }));
  }

  /// <summary>Tells the connection who we are. Works once per connection.</summary>
  /// <returns>User, scopes and end of the login.</returns>
  /// <exception cref="LoginRequiredException">Nobody is logged in.</exception>
  /// <exception cref="RpcException">Discord does not accept the token.</exception>
  public async Task<JsonObject> AuthenticateAsync(RpcConnection rpc, CancellationToken token)
  {
    var tokens = _tokens ?? throw new LoginRequiredException("Not logged in to Discord");
    var answer = await rpc.SendAsync("AUTHENTICATE", new JsonObject { ["access_token"] = tokens.AccessToken }, token);
    return answer as JsonObject ?? new JsonObject();
  }

  /// <summary>Gets a new access token. Afterwards connect again, a connection keeps the token it started with.</summary>
  /// <exception cref="LoginRequiredException">Discord does not accept the login anymore.</exception>
  public async Task RefreshAsync()
  {
    var tokens = _tokens ?? throw new LoginRequiredException("Not logged in to Discord");
    try
    {
      Accept(await RequestTokensAsync(new Dictionary<string, string>
      {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = tokens.RefreshToken
      }));
    }
    catch (LoginRequiredException)
    {
      Forget();
      throw;
    }
  }

  /// <summary>Deletes the login here and ends it at Discord. If that fails, call it again.</summary>
  /// <exception cref="DiscordAuthException">Discord could not be told. The login is deleted here all the same.</exception>
  public async Task RevokeAsync(CancellationToken token)
  {
    if ((_tokens ?? _unrevoked) is not { } tokens) return;

    Forget();
    _unrevoked = tokens;
    string problem;
    try
    {
      using var response = await PostAsync("token/revoke",
        new Dictionary<string, string> { ["token"] = tokens.RefreshToken, ["token_type_hint"] = "refresh_token" }, token);
      if (response.IsSuccessStatusCode)
      {
        _unrevoked = null;
        return;
      }

      problem = $"code {(int)response.StatusCode}";
    }
    catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
    {
      problem = "not reachable";
    }

    throw new DiscordAuthException($"The login is deleted here, but Discord did not end the access ({problem}). " +
                                   "Try again, or remove the app in Discord under User Settings > Authorized Apps");
  }

  public void Forget()
  {
    _tokens = null;
    _unsaved = false;
    store.Delete();
  }

  /// <summary>Stores a login that could not be stored before and would be lost with the next restart.</summary>
  public void SaveAgain()
  {
    if (_unsaved && _tokens != null) _unsaved = !store.Save(_tokens);
  }

  private void Accept(Tokens tokens)
  {
    _tokens = tokens;
    _unrevoked = null;
    _unsaved = !store.Save(tokens);
  }

  /// <summary>Not cancelable: Discord may use up the code or refresh token right away, a lost answer would cost the login.</summary>
  private async Task<Tokens> RequestTokensAsync(Dictionary<string, string> form)
  {
    using var response = await PostAsync("token", form, CancellationToken.None);
    var json = ParseObject(await response.Content.ReadAsStringAsync());
    if (response.IsSuccessStatusCode)
    {
      if (json.Text("access_token") is not { Length: > 0 } access || json.Text("refresh_token") is not { Length: > 0 } refresh)
      {
        throw new DiscordAuthException("Discord sent an incomplete login");
      }

      logger.LogDebug("Received a Discord login");
      return new Tokens(app.ClientId, access, refresh,
        DateTimeOffset.UtcNow.AddSeconds(json.Number("expires_in") ?? 604800));
    }

    var error = json.Text("error") ?? "no reason given";
    if (error == "invalid_grant") throw new LoginRequiredException("Discord does not accept the login anymore");
    if (response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
    {
      throw new HttpRequestException($"Discord cannot answer right now ({(int)response.StatusCode})", null,
        response.StatusCode);
    }

    throw new DiscordAuthException($"Discord refused the login ({(int)response.StatusCode}): {error}");
  }

  private async Task<HttpResponseMessage> PostAsync(string path, Dictionary<string, string> form, CancellationToken token)
  {
    form["client_id"] = app.ClientId;
    using var content = new FormUrlEncodedContent(form);
    return await http.PostAsync(new Uri(app.ApiUrl, path), content, token);
  }

  private static JsonObject? ParseObject(string text)
  {
    try
    {
      return JsonNode.Parse(text) as JsonObject;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static string Base64Url(byte[] data) => System.Buffers.Text.Base64Url.EncodeToString(data);
}
