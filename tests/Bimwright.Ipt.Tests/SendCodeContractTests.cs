using System.IO.Pipes;
using System.Text;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// A type parked under an "Inventor.*" namespace to exercise the API-object guard in
// ScriptResultToken without needing the real Inventor interop.
namespace Inventor.F2Harness
{
    public class FakeApiObject { }
}

namespace Bimwright.Ipt.Tests
{
    /// <summary>
    /// F2 contract pieces that are unit-testable without Inventor:
    /// <c>ScriptResultToken</c> (F2-a return-value marshalling), <c>StaQueueStats</c>
    /// (F2-b health counters) and <c>PluginClient.ResolveEffectiveTimeout</c> (F2-b timeout clamp).
    /// </summary>
    public sealed class SendCodeContractTests
    {
        // ---- F2-a: script return value -------------------------------------------------

        [Fact]
        public void ToResultToken_null_value_yields_null_without_error()
        {
            var token = ScriptResultToken.ToResultToken(null, out var error);
            Assert.Null(token);
            Assert.Null(error);
        }

        [Fact]
        public void ToResultToken_anonymous_dto_serializes()
        {
            var token = ScriptResultToken.ToResultToken(new { a = 1, b = "x" }, out var error);
            Assert.Null(error);
            var obj = Assert.IsType<JObject>(token);
            Assert.Equal(1, obj["a"]!.Value<int>());
            Assert.Equal("x", obj["b"]!.Value<string>());
        }

        [Fact]
        public void ToResultToken_primitives_and_arrays_serialize()
        {
            Assert.Equal(42, ScriptResultToken.ToResultToken(42, out _)!.Value<int>());
            var arr = Assert.IsType<JArray>(ScriptResultToken.ToResultToken(new[] { 1, 2, 3 }, out _));
            Assert.Equal(3, arr.Count);
        }

        [Fact]
        public void ToResultToken_passthroughs_jtoken()
        {
            var input = new JObject { ["k"] = 1 };
            var token = ScriptResultToken.ToResultToken(input, out var error);
            Assert.Null(error);
            Assert.Same(input, token);
        }

        [Fact]
        public void ToResultToken_rejects_inventor_api_objects_with_dto_guidance()
        {
            var token = ScriptResultToken.ToResultToken(new Inventor.F2Harness.FakeApiObject(), out var error);
            Assert.Null(token);
            Assert.Equal(ScriptResultToken.ApiObjectError, error);
        }

        [Fact]
        public void ToResultToken_rejects_nested_inventor_api_objects_before_traversal()
        {
            var token = ScriptResultToken.ToResultToken(
                new { name = "part", items = new object[] { new Inventor.F2Harness.FakeApiObject() } },
                out var error);
            Assert.Null(token);
            Assert.Equal(ScriptResultToken.ApiObjectError, error);
        }

        [Fact]
        public void ToResultToken_enforces_max_nodes_on_array_and_jarray()
        {
            var hugeArray = Enumerable.Range(0, ScriptResultToken.MaxNodes + 1).ToArray();
            Assert.Null(ScriptResultToken.ToResultToken(hugeArray, out var arrErr));
            Assert.Equal(ScriptResultToken.NodeLimitError, arrErr);

            var hugeJArray = new JArray(Enumerable.Range(0, ScriptResultToken.MaxNodes + 1));
            Assert.Null(ScriptResultToken.ToResultToken(hugeJArray, out var jArrErr));
            Assert.Equal(ScriptResultToken.NodeLimitError, jArrErr);
        }

        [Fact]
        public void ToResultToken_enforces_max_depth_64_on_dictionaries_and_jtokens_and_roundtrips_wire_envelope()
        {
            var okDict = BuildNestedDictionary(ScriptResultToken.MaxDepth);
            var okToken = ScriptResultToken.ToResultToken(okDict, out var okErr);
            Assert.Null(okErr);
            Assert.NotNull(okToken);

            var wire = JsonConvert.SerializeObject(
                InventorCommandResult.Success(
                    Guid.NewGuid(),
                    new JObject { ["ok"] = true, ["result"] = okToken },
                    new InventorResponseMeta()));
            var parsed = JsonConvert.DeserializeObject<InventorCommandResult>(
                wire, new JsonSerializerSettings { MaxDepth = 72 });
            Assert.NotNull(parsed);
            Assert.True(parsed!.Ok);

            var tooDeepDict = BuildNestedDictionary(ScriptResultToken.MaxDepth + 1);
            Assert.Null(ScriptResultToken.ToResultToken(tooDeepDict, out var deepDictErr));
            Assert.Equal(ScriptResultToken.DepthLimitError, deepDictErr);

            var okJObj = BuildNestedJObject(ScriptResultToken.MaxDepth);
            Assert.NotNull(ScriptResultToken.ToResultToken(okJObj, out var okJObjErr));
            Assert.Null(okJObjErr);

            var tooDeepJObj = BuildNestedJObject(ScriptResultToken.MaxDepth + 1);
            Assert.Null(ScriptResultToken.ToResultToken(tooDeepJObj, out var deepJObjErr));
            Assert.Equal(ScriptResultToken.DepthLimitError, deepJObjErr);

            var tooDeepJArr = new JArray();
            var cur = tooDeepJArr;
            for (var i = 1; i < ScriptResultToken.MaxDepth + 1; i++)
            {
                var next = new JArray();
                cur.Add(next);
                cur = next;
            }
            Assert.Null(ScriptResultToken.ToResultToken(tooDeepJArr, out var deepJArrErr));
            Assert.Equal(ScriptResultToken.DepthLimitError, deepJArrErr);
        }

