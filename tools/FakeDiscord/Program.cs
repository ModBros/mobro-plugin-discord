using FakeDiscord;

// a made-up Discord to try the plugin and the spike without a real one, see tools/README.md
await using var discord = new FakeDiscordServer { ResetsSettings = args.Contains("--reset") };
Console.WriteLine($"MOBRO_DISCORD_FAKE={discord.ApiUrl}|{discord.PipeName}");

discord.Users.Add(new FakeUser("100000000000000002", "alex") { GlobalName = "Alex" });
discord.Users.Add(new FakeUser("100000000000000003", "sam") { SelfMute = true });
discord.Join("200000000000000001", "300000000000000001");

using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
for (var speaking = true; await timer.WaitForNextTickAsync(); speaking = !speaking)
{
  discord.Speak("100000000000000002", speaking);
}
