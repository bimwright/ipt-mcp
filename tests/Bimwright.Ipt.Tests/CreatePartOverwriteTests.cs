using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Owner decision #20 (round-2 audit R2-05): <c>inventor_create_part</c> never overwrites a file. Its Save-As goes
/// through <c>save_document</c>, which refuses an existing file, so <c>recipe.overwrite: true</c> used to be accepted,
/// build the whole part, then fail at the save. The description now says so, and <c>overwrite:true</c> is refused
/// with INVALID_ARGUMENT before anything is sent to Inventor.
/// </summary>
public sealed class CreatePartOverwriteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-create-part-" + Guid.NewGuid().ToString("N"));

    public CreatePartOverwriteTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private const string Recipe = """
        { "save_as": "C:\\out\\Bracket.ipt", "features": [ { "sketch": { "plane": "XY", "profile": { "rect": [40, 20] } } }, { "extrude": { "distance": 5 } } ] }
        """;

    private static JsonElement RecipeWith(string? overwrite)
    {
        var recipe = JObject.Parse(Recipe);
        if (overwrite != null) recipe["overwrite"] = JToken.Parse(overwrite);
        return JsonDocument.Parse(recipe.ToString()).RootElement.Clone();
    }

    [Fact]
    public void Registered_description_says_create_part_never_overwrites_save_as()
    {
        var tool = Assert.Single(RegisteredTools(), t => t.ProtocolTool.Name == "inventor_create_part").ProtocolTool;

        Assert.Contains("save_as? (absolute path of a new .ipt; create_part never overwrites, so an existing file and overwrite:true are refused)",
            tool.Description);
        Assert.DoesNotContain("overwrite?:false", tool.Description);

        var recipe = tool.InputSchema.GetProperty("properties").GetProperty("recipe").GetProperty("description").GetString();
        Assert.Contains("save_as? (new file only, never overwritten)", recipe);
        Assert.DoesNotContain("overwrite?", recipe);
    }

    [Fact]
    public async Task Overwrite_true_is_refused_with_INVALID_ARGUMENT_before_anything_is_sent()
    {
        using var addIn = new FakeAddIn();
        var tools = new FeatureTools(Client(addIn.Port));

        foreach (var dryRun in new[] { false, true })
        {
            var result = JObject.Parse(await tools.CreatePart(RecipeWith("true"), dry_run: dryRun));

            Assert.False((bool)result["ok"]!);
            Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result["error"]!["code"]);
            Assert.Equal("recipe.overwrite: true is refused: " + PartRecipe.NeverOverwrites, (string?)result["error"]!["message"]);
            Assert.Contains("inventor_create_part never overwrites an existing file", (string?)result["error"]!["message"]);
        }
        Assert.Empty(addIn.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Recipe_without_overwrite_or_with_overwrite_false_is_sent_unchanged(string? overwrite)
    {
        using var addIn = new FakeAddIn();
        var tools = new FeatureTools(Client(addIn.Port));

        var result = JObject.Parse(await tools.CreatePart(RecipeWith(overwrite)));

        Assert.True((bool)result["accepted"]!);
        var sent = Assert.Single(addIn.Requests);
        Assert.Equal("create_part", (string?)sent["command"]);
        Assert.True(JToken.DeepEquals(JObject.Parse(RecipeWith(overwrite).GetRawText()), sent["params"]!["recipe"]));
    }

    [Fact]
    public void Add_in_recipe_parser_refuses_overwrite_true_and_accepts_false()
    {
        Assert.False(PartRecipe.TryParse(JToken.Parse(RecipeWith("true").GetRawText()), out _, out var error));
        Assert.Equal("recipe.overwrite: true is refused: " + PartRecipe.NeverOverwrites, error);

        Assert.True(PartRecipe.TryParse(JToken.Parse(RecipeWith("false").GetRawText()), out var recipe, out error), error);
        Assert.Equal(@"C:\out\Bracket.ipt", recipe.SaveAs);
        Assert.True(PartRecipe.TryParse(JToken.Parse(RecipeWith(null).GetRawText()), out _, out error), error);
    }

    private PluginClient Client(int port)
    {
        var descriptor = new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            InventorYear = 2027,
            ProcessId = Environment.ProcessId,
            HostApp = "Inventor",
            Transport = "tcp",
            Port = port,
            AuthToken = "test-token",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };
        File.WriteAllText(Path.Combine(_root, "target.json"), JsonConvert.SerializeObject(descriptor));
        return new PluginClient(new InventorMcpConfig { DescriptorDirectory = _root, TimeoutMs = 5000 }).Confirmed();
    }

    private static IReadOnlyList<McpServerTool> RegisteredTools()
    {
        var config = new InventorMcpConfig { Toolsets = { "all" } };
        var services = new ServiceCollection();
        Program.RegisterToolsets(services.AddMcpServer(), Program.ResolveToolTypesForRegistration(config));
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<McpServerTool>().ToList();
    }

    /// <summary>Records every command it receives and answers each with success.</summary>
    private sealed class FakeAddIn : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        public int Port { get; }
        public ConcurrentQueue<JObject> Requests { get; } = new();

        public FakeAddIn()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                using (client)
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                {
                    var line = await reader.ReadLineAsync();
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var req = JObject.Parse(line);
                    Requests.Enqueue(req);
                    await writer.WriteLineAsync(new JObject
                    {
                        ["id"] = req["id"], ["ok"] = true, ["data"] = new JObject { ["accepted"] = true }, ["meta"] = new JObject(),
                    }.ToString(Formatting.None));
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }
}