        [Fact]
        public async Task PluginClient_converts_over_depth_wire_json_into_structured_API_ERROR()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ipt-depth-" + Guid.NewGuid().ToString("N"));
            var pipeName = "BimwrightIptDepthTest-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(dir);
            try
            {
                var descriptor = new TargetDescriptor
                {
                    TargetId = "inventor-2027-" + Environment.ProcessId,
                    InventorYear = 2027,
                    ProcessId = Environment.ProcessId,
                    HostApp = "Inventor",
                    Transport = "pipe",
                    PipeName = pipeName,
                    AuthToken = "depth-token",
                    Capabilities = DocumentTargetFixture.Capabilities,
                    LastHeartbeatUtc = DateTimeOffset.UtcNow,
                };
                File.WriteAllText(Path.Combine(dir, "target.json"), JsonConvert.SerializeObject(descriptor));

                var deepPayload = new string('{', 85).Replace("{", "{\"n\":") + "1" + new string('}', 85);
                var wireResponse = $"{{\"id\":\"{Guid.NewGuid()}\",\"ok\":true,\"data\":{deepPayload}}}\n";

                using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                var serveTask = Task.Run(async () =>
                {
                    await serverPipe.WaitForConnectionAsync();
                    using var sr = new StreamReader(serverPipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                    await sr.ReadLineAsync();
                    var bytes = Encoding.UTF8.GetBytes(wireResponse);
                    await serverPipe.WriteAsync(bytes);
                    await serverPipe.FlushAsync();
                });

                var client = new PluginClient(new InventorMcpConfig { DescriptorDirectory = dir, TimeoutMs = 3000 });
                var ex = await Assert.ThrowsAsync<InventorGatewayException>(() => client.SendAsync("health", new JObject(), CancellationToken.None));
                Assert.Equal(InventorErrorCodes.API_ERROR, ex.Code);
                Assert.Contains("unparseable response", ex.Message);
                await serveTask.WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static Dictionary<string, object> BuildNestedDictionary(int depth)
        {
            var root = new Dictionary<string, object>();
            var cur = root;
            for (var i = 1; i < depth; i++)
            {
                var next = new Dictionary<string, object>();
                cur["n"] = next;
                cur = next;
            }
            cur["leaf"] = 1;
            return root;
        }

        private static JObject BuildNestedJObject(int depth)
        {
            var root = new JObject();
            var cur = root;
            for (var i = 1; i < depth; i++)
            {
                var next = new JObject();
                cur["n"] = next;
                cur = next;
            }
            cur["leaf"] = 1;
            return root;
        }

        private sealed class SelfLoop
        {
            public SelfLoop? Self;
        }

        [Fact]
        public void ToResultToken_unserializable_value_returns_error_not_exception()
        {
            var loop = new SelfLoop();
            loop.Self = loop; // JToken.FromObject throws on the reference loop
            var token = ScriptResultToken.ToResultToken(loop, out var error);
            Assert.Null(token);
            Assert.NotNull(error);
            Assert.Contains("not JSON-serializable", error);
            Assert.Contains("return a DTO", error);
        }

        // ---- F2-b: STA queue counters ---------------------------------------------------

        [Fact]
        public void StaQueueStats_track_queued_executing_completed()
        {
            var s = new StaQueueStats();
            Assert.Equal(0, s.PendingCommands);
            Assert.Equal(0, s.ExecutingCommands);

            s.OnQueued();
            Assert.Equal(1, s.PendingCommands);
            Assert.Equal(0, s.ExecutingCommands);

            s.OnStarted();
            Assert.Equal(1, s.PendingCommands);   // still outstanding while executing
            Assert.Equal(1, s.ExecutingCommands);

            s.OnCompleted();
            Assert.Equal(0, s.PendingCommands);
            Assert.Equal(0, s.ExecutingCommands);
        }

        [Fact]
        public void StaQueueStats_abandoned_item_rolls_back()
        {
            var s = new StaQueueStats();
            s.OnQueued();
            s.OnAbandoned();
            Assert.Equal(0, s.PendingCommands);
        }

        // ---- F2-b: per-call timeout clamp ------------------------------------------------

        [Theory]
        [InlineData(30000, null, 30000)]        // default = server config
        [InlineData(30000, 5000, 5000)]         // caller override
        [InlineData(30000, 999999, 600000)]     // spec cap: 600 000 ms
        [InlineData(30000, 600000, 600000)]
        [InlineData(30000, 0, 1)]               // clamped to a valid lower bound
        [InlineData(30000, -50, 1)]
        public void ResolveEffectiveTimeout_clamps_per_call_budget(int configured, int? requested, int expected)
            => Assert.Equal(expected, PluginClient.ResolveEffectiveTimeout(configured, requested));
    }
}
