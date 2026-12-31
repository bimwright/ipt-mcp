using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.ToolBaker;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

public sealed class BatchAndToolBakerHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-batch-hardening-" + Guid.NewGuid().ToString("N"));

    public BatchAndToolBakerHardeningTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private InventorMcpConfig NewConfig(Action<InventorMcpConfig>? configure = null)
    {
        var cfg = new InventorMcpConfig
        {
            DescriptorDirectory = _root,
            BakeDirectory = Path.Combine(_root, "baked"),
        };
        configure?.Invoke(cfg);
        return cfg;
    }

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    // ---- ToolCatalog alignment & wire command filtering ----------------------------------

    [Theory]
    [InlineData("extrude", "inventor_extrude", "feature", false)]
    [InlineData("EXTRUDE", "inventor_extrude", "feature", false)]
    [InlineData("List_Bodies", "inventor_list_bodies", "query", true)]
    [InlineData("flat_pattern", "inventor_flat_pattern", "sheet_fabrication", false)]
    [InlineData("sheet_fabrication_flat_pattern", "inventor_flat_pattern", "sheet_fabrication", false)]
    [InlineData("SHEET_FABRICATION_FLAT_PATTERN", "inventor_flat_pattern", "sheet_fabrication", false)]
    [InlineData("set_sheet_fabrication_thickness", "inventor_set_sheet_fabrication_thickness", "sheet_fabrication", false)]
    [InlineData("sheet_fabrication_set_thickness", "inventor_set_sheet_fabrication_thickness", "sheet_fabrication", false)]
    [InlineData("SHEET_FABRICATION_SET_THICKNESS", "inventor_set_sheet_fabrication_thickness", "sheet_fabrication", false)]
    public void ToolCatalog_resolves_case_insensitively_and_maps_sheet_fabrication_aliases(
        string command, string expectedName, string expectedToolset, bool expectedReadOnly)
    {
        var meta = ToolCatalog.ForCommand(command, 5000);
        Assert.NotNull(meta);
        Assert.Equal(expectedName, meta!.Name);
        Assert.Equal(expectedToolset, meta.Toolset);
        Assert.Equal(expectedReadOnly, meta.ReadOnly);
        Assert.Equal(expectedReadOnly, ToolCatalog.IsReadOnly(command));
    }

    [Fact]
    public void ToolCatalog_IsWireCommandEnabled_enforces_toolsets_readOnly_sendCode_and_toolBaker()
    {
        var all = NewConfig(c => c.Toolsets.Add("all"));
        Assert.True(ToolCatalog.IsWireCommandEnabled("extrude", all));
        Assert.True(ToolCatalog.IsWireCommandEnabled("EXTRUDE", all));
        Assert.True(ToolCatalog.IsWireCommandEnabled("sheet_fabrication_flat_pattern", all));
        Assert.True(ToolCatalog.IsWireCommandEnabled("sheet_fabrication_set_thickness", all));
        Assert.True(ToolCatalog.IsWireCommandEnabled("send_code", all));
        Assert.True(ToolCatalog.IsWireCommandEnabled("run_baked_tool", all));
        // Server-only tools are never wire commands.
        foreach (var serverOnly in new[]
        {
            "list_available_targets", "get_current_target", "switch_target", "get_report_history",
            "save_code_module", "list_code_modules", "delete_code_module",
            "list_baked_tools", "list_bake_suggestions", "create_bake_issue_draft",
            "accept_bake_suggestion", "dismiss_bake_suggestion",
        })
        {
            Assert.False(ToolCatalog.IsWireCommandEnabled(serverOnly, all), $"expected server-only tool excluded: {serverOnly}");
        }

        var featureOnly = NewConfig(c => c.Toolsets.Add("feature"));
        Assert.True(ToolCatalog.IsWireCommandEnabled("extrude", featureOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("set_parameter", featureOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("sheet_fabrication_flat_pattern", featureOnly));

        var readOnly = NewConfig(c => { c.Toolsets.Add("all"); c.ReadOnly = true; });
        Assert.True(ToolCatalog.IsWireCommandEnabled("list_bodies", readOnly));
        Assert.True(ToolCatalog.IsWireCommandEnabled("sheet_fabrication_info", readOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("extrude", readOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("sheet_fabrication_flat_pattern", readOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("sheet_fabrication_set_thickness", readOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("send_code", readOnly));
        Assert.False(ToolCatalog.IsWireCommandEnabled("run_baked_tool", readOnly));

        var noSendCode = NewConfig(c => { c.Toolsets.Add("all"); c.EnableSendCode = false; });
        Assert.False(ToolCatalog.IsWireCommandEnabled("send_code", noSendCode));
        Assert.False(ToolCatalog.IsWireCommandEnabled("ilogic_run_snippet", noSendCode));
        Assert.False(ToolCatalog.IsWireCommandEnabled("ilogic_upsert_rule", noSendCode));
        Assert.True(ToolCatalog.IsWireCommandEnabled("ilogic_run_rule", noSendCode));

        var noToolBaker = NewConfig(c => { c.Toolsets.Add("all"); c.EnableToolBaker = false; });
        Assert.False(ToolCatalog.IsWireCommandEnabled("run_baked_tool", noToolBaker));
    }

    // ---- FeatureTools.BatchExecute server-side preflight ---------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchExecute_rejects_disabled_toolset_command_with_TOOL_DISABLED_even_when_continue_on_error(bool continueOnError)
    {
        var cfg = NewConfig(c => c.Toolsets.Add("feature"));
        var tools = new FeatureTools(new PluginClient(cfg));
        var cmds = ParseJson("""[{"command":"extrude","params":{}},{"command":"set_parameter","params":{"name":"d0","value":"10 mm"}}]""");

        var res = JObject.Parse(await tools.BatchExecute(cmds, continue_on_error: continueOnError));

        Assert.False(res.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.TOOL_DISABLED, (string?)res["error"]?["code"]);
        Assert.Contains("set_parameter", (string?)res["error"]?["message"]);
    }

    [Theory]
    [InlineData("save_checkpoint")]
    [InlineData("manage_checkpoints")]
    [InlineData("report_task_result")]
    [InlineData("document_target")]
    [InlineData("list_baked_tools")]
    [InlineData("save_code_module")]
    [InlineData("delete_code_module")]
    [InlineData("list_code_modules")]
    [InlineData("  save_checkpoint  ")]
    public async Task BatchExecute_rejects_newly_blocked_commands_upfront(string command)
    {
        var cfg = NewConfig(c => c.Toolsets.Add("all"));
        var tools = new FeatureTools(new PluginClient(cfg));
        var cmds = ParseJson(new JArray(new JObject { ["command"] = command }).ToString());

        var res = JObject.Parse(await tools.BatchExecute(cmds, continue_on_error: true));

        Assert.False(res.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)res["error"]?["code"]);
        Assert.Contains("cannot run inside batch_execute", (string?)res["error"]?["message"]);
    }

    [Fact]
    public async Task BatchExecute_rejects_unknown_command_with_INVALID_ARGUMENT()
    {
        var cfg = NewConfig(c => c.Toolsets.Add("all"));
        var tools = new FeatureTools(new PluginClient(cfg));
        var cmds = ParseJson("""[{"command":"not_a_real_inventor_cmd"}]""");

        var res = JObject.Parse(await tools.BatchExecute(cmds));

        Assert.False(res.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)res["error"]?["code"]);
        Assert.Contains("unknown command", (string?)res["error"]?["message"]);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""[123]""")]
    [InlineData("""[{"command":123}]""")]
    [InlineData("""[{"command":{"nested":true}}]""")]
    [InlineData("""[{"command":"   "}]""")]
    [InlineData("""[{"command":"extrude","params":"not-an-object"}]""")]
    [InlineData("""[{"command":"extrude","params":[1,2,3]}]""")]
    public async Task BatchExecute_rejects_malformed_items_safely_without_throwing(string json)
    {
        var cfg = NewConfig(c => c.Toolsets.Add("all"));
        var tools = new FeatureTools(new PluginClient(cfg));

        var res = JObject.Parse(await tools.BatchExecute(ParseJson(json)));

        Assert.False(res.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)res["error"]?["code"]);
    }

    [Fact]
    public async Task BatchExecute_trims_whitespace_and_allows_sheet_fabrication_flat_pattern_when_enabled()
    {
        var enabledCfg = NewConfig(c => { c.Toolsets.Add("feature"); c.Toolsets.Add("sheet_fabrication"); });
        var enabledTools = new FeatureTools(new PluginClient(enabledCfg));

        // Passing preflight reaches PluginClient.SendAsync, which returns NO_TARGET against the empty descriptor dir.
        var padded = JObject.Parse(await enabledTools.BatchExecute(ParseJson("""[{"command":"  sheet_fabrication_flat_pattern  ","params":{}}]""")));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)padded["error"]?["code"]);

        var disabledCfg = NewConfig(c => c.Toolsets.Add("feature"));
        var disabledTools = new FeatureTools(new PluginClient(disabledCfg));
        var disabled = JObject.Parse(await disabledTools.BatchExecute(ParseJson("""[{"command":"sheet_fabrication_flat_pattern"}]""")));
        Assert.Equal(InventorErrorCodes.TOOL_DISABLED, (string?)disabled["error"]?["code"]);
    }

    [Theory]
    [InlineData(false, """[{"command":"set_parameter","params":{"document":"Other.ipt","name":"d0","value":"10 mm"}}]""")]
    [InlineData(true, """[{"command":"set_parameter","params":{"document":"C:\\work\\Other.ipt","name":"d0","value":"10 mm"}}]""")]
    [InlineData(true, """[{"command":"build_solids","params":{"Document":"Other.ipt","items":[]}}]""")]
    [InlineData(false, """[{"command":"place_occurrences","params":{"document":42,"items":[]}}]""")]
    [InlineData(true, """[{"command":"list_bodies","params":{}},{"command":"set_appearance","params":{"document":"Other.ipt"}}]""")]
    public async Task BatchExecute_rejects_cross_document_params_upfront(bool continueOnError, string commandsJson)
    {
        var cfg = NewConfig(c => c.Toolsets.Add("all"));
        var tools = new FeatureTools(new PluginClient(cfg));

        var res = JObject.Parse(await tools.BatchExecute(ParseJson(commandsJson), continue_on_error: continueOnError));

        Assert.False(res.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)res["error"]?["code"]);
        var msg = (string?)res["error"]?["message"] ?? "";
        Assert.Contains("params.document", msg);
        Assert.Contains("active document", msg);
    }

    [Theory]
    [InlineData("""[{"command":"set_parameter","params":{"document":null,"name":"d0","value":"10 mm"}}]""")]
    [InlineData("""[{"command":"set_parameter","params":{"document":"","name":"d0","value":"10 mm"}}]""")]
    [InlineData("""[{"command":"set_parameter","params":{"document":"   ","name":"d0","value":"10 mm"}}]""")]
    public async Task BatchExecute_allows_empty_or_null_params_document_through_preflight(string commandsJson)
    {
        var cfg = NewConfig(c => c.Toolsets.Add("all"));
        var tools = new FeatureTools(new PluginClient(cfg));

        // Passing preflight reaches PluginClient.SendAsync, which returns NO_TARGET against the empty descriptor dir.
        var res = JObject.Parse(await tools.BatchExecute(ParseJson(commandsJson)));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)res["error"]?["code"]);
    }

    [Fact]
    public void BatchExecutor_handles_non_string_command_and_trims_whitespace_without_throwing()
    {
        var cmds = JArray.Parse("""[{"command":42},{"command":"  extrude  ","params":{"a":1}},{"command":"  save_checkpoint  "}]""");
        var invoked = new List<string>();

        var outcome = BatchExecutor.Run(cmds, continueOnError: true, (name, _) =>
        {
            invoked.Add(name);
            return BatchExecutor.StepResult.Success(new JObject { ["cmd"] = name });
        });

        Assert.True(outcome.AnyFailed);
        Assert.Equal(3, outcome.Results.Count);
        Assert.False((bool)outcome.Results[0]["ok"]!);
        Assert.Contains("command must be a string", (string?)outcome.Results[0]["error"]);
        Assert.True((bool)outcome.Results[1]["ok"]!);
        Assert.Equal(new[] { "extrude" }, invoked);
        Assert.False((bool)outcome.Results[2]["ok"]!);
        Assert.Contains("cannot run inside batch_execute", (string?)outcome.Results[2]["error"]);
    }

    // ---- CommandDispatcher & ToolBaker runtime gates -------------------------------------

    private sealed class StubCommand : IInventorCommand
    {
        public string Name { get; init; } = "";
        public bool IsReadOnly { get; init; }
        public bool Executed { get; private set; }
        public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
        {
            Executed = true;
            return InventorCommandResult.Success(Guid.Empty, new JObject { ["ok"] = true }, new InventorResponseMeta());
        }
    }

    [Theory]
    [InlineData("run_baked_tool")]
    [InlineData("RUN_BAKED_TOOL")]
    [InlineData("apply_bake")]
    [InlineData("Apply_Bake")]
    public void CommandDispatcher_blocks_ToolBaker_commands_when_disabled(string command)
    {
        var runCmd = new StubCommand { Name = "run_baked_tool" };
        var applyCmd = new StubCommand { Name = "apply_bake" };
        var dispatcher = new CommandDispatcher(
            new Dictionary<string, IInventorCommand>(StringComparer.OrdinalIgnoreCase)
            {
                [runCmd.Name] = runCmd,
                [applyCmd.Name] = applyCmd,
            },
            1024 * 1024);

        var result = dispatcher.Dispatch(
            new InventorCommandContext { EnableToolBaker = false },
            new InventorCommandEnvelope { Command = command });

        Assert.False(result.Ok);
        Assert.Equal(InventorErrorCodes.TOOLBAKER_DISABLED, result.Error!.Code);
        Assert.False(runCmd.Executed);
        Assert.False(applyCmd.Executed);
    }

    [Fact]
    public async Task ToolBaker_server_tools_return_TOOLBAKER_DISABLED_when_disabled()
    {
        var cfg = NewConfig(c => c.EnableToolBaker = false);
        var readTools = new ToolBakerTools(cfg);
        var writeTools = new ToolBakerWriteTools(new PluginClient(cfg), cfg);

        foreach (var raw in new[]
        {
            readTools.ListBakedTools(),
            readTools.ListBakeSuggestions(),
            readTools.CreateBakeIssueDraft("sug-1"),
            await writeTools.RunBakedTool("demo", "{}", CancellationToken.None),
            await writeTools.AcceptBakeSuggestion("sug-1", "demo", ct: CancellationToken.None),
            await writeTools.DismissBakeSuggestion("sug-1", CancellationToken.None),
        })
        {
            var json = JObject.Parse(raw);
            Assert.False(json.Value<bool>("ok"));
            Assert.Equal(InventorErrorCodes.TOOLBAKER_DISABLED, (string?)json["error"]?["code"]);
        }
    }

    // ---- BakeCompilerPolicy & ToolCompiler hardening -------------------------------------

    [Theory]
    [InlineData("using System.Linq.Expressions;")]
    [InlineData("var e = Expression.Lambda(body);")]
    [InlineData("IQueryProvider p = null;")]
    [InlineData("IQueryable q = null;")]
    [InlineData("var r = Queryable.Where(q, pred);")]
    [InlineData("var r = items.AsQueryable();")]
    [InlineData("var r = items.AsParallel().ToList();")]
    [InlineData("var r = ParallelEnumerable.Range(0, 10);")]
    public void BakeCompilerPolicy_rejects_expression_queryable_and_plinq_evasion_tokens(string source)
    {
        var result = BakeCompilerPolicy.ValidateSource(source, "send_code");
        Assert.False(result.Ok, "expected rejection for: " + source);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData("var s = p.Expression.Trim();")]
    [InlineData("var ok = d0.Expression.Contains(\"mm\");")]
    [InlineData("var n = param.Expression.Length;")]
    public void BakeCompilerPolicy_allows_inventor_parameter_expression_property_member_access(string source)
    {
        var result = BakeCompilerPolicy.ValidateSource(source, "send_code");
        Assert.True(result.Ok, result.Error);
    }

    [Theory]
    [InlineData("switch_target")]
    [InlineData("list_available_targets")]
    [InlineData("get_report_history")]
    [InlineData("accept_bake_suggestion")]
    public async Task BatchExecute_blocks_server_only_meta_and_bake_tools_as_invalid_argument_not_disabled(string cmd)
    {
        var cfg = NewConfig();
        var features = new FeatureTools(new PluginClient(cfg));
        using var doc = System.Text.Json.JsonDocument.Parse($"[{{\"command\":\"{cmd}\",\"params\":{{}}}}]");
        var resp = JObject.Parse(await features.BatchExecute(doc.RootElement));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)resp["error"]?["code"]);
        Assert.Contains("cannot run inside batch_execute", (string?)resp["error"]?["message"]);
    }

    private static BakedToolRecord MakePresetRecord(string name) => new()
    {
        Name = name,
        Source = "preset",
        SourceCode = "// preset wrapper",
        ParamsSchema = "{}",
        HandlerTool = "list_parameters",
        FixedArgs = "{}",
    };

    [Fact]
    public void ToolCompiler_accepts_valid_snake_case_name()
    {
        var result = ToolCompiler.ValidateRecord(MakePresetRecord("good_name"));
        Assert.True(result.Ok, result.Error);
    }

    [Theory]
    [InlineData("good_name\n")]
    [InlineData("good_name\r\n")]
    [InlineData("con")]
    [InlineData("nul")]
    [InlineData("aux")]
    [InlineData("prn")]
    [InlineData("com1")]
    [InlineData("com9")]
    [InlineData("lpt1")]
    [InlineData("lpt9")]
    public void ToolCompiler_rejects_trailing_newline_and_windows_reserved_device_names(string name)
    {
        var result = ToolCompiler.ValidateRecord(MakePresetRecord(name));
        Assert.False(result.Ok, $"expected rejection for name: {name.Replace("\n", "\\n")}");
        Assert.NotNull(result.Error);
    }

    // ---- ExportTools extension checks ----------------------------------------------------

    [Fact]
    public async Task ExportTools_enforces_file_extensions_for_step_stl_and_dxf()
    {
        var cfg = NewConfig();
        var exports = new ExportTools(new PluginClient(cfg));

        var badStep = JObject.Parse(await exports.ExportStep(Path.Combine(_root, "part.txt")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)badStep["error"]?["code"]);
        Assert.Contains(".stp", (string?)badStep["error"]?["message"]);
        var okStp = JObject.Parse(await exports.ExportStep(Path.Combine(_root, "part.stp")));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)okStp["error"]?["code"]);
        var okStep = JObject.Parse(await exports.ExportStep(Path.Combine(_root, "part.STEP")));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)okStep["error"]?["code"]);

        var badStl = JObject.Parse(await exports.ExportStl(Path.Combine(_root, "part.stp")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)badStl["error"]?["code"]);
        Assert.Contains(".stl", (string?)badStl["error"]?["message"]);
        var okStl = JObject.Parse(await exports.ExportStl(Path.Combine(_root, "part.STL")));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)okStl["error"]?["code"]);

        var badDxf = JObject.Parse(await exports.ExportDxf(Path.Combine(_root, "part.dwg"), "flat_pattern"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)badDxf["error"]?["code"]);
        Assert.Contains(".dxf", (string?)badDxf["error"]?["message"]);
        var okDxf = JObject.Parse(await exports.ExportDxf(Path.Combine(_root, "part.DXF"), "flat_pattern"));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)okDxf["error"]?["code"]);

        var badSat = JObject.Parse(await exports.ExportSat(Path.Combine(_root, "part.txt")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)badSat["error"]?["code"]);
        Assert.Contains(".sat", (string?)badSat["error"]?["message"]);
        var okSat = JObject.Parse(await exports.ExportSat(Path.Combine(_root, "part.SAT")));
        Assert.Equal(InventorErrorCodes.NO_TARGET, (string?)okSat["error"]?["code"]);
    }
}
