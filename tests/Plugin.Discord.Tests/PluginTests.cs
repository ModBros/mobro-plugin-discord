using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FakeDiscord;
using MoBro.Plugin.Discord.Actions;
using MoBro.Plugin.Discord.Metrics;
using MoBro.Plugin.Discord.State;
using MoBro.Plugin.SDK.Enums;
using MoBro.Plugin.SDK.Services;
using Action = MoBro.Plugin.SDK.Models.Actions.Action;

namespace MoBro.Plugin.Discord.Tests;

/// <summary>The whole plugin the way MoBro runs it, and everything it registers.</summary>
public partial class PluginTests
{
  public class ServiceSpy : DispatchProxy
  {
    internal MoBroService Service { get; } = new(new ListLogger());
    internal Dictionary<string, DependencyStatus> Dependencies { get; } = [];

    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
      if (method!.Name == nameof(IMoBroService.SetDependencyStatus))
      {
        lock (Dependencies) Dependencies[(string)arguments![0]!] = (DependencyStatus)arguments[1]!;
        return null;
      }

      return method.Invoke(Service, arguments);
    }
  }

  private static string File(params string[] path) => System.IO.File.ReadAllText(Path.Combine([AppContext.BaseDirectory, ..path]));

  private static Action[] Actions()
  {
    var state = new DiscordState();
    return new DiscordActions(null!, state, () => { }).Items().Cast<Action>().ToArray();
  }

  [Fact]
  public async Task RunsInMoBro()
  {
    using var folder = new TemporaryFolder();
    await using var discord = new FakeDiscordServer();
    discord.Users.Add(new FakeUser(TestSetup.Alex, "<3"));
    discord.Join(TestSetup.Channel, TestSetup.Server);
    var service = DispatchProxy.Create<IMoBroService, ServiceSpy>();
    var spy = (ServiceSpy)(object)service;
    var log = new ListLogger();
    var plugin = new Plugin(service, new NoSettings(), log)
    {
      App = DiscordApp.Fake(discord.ApiUrl, discord.PipeName), Folder = folder.Path
    };
    plugin.Init();
    await TestSetup.WaitForAsync(() => spy.Service.GetMetricValue("voice_user_02_name")?.Value is "‹3", "a name");
    await TestSetup.WaitForAsync(() => spy.Dependencies.Count == 2, "the status of the plugin page");
    Assert.All(spy.Dependencies.Values, status => Assert.Equal(DependencyStatus.Ok, status));

    await spy.Service.GetAll<Action>().Single(action => action.Id == "mute_on").Handler(new NoSettings());
    Assert.Equal(true, spy.Service.GetMetricValue("self_muted")?.Value);

    plugin.Dispose();
    plugin.Dispose();
    Assert.DoesNotContain("Error", log.Text);
    // names of other people do not belong into a log
    Assert.DoesNotContain("Lobby", log.Text);
    Assert.DoesNotContain(TestSetup.Alex, log.Text);
  }

  [Fact]
  public void EveryMetricHasAValueAndTheOtherWayRound() =>
    Assert.Equal(MetricCatalog.All.Select(metric => metric.Id).Order(), new DiscordState().GetValues().Keys.Order());

  [Theory]
  [InlineData("en")]
  [InlineData("de")]
  public void EverythingHasALabel(string language)
  {
    var labels = JsonSerializer.Deserialize<Dictionary<string, string>>(File("Resources", "Localization", $"{language}.json"))!;
    string[] items =
    [
      ..MetricCatalog.Categories.Select(id => $"categories.{id}"),
      ..MetricCatalog.Groups.Select(id => $"groups.{id}"),
      ..MetricCatalog.All.Select(metric => $"metrics.{metric.Id}"),
      ..Actions().Select(action => $"actions.{action.Id}")
    ];
    string[] settings = [..KeyInConfig().Matches(File("mobro_plugin_config.json")).Select(match => match.Value)];
    Assert.NotEmpty(settings);
    string[] keys = [..items.SelectMany(id => new[] { $"{id}.title", $"{id}.desc" }), ..settings];

    Assert.All(keys, key => Assert.NotEmpty(labels.GetValueOrDefault(key, "")));
    // nothing left over from a renamed or removed item
    Assert.Equal(keys.Order(), labels.Keys.Order());
  }

  [Fact]
  public void TheContractMatches()
  {
    var types = MetricCatalog.All.ToDictionary(metric => metric.Id, metric => metric.Type.ToString());
    var rows = ContractRow().Matches(File("metric-contract.md"))
      .SelectMany(match => Slots(match.Groups[1].Value).Select(id => (Id: id, Type: match.Groups[2].Value)))
      .ToDictionary(row => row.Id, row => row.Type);
    Assert.Equal(types.OrderBy(entry => entry.Key), rows.OrderBy(entry => entry.Key));

    var actions = File("metric-contract.md").Split("## Actions")[1].Split("How the last")[0];
    Assert.Equal(Actions().Select(action => action.Id).Order(),
      actions.Split('\n').Where(line => line.StartsWith("| `")).SelectMany(line => Code().Matches(line.Split('|')[1]))
        .Select(match => match.Groups[1].Value).Order());

    static IEnumerable<string> Slots(string id) => id.Contains("NN")
      ? Enumerable.Range(1, Ids.UserSlots).Select(slot => id.Replace("NN", $"{slot:00}"))
      : [id];
  }

  [GeneratedRegex(@"\b(setting|dependency)_[a-z_]+")]
  private static partial Regex KeyInConfig();

  [GeneratedRegex(@"^\| `([A-Za-z0-9_]+)` \| (Text|Boolean|Numeric|DateTime) \|", RegexOptions.Multiline)]
  private static partial Regex ContractRow();

  [GeneratedRegex("`([a-z_]+)`")]
  private static partial Regex Code();
}
