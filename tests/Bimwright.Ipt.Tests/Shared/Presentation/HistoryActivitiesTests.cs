using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Infrastructure.UI;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Presentation;
using Bimwright.Ipt.Shared.Presentation.History;
using Bimwright.Ipt.Shared.ToolCatalog;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

[Collection("CallLog")]
public sealed class HistoryActivitiesTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ipt-history-tests-" + Guid.NewGuid().ToString("N"));

    public HistoryActivitiesTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        ToolCatalogStore.Clear();
        McpLogger.LocalAppDataOverride = null;
        SendCodeJournal.LocalAppDataOverride = null;
        McpSessionLog.ConfigLoader = IptPrivacyConfig.Load;
        try { Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void Commands_header_formats_total_and_filtered_counts()
    {
        Assert.Equal("Commands (0)", ActivityHistoryGrouping.FormatCommandsHeader(0, 0));
        Assert.Equal("Commands (12)", ActivityHistoryGrouping.FormatCommandsHeader(12, 12));
        Assert.Equal("Commands (4 / 12)", ActivityHistoryGrouping.FormatCommandsHeader(4, 12));
    }

    [Fact]
    public void Burst_grouping_splits_on_five_minute_gap_and_session_boundaries()
    {
        var baseTime = new DateTime(2026, 12, 16, 10, 0, 0);
        var a1 = new McpCallEntry { Index = 1, Timestamp = baseTime, ToolName = "get_document_state" };
        var a2 = new McpCallEntry { Index = 2, Timestamp = baseTime.AddMinutes(4).AddSeconds(59), ToolName = "list_bodies" };
        // Exactly 5 minutes after a2 -> starts a new burst.
        var b1 = new McpCallEntry { Index = 3, Timestamp = a2.Timestamp.AddMinutes(5), ToolName = "list_parameters" };
        var b2 = new McpCallEntry { Index = 4, Timestamp = b1.Timestamp.AddSeconds(30), ToolName = "extrude" };
        // Historical entry close in time -> still split because IsHistorical differs.
        var h1 = new McpCallEntry { Index = 5, Timestamp = a1.Timestamp.AddSeconds(-10), ToolName = "get_document_state", IsHistorical = true, SessionTag = "1215-1640" };
        // Historical entry from a different session -> split even within 5 minutes.
        var h2 = new McpCallEntry { Index = 6, Timestamp = h1.Timestamp.AddSeconds(-30), ToolName = "get_document_state", IsHistorical = true, SessionTag = "1215-1510" };

        var map = ActivityHistoryGrouping.AssignGroups(new[] { a1, a2, b1, b2, h1, h2 });

        Assert.Equal(map[b1].GroupId, map[b2].GroupId);
        Assert.Equal(2, map[b1].Count);
        Assert.NotEqual(map[b1].GroupId, map[a2].GroupId);
        Assert.Equal(map[a1].GroupId, map[a2].GroupId);
        Assert.Equal(2, map[a1].Count);
        Assert.NotEqual(map[a1].GroupId, map[h1].GroupId);
        Assert.NotEqual(map[h1].GroupId, map[h2].GroupId);
        Assert.Contains("session 1215-1640", map[h1].HeaderLabel);
        Assert.Contains("1 command", map[h1].HeaderLabel);
        Assert.Contains("2 commands", map[b1].HeaderLabel);
    }

    [Fact]
    public void Run_summary_includes_status_kind_duration_tokens_sizes_and_origin()
    {
        var entry = new McpCallEntry
        {
            Index = 7,
            ToolName = "batch_execute",
            IsReadOnly = false,
            Success = true,
            DurationMs = 1420,
            Timestamp = new DateTime(2026, 12, 16, 10, 42, 15),
            ParamsJson = "{}",
            ResultJson = "{\"results_truncated\":true,\"results_file\":\"[REDACTED]\"}",
            ParamsTruncated = true,
            InputBytes = 74240,
            OutputBytes = 819200,
            OutputSpilled = true,
            RerunOfIndex = 3
        };

        var summary = ActivityRunSummary.Build(entry);
        var byLabel = summary.Fields.ToDictionary(f => f.Label, f => f);

        Assert.DoesNotContain("Time", byLabel.Keys);
        Assert.Contains("OK", byLabel["Status"].Value);
        Assert.Equal("Write", byLabel["Kind"].Value);
        Assert.Equal("1.42 s (1,420 ms)", byLabel["Duration"].Value);
        Assert.Contains("~19K in", byLabel["Est. tokens"].Value);
        Assert.Contains("inline", byLabel["Est. tokens"].Value);
        Assert.Contains("~205K spilled", byLabel["Est. tokens"].Value);
        Assert.Equal(UiTone.Review, byLabel["Est. tokens"].Tone);
        Assert.Equal("72.5 KB (truncated)", byLabel["Input size"].Value);
        Assert.Equal(UiTone.Review, byLabel["Input size"].Tone);
        Assert.Equal("800.0 KB (spilled to file)", byLabel["Output size"].Value);
        Assert.Equal(UiTone.Review, byLabel["Output size"].Tone);
        Assert.Contains("#3", byLabel["Origin"].Value);
        Assert.Contains("Duration: 1.42 s (1,420 ms)", summary.CopyText);
    }

    [Fact]
    public void Run_summary_falls_back_to_utf8_byte_count_and_estimates_tokens()
    {
        var entry = new McpCallEntry
        {
            ToolName = "list_parameters",
            IsReadOnly = true,
            Success = false,
            DurationMs = 46,
            Timestamp = new DateTime(2026, 12, 16, 10, 0, 5),
            ParamsJson = "{\"k\":\"v\"}",
            ErrorMessage = "Failed!"
        };

        var summary = ActivityRunSummary.Build(entry);
        var byLabel = summary.Fields.ToDictionary(f => f.Label, f => f);

        Assert.Equal(UiTone.Error, byLabel["Status"].Tone);
        Assert.Equal("Read", byLabel["Kind"].Value);
        Assert.Equal("46 ms", byLabel["Duration"].Value);
        Assert.Equal("~3 in / ~2 out", byLabel["Est. tokens"].Value);
        Assert.Equal("~5 tok", summary.TokensCompact);
        Assert.Equal("9 B", byLabel["Input size"].Value);
        Assert.Equal("7 B", byLabel["Output size"].Value);
    }

    [Fact]
    public void Tool_catalog_builds_full_descriptions_and_schemas_and_resolves_aliases()
    {
        var types = Program.ResolveToolTypesForRegistration(new InventorMcpConfig
        {
            EnableSendCode = true,
            EnableToolBaker = true,
            Toolsets = { "all" }
        });
        var catalog = ToolCatalog.Build(types);

        Assert.True(catalog.TryGetValue("extrude", out var extrude));
        Assert.True(extrude.Description.Length <= 200);
        Assert.False(string.IsNullOrWhiteSpace(extrude.FullDescriptionEn));
        Assert.True(extrude.FullDescriptionEn!.Length <= 4096);
        Assert.True(extrude.FullDescriptionEn.Length >= extrude.Description.Length);
        Assert.False(string.IsNullOrWhiteSpace(extrude.ParametersSchema));

        var extrudeSchema = JObject.Parse(extrude.ParametersSchema!);
        Assert.Equal("object", extrudeSchema.Value<string>("type"));
        var props = Assert.IsType<JObject>(extrudeSchema["properties"]);
        Assert.DoesNotContain("ct", props.Properties().Select(p => p.Name));
        Assert.Equal("string", props["sketchName"]!["type"]!.Value<string>());
        Assert.Equal("join", props["operation"]!["default"]!.Value<string>());
        Assert.Contains("sketchName", ((JArray)extrudeSchema["required"]!).Select(t => t.Value<string>()));

        // Backward-compatibility: legacy ToolMetadata JSON without full_description_en/parameters_schema parses cleanly.
        var legacyMeta = JsonConvert.DeserializeObject<ToolMetadata>("{\"name\":\"inventor_health\",\"toolset\":\"query\",\"description\":\"Health\",\"read_only\":true}")!;
        Assert.Null(legacyMeta.FullDescriptionEn);
        Assert.Null(legacyMeta.ParametersSchema);

        // Store accepts full catalog JSON and resolves aliases + inventor_ prefix.
        var json = JsonConvert.SerializeObject(new { tools = ToolCatalog.AllTools() }, Formatting.None);
        Assert.True(ToolCatalogStore.AcceptCatalogJson(json));

        var foundFlat = ToolCatalogStore.FindTool("sheet_fabrication_flat_pattern");
        Assert.NotNull(foundFlat);
        Assert.Equal("inventor_flat_pattern", foundFlat!.McpName);

        var foundThickness = ToolCatalogStore.FindTool("sheet_fabrication_set_thickness");
        Assert.NotNull(foundThickness);
        Assert.Equal("inventor_set_sheet_fabrication_thickness", foundThickness!.McpName);

        var foundBake = ToolCatalogStore.FindTool("apply_bake");
        Assert.NotNull(foundBake);
        Assert.Equal("inventor_accept_bake_suggestion", foundBake!.McpName);

        // Opportunistic RecordFromToolMetadata fallback enriches without clobbering existing full description.
        ToolCatalogStore.RecordFromToolMetadata(new ToolMetadata { Name = "inventor_flat_pattern", Description = "Updated short." });
        var afterRecord = ToolCatalogStore.FindTool("flat_pattern");
        Assert.NotNull(afterRecord);
        Assert.False(string.IsNullOrWhiteSpace(afterRecord!.FullDescriptionEn));

        // Oversized full_description_en (>4096) is rejected.
        var invalidPayload = JsonConvert.SerializeObject(new
        {
            tools = new[]
            {
                new ToolMetadata { Name = "inventor_bad", FullDescriptionEn = new string('x', 4097) }
            }
        }, Formatting.None);
        Assert.False(ToolCatalogStore.AcceptCatalogJson(invalidPayload));
    }

    [Fact]
    public async Task PluginClient_pushes_tool_catalog_once_to_capable_target_and_skips_legacy_targets()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new ConcurrentQueue<JObject>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var acceptLoop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(cts.Token); }
                catch { break; }

                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                    {
                        var line = await reader.ReadLineAsync();
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var req = JObject.Parse(line);
                        received.Enqueue(req);
                        if ((string?)req["command"] == "set_tool_catalog")
                            ToolCatalogStore.AcceptCatalogJson(req["params"]?.ToString(Formatting.None));
                        await writer.WriteLineAsync(new JObject
                        {
                            ["id"] = req["id"],
                            ["ok"] = true,
                            ["data"] = new JObject { ["ok"] = true }
                        }.ToString(Formatting.None));
                    }
                });
            }
        });

        try
        {
            var descriptorDir = Path.Combine(_tempRoot, "capable-target");
            Directory.CreateDirectory(descriptorDir);
            File.WriteAllText(Path.Combine(descriptorDir, $"inventor-2027-{Environment.ProcessId}.json"),
                JsonConvert.SerializeObject(new TargetDescriptor
                {
                    TargetId = "inventor-2027-" + Environment.ProcessId,
                    InventorYear = 2027,
                    ProcessId = Environment.ProcessId,
                    HostApp = "Inventor",
                    Transport = "tcp",
                    Port = port,
                    AuthToken = "test-token",
                    Capabilities = new[] { DocumentTargetPolicy.Protocol, ToolMetadata.ToolCatalogCapability },
                    LastHeartbeatUtc = DateTimeOffset.UtcNow,
                }));

            var client = new PluginClient(new InventorMcpConfig { DescriptorDirectory = descriptorDir, TimeoutMs = 5000 });
            await client.SendAsync("health", new JObject(), cts.Token);
            await client.SendAsync("health", new JObject(), cts.Token);

            var all = received.ToArray();
            Assert.Equal(2, all.Count(r => (string?)r["command"] == "health"));
            Assert.Single(all, r => (string?)r["command"] == "set_tool_catalog");
            Assert.NotNull(ToolCatalogStore.FindTool("extrude"));

            // Target without ToolCatalogCapability receives zero set_tool_catalog requests.
            var legacyDir = Path.Combine(_tempRoot, "legacy-target");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, $"inventor-2027-{Environment.ProcessId}.json"),
                JsonConvert.SerializeObject(new TargetDescriptor
                {
                    TargetId = "inventor-2027-" + Environment.ProcessId,
                    InventorYear = 2027,
                    ProcessId = Environment.ProcessId,
                    HostApp = "Inventor",
                    Transport = "tcp",
                    Port = port,
                    AuthToken = "test-token",
                    Capabilities = new[] { DocumentTargetPolicy.Protocol },
                    LastHeartbeatUtc = DateTimeOffset.UtcNow,
                }));

            var legacyClient = new PluginClient(new InventorMcpConfig { DescriptorDirectory = legacyDir, TimeoutMs = 5000 });
            await legacyClient.SendAsync("health", new JObject(), cts.Token);
            Assert.Single(received.ToArray(), r => (string?)r["command"] == "set_tool_catalog");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await acceptLoop;
        }
    }

    [Fact]
    public void Input_inspector_detects_zero_parameter_tools_as_no_input_needed()
    {
        var emptyObj = ActivityInputInspector.Inspect("{\"type\":\"object\",\"properties\":{}}", "{}");
        Assert.True(emptyObj.HasSchema);
        Assert.True(emptyObj.TakesNoInput);
        Assert.Empty(emptyObj.Parameters);

        var bareSchema = ActivityInputInspector.Inspect("{}", "");
        Assert.True(bareSchema.HasSchema);
        Assert.True(bareSchema.TakesNoInput);
        Assert.Empty(bareSchema.Parameters);
    }

    [Fact]
    public void Input_inspector_combines_schema_types_defaults_required_and_agent_values()
    {
        const string schema = @"{
            ""type"": ""object"",
            ""properties"": {
                ""profile"": { ""type"": ""string"", ""description"": ""Sketch profile"" },
                ""edgeIds"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
                ""operation"": { ""type"": ""string"", ""enum"": [""join"", ""cut"", ""intersect""] },
                ""distance"": { ""type"": ""number"", ""default"": 10, ""minimum"": 0.1, ""maximum"": 1000 },
                ""symmetric"": { ""type"": ""boolean"", ""default"": false },
                ""taperDeg"": { ""type"": ""number"" }
            },
            ""required"": [""profile""]
        }";
        const string passed = @"{""profile"":""Sketch1"",""edgeIds"":[""e1"",""e2""],""distance"":25,""extraFlag"":true}";

        var model = ActivityInputInspector.Inspect(schema, passed);
        Assert.True(model.HasSchema);
        Assert.False(model.TakesNoInput);
        Assert.Equal(4, model.PassedCount);
        Assert.Equal(1, model.DefaultCount);
        Assert.Equal(2, model.OmittedCount);

        Assert.Equal(new[] { "profile", "edgeIds", "distance", "extraFlag", "symmetric", "operation", "taperDeg" },
            model.Parameters.Select(p => p.Name).ToArray());

        var byName = model.Parameters.ToDictionary(p => p.Name);
        Assert.True(byName["profile"].IsRequired);
        Assert.Equal("string", byName["profile"].TypeDisplay);
        Assert.Equal("\"Sketch1\"", byName["profile"].ValueDisplay);

        Assert.Equal("list<string>", byName["edgeIds"].TypeDisplay);
        Assert.Equal("[\"e1\",\"e2\"]", byName["edgeIds"].ValueDisplay);
        Assert.False(byName["edgeIds"].IsMultiline);

        Assert.Equal("number [0.1..1000]", byName["distance"].TypeDisplay);
        Assert.Equal(ActivityInputValueState.Passed, byName["distance"].State);
        Assert.Equal("25", byName["distance"].ValueDisplay);
        Assert.Equal("10", byName["distance"].DefaultDisplay);

        Assert.True(byName["extraFlag"].IsExtra);
        Assert.Equal("boolean", byName["extraFlag"].TypeDisplay);
        Assert.Equal("true", byName["extraFlag"].ValueDisplay);

        Assert.Equal(ActivityInputValueState.Default, byName["symmetric"].State);
        Assert.Equal("false", byName["symmetric"].DefaultDisplay);

        Assert.Equal(ActivityInputValueState.Omitted, byName["operation"].State);
        Assert.Equal("enum(\"join\" | \"cut\" | \"intersect\")", byName["operation"].TypeDisplay);
        Assert.Equal(ActivityInputValueState.Omitted, byName["taperDeg"].State);
    }

    [Fact]
    public void Input_inspector_handles_empty_json_without_schema_and_truncated_raw_params()
    {
        var emptyNoSchema = ActivityInputInspector.Inspect(null, "{}");
        Assert.False(emptyNoSchema.HasSchema);
        Assert.False(emptyNoSchema.ParseFailed);
        Assert.Empty(emptyNoSchema.Parameters);

        var truncated = ActivityInputInspector.Inspect(
            "{\"type\":\"object\",\"properties\":{\"commands\":{\"type\":\"array\",\"items\":{\"type\":\"object\"}}}}",
            "{\"commands\":[{\"command\":\"x\"}... (truncated)",
            paramsTruncated: true);
        Assert.True(truncated.HasSchema);
        Assert.True(truncated.ParamsTruncated);
        Assert.True(truncated.ParseFailed);
        Assert.Equal(0, truncated.PassedCount);
        Assert.Equal(0, truncated.DefaultCount);
        Assert.Equal(0, truncated.OmittedCount);
        Assert.Single(truncated.Parameters);
        Assert.Equal(ActivityInputValueState.Unknown, truncated.Parameters[0].State);
        Assert.Equal("list<object>", truncated.Parameters[0].TypeDisplay);
    }

    [Fact]
    public void Batch_inspector_extracts_succeeded_failed_and_skipped_children_in_snake_case_order()
    {
        var batch = new McpCallEntry
        {
            Index = 15,
            CallId = "batch-15",
            Timestamp = new DateTime(2026, 12, 16, 14, 0, 0),
            ToolName = "batch_execute",
            Success = false,
            ParamsJson = "{\"commands\":[{\"command\":\"extrude\",\"params\":{\"distance_mm\":10}},{\"command\":\"extrude\",\"params\":{\"distance_mm\":0}},{\"command\":\"list_bodies\",\"params\":{}}],\"continue_on_error\":false}",
            ResultJson = "{\"ok\":false,\"error\":{\"code\":\"BATCH_ROLLED_BACK\",\"message\":\"Step 1 failed\"},\"results\":[{\"index\":0,\"ok\":true,\"data\":{\"feature\":\"Extrusion1\"}},{\"index\":1,\"ok\":false,\"error\":\"bad distance\"}],\"rolled_back\":true}"
        };

        var summary = ActivityBatchInspector.Inspect(
            batch,
            tool => "desc:" + tool,
            tool => "srv:" + tool,
            tool => tool == "list_bodies");
        Assert.NotNull(summary);
        Assert.Equal(3, summary!.TotalCommands);
        Assert.Equal(1, summary.SucceededCount);
        Assert.Equal(1, summary.FailedCount);
        Assert.Equal(1, summary.SkippedCount);
        Assert.True(summary.RolledBack);
        Assert.False(summary.ContinueOnError);

        Assert.Equal(1, summary.Children[0].BatchChildIndex);
        Assert.True(summary.Children[0].Success);
        Assert.False(summary.Children[0].BatchSkipped);
        Assert.Equal("desc:extrude", summary.Children[0].ToolDescription);
        Assert.Equal("srv:extrude", summary.Children[0].ServerDescription);
        Assert.False(summary.Children[0].IsReadOnly);

        Assert.Equal(2, summary.Children[1].BatchChildIndex);
        Assert.False(summary.Children[1].Success);
        Assert.Equal("bad distance", summary.Children[1].ErrorMessage);

        Assert.Equal(3, summary.Children[2].BatchChildIndex);
        Assert.True(summary.Children[2].BatchSkipped);
        Assert.False(summary.Children[2].Success);
        Assert.True(summary.Children[2].IsReadOnly);
        Assert.Same(batch, summary.Children[2].BatchParent);
    }

    [Fact]
    public void Batch_inspector_handles_spilled_results_batch_level_errors_and_malformed_tokens()
    {
        // Spilled/truncated parent batch marks children as BatchOutcomeUnknown instead of false OK.
        var spilledBatch = new McpCallEntry
        {
            Index = 20,
            ToolName = "batch_execute",
            Success = true,
            OutputSpilled = true,
            ParamsJson = "{\"commands\":[{\"command\":\"extrude\",\"params\":{}},{\"command\":\"list_bodies\",\"params\":{}}],\"continue_on_error\":true}",
            ResultJson = "{\"executed\":2,\"rolled_back\":false,\"results_truncated\":true,\"results_file\":\"[REDACTED]\"}"
        };
        var spilledSummary = ActivityBatchInspector.Inspect(spilledBatch);
        Assert.NotNull(spilledSummary);
        Assert.True(spilledSummary!.ContinueOnError);
        Assert.All(spilledSummary.Children, c =>
        {
            Assert.True(c.BatchOutcomeUnknown);
            Assert.False(c.BatchSkipped);
        });
        var runSummary = ActivityRunSummary.Build(spilledSummary.Children[0]);
        var statusField = Assert.Single(runSummary.Fields, f => f.Label == "Status");
        Assert.Contains("Unknown", statusField.Value);
        Assert.Equal(UiTone.Review, statusField.Tone);

        // Batch-level error (index: -1, e.g. >20 commands rejected) fails children instead of falsely skipping them.
        var rejectedBatch = new McpCallEntry
        {
            Index = 21,
            ToolName = "batch_execute",
            Success = false,
            ParamsJson = "{\"commands\":[{\"command\":\"extrude\",\"params\":{}}]}",
            ResultJson = "{\"results\":[{\"index\":-1,\"ok\":false,\"error\":\"Maximum 20 commands allowed\"}],\"rolled_back\":true}"
        };
        var rejectedSummary = ActivityBatchInspector.Inspect(rejectedBatch);
        Assert.NotNull(rejectedSummary);
        Assert.Single(rejectedSummary!.Children);
        Assert.False(rejectedSummary.Children[0].Success);
        Assert.False(rejectedSummary.Children[0].BatchSkipped);
        Assert.Equal("Maximum 20 commands allowed", rejectedSummary.Children[0].ErrorMessage);

        // Malformed non-primitive JSON values in batch payload/results must not throw InvalidCastException.
        var malformedBatch = new McpCallEntry
        {
            Index = 22,
            ToolName = "batch_execute",
            Success = true,
            ParamsJson = "{\"continue_on_error\":{\"bad\":1},\"commands\":[{\"command\":[\"not-a-string\"],\"params\":{}},{\"command\":\"extrude\",\"params\":{}}]}",
            ResultJson = "{\"rolled_back\":[\"bad\"],\"results\":[{\"index\":\"bad\",\"ok\":{\"x\":1},\"error\":[\"err\"]}]}"
        };
        var malformedSummary = ActivityBatchInspector.Inspect(malformedBatch);
        Assert.NotNull(malformedSummary);
        Assert.Equal(2, malformedSummary!.Children.Count);
        Assert.Equal("(unknown)", malformedSummary.Children[0].ToolName);
        Assert.Equal("extrude", malformedSummary.Children[1].ToolName);
    }

    [Fact]
    public void Code_formatter_highlights_csharp_sql_typed_calls_and_baked_tools()
    {
        var cs = ActivityCodeFormatter.FormatCSharp("var x = new Box(); // note", "{\"compile_only\":true}");
        Assert.Equal("C#", cs.LanguageBadge);
        Assert.True(cs.ShowLineNumbers);
        Assert.Equal(2, cs.Lines.Count);
        Assert.Contains("compile_only = true", cs.Lines[0].PlainText);
        Assert.Contains(cs.Lines[1].Spans, s => s.Text == "var" && s.Kind == CodeTokenKind.Keyword);
        Assert.Contains(cs.Lines[1].Spans, s => s.Text == "Box" && s.Kind == CodeTokenKind.TypeName);
        Assert.Contains(cs.Lines[1].Spans, s => s.Text == "// note" && s.Kind == CodeTokenKind.Comment);

        var sql = ActivityCodeFormatter.FormatSql("{\"sql\":\"SELECT id FROM bodies WHERE id = 1\",\"readonly\":true}");
        Assert.Equal("SQL", sql.LanguageBadge);
        Assert.True(sql.ShowLineNumbers);
        Assert.Contains(sql.Lines[0].Spans, s => s.Text == "SELECT" && s.Kind == CodeTokenKind.Keyword);
        Assert.Contains("-- readonly = true", sql.PlainText);

        var noInput = ActivityInputInspector.Inspect("{\"type\":\"object\",\"properties\":{}}", "{}");
        var noInputDoc = ActivityCodeFormatter.FormatToolCall("get_document_state", noInput, "No input needed", "defaults");
        Assert.Equal("get_document_state()  // No input needed", noInputDoc.PlainText);

        // run_baked_tool reads tool_record.ParamsSchema embedded in ParamsJson when no external schema is passed.
        const string bakedInnerSchema = "{\"type\":\"object\",\"properties\":{\"profile\":{\"type\":\"string\"},\"dryRun\":{\"type\":\"boolean\",\"default\":true},\"prefix\":{\"type\":\"string\"}},\"required\":[\"profile\"]}";
        var bakedParamsJson = new JObject
        {
            ["name"] = "extrude_boss",
            ["params"] = new JObject { ["profile"] = "Sketch1" },
            ["tool_record"] = new JObject { ["Name"] = "extrude_boss", ["ParamsSchema"] = bakedInnerSchema }
        }.ToString(Formatting.None);
        var bakedOuter = ActivityInputInspector.Inspect(
            "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"params\":{\"type\":\"object\"}},\"required\":[\"name\"]}",
            bakedParamsJson);
        var bakedDoc = ActivityCodeFormatter.FormatToolCall("run_baked_tool", bakedOuter, "No input needed", "defaults");
        Assert.Equal("Baked", bakedDoc.LanguageBadge);
        Assert.Contains("extrude_boss(", bakedDoc.PlainText);
        Assert.Contains("\"Sketch1\"", bakedDoc.PlainText);
        Assert.Contains("dryRun", bakedDoc.PlainText);
        Assert.NotNull(bakedDoc.EffectiveModel);
        Assert.Equal(1, bakedDoc.EffectiveModel!.PassedCount);
        Assert.Equal(1, bakedDoc.EffectiveModel.DefaultCount);
        Assert.Equal(1, bakedDoc.EffectiveModel.OmittedCount);
    }

    [Fact]
    public void Output_formatters_detect_spill_receipts_security_paths_and_tabular_metadata()
    {
        var fakeLocalAppData = Path.Combine(_tempRoot, "localappdata");
        var legacySpill = Path.Combine(fakeLocalAppData, "Bimwright", "ipt-mcp", "spill", "send_code-result-1.json");
        var managedSpill = Path.Combine(fakeLocalAppData, "BIMwright", "ipt-mcp", "data", "spill", "batch_execute-1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacySpill)!);
        Directory.CreateDirectory(Path.GetDirectoryName(managedSpill)!);
        File.WriteAllText(legacySpill, "{}");
        File.WriteAllText(managedSpill, "[]");

        McpLogger.LocalAppDataOverride = fakeLocalAppData;
        try
        {
            Assert.Equal(Path.GetFullPath(legacySpill), ActivityCodeFormatter.TryResolveSafeSpillPath(legacySpill));
            Assert.Equal(Path.GetFullPath(managedSpill), ActivityCodeFormatter.TryResolveSafeSpillPath(managedSpill));

            // Security: reject UNC paths, forward-slash shares, relative paths, and traversal outside spill root.
            Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("\\\\attacker\\share\\out.json"));
            Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("//attacker/share/out.json"));
            Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("relative\\out.json"));
            Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath(Path.Combine(Path.GetDirectoryName(legacySpill)!, "..", "escape.json")));
        }
        finally
        {
            McpLogger.LocalAppDataOverride = null;
        }

        var spillRoot = Path.Combine(_tempRoot, "spill-override");
        Directory.CreateDirectory(spillRoot);
        var safeFile = Path.Combine(spillRoot, "send_code-result.json");
        File.WriteAllText(safeFile, "{}");

        var receiptJson = "{\"result\":null,\"result_truncated\":true,\"result_file\":\"[REDACTED]\",\"result_bytes\":819200,\"spill_schema\":{\"version\":1,\"format\":\"application/json\"}}";
        // Unspilled output must never be parsed as a spill receipt.
        Assert.Null(ActivityCodeFormatter.TryParseSpillReceipt(receiptJson, outputSpilled: false, trustedSpillPath: safeFile, spillRootOverride: spillRoot));

        var spill = ActivityCodeFormatter.TryParseSpillReceipt(receiptJson, outputSpilled: true, trustedSpillPath: safeFile, spillRootOverride: spillRoot);
        Assert.NotNull(spill);
        Assert.Equal(safeFile, spill!.DisplayPath);
        Assert.Equal(safeFile, spill.TrustedPath);
        Assert.Equal("application/json", spill.Format);
        Assert.Equal(819200, spill.OriginalBytes);
        Assert.True(spill.Automatic);

        // Spoofed path in JSON without trusted host SpillPath keeps DisplayPath but never sets TrustedPath.
        var untrusted = ActivityCodeFormatter.TryParseSpillReceipt(
            "{\"results_truncated\":true,\"results_file\":\"\\\\\\\\attacker\\\\share\\\\x.json\"}",
            outputSpilled: true,
            trustedSpillPath: null,
            spillRootOverride: spillRoot);
        Assert.NotNull(untrusted);
        Assert.Null(untrusted!.TrustedPath);

        var tabular = ActivityCodeFormatter.TryFindTabularArray(
            "{\"count\":2,\"bodies\":[{\"name\":\"Solid1\",\"volume_mm3\":125.0},{\"name\":\"Solid2\",\"volume_mm3\":40.0}]}");
        Assert.NotNull(tabular);
        Assert.Equal("bodies", tabular!.ArrayKey);
        Assert.Equal(2, tabular.Rows.Count);
        Assert.Contains(tabular.Metadata, m => m.Key == "count" && m.Value == "2");

        // Arrays of empty objects must fall back to JSON instead of rendering a zero-column DataGrid.
        Assert.Null(ActivityCodeFormatter.TryFindTabularArray("{\"rows\":[{},{}]}"));

        var jsonDoc = ActivityCodeFormatter.FormatJsonOutput("{\"viewId\":100,\"ok\":true}", outputTruncated: true, truncatedComment: "Truncated at 10 KiB");
        Assert.Equal("JSON", jsonDoc.LanguageBadge);
        Assert.Contains("// Truncated at 10 KiB", jsonDoc.Lines[0].PlainText);
        Assert.Contains(jsonDoc.Lines.SelectMany(l => l.Spans), s => s.Text == "\"viewId\"" && s.Kind == CodeTokenKind.ParamName);
        Assert.Contains(jsonDoc.Lines.SelectMany(l => l.Spans), s => s.Text == "100" && s.Kind == CodeTokenKind.Number);
        Assert.Contains(jsonDoc.Lines.SelectMany(l => l.Spans), s => s.Text == "true" && s.Kind == CodeTokenKind.Keyword);

        var errDoc = ActivityCodeFormatter.FormatErrorDocument("INVALID_ARGUMENT\nLine 2");
        Assert.Equal(2, errDoc.Lines.Count);
        Assert.All(errDoc.Lines, l => Assert.All(l.Spans, s => Assert.Equal(CodeTokenKind.RequiredMark, s.Kind)));
    }

    [Fact]
    public void Code_and_input_formatters_preserve_multiline_strings_sql_literals_and_safe_schemas()
    {
        const string badSchema = "{\"type\":\"object\",\"properties\":{\"x\":{\"type\":[\"string\"],\"description\":{\"nested\":true},\"enum\":[{\"k\":1},\"ok\"]}},\"required\":[123,\"x\"]}";
        var safeModel = ActivityInputInspector.Inspect(badSchema, "{\"x\":\"ok\"}");
        Assert.True(safeModel.HasSchema);
        Assert.Single(safeModel.Parameters);

        var multiSchema = "{\"type\":\"object\",\"properties\":{\"note\":{\"type\":\"string\"}}}";
        var multiModel = ActivityInputInspector.Inspect(multiSchema, "{\"note\":\"true 123\\nline 2\"}");
        var multiDoc = ActivityCodeFormatter.FormatToolCall("add_drawing_note", multiModel, "none", "defaults");
        var bodyLine = multiDoc.Lines.First(l => l.PlainText.Contains("true 123"));
        Assert.DoesNotContain(bodyLine.Spans, s => s.Kind == CodeTokenKind.Keyword || s.Kind == CodeTokenKind.Number);
        Assert.Contains(bodyLine.Spans, s => s.Kind == CodeTokenKind.String);

        // SQL clause formatter must not split keywords inside single-quoted string literals or -- comments.
        var sqlDoc = ActivityCodeFormatter.FormatSql("{\"sql\":\"SELECT name FROM bodies WHERE note = 'WHERE FROM ORDER BY' -- FROM comment\"}");
        Assert.Contains(sqlDoc.Lines, l => l.PlainText.Contains("'WHERE FROM ORDER BY'"));
    }

    [Fact]
    public void SessionLog_and_HistoryLoader_preserve_byte_and_spill_metadata_without_trusting_disk_spill_paths()
    {
        var logDir = Path.Combine(_tempRoot, "log-dir");
        McpLogger.LocalAppDataOverride = logDir;
        McpLogger.Initialize();
        McpLogger.Log(
            "extrude",
            "{\"distance_mm\":10}",
            true,
            42,
            resultJson: "{\"result_file\":\"C:\\\\evil\\\\x.json\"}",
            enabled: true,
            callId: "call-1",
            inputBytes: 18,
            outputBytes: 90000,
            outputTruncated: false,
            outputSpilled: true);

        var loaded = SessionLogHistoryLoader.LoadPastSessions(logDir, "other-session", liveSessionCount: 0);
        var entry = Assert.Single(loaded);
        Assert.Equal("call-1", entry.CallId);
        Assert.Equal(18, entry.InputBytes);
        Assert.Equal(90000, entry.OutputBytes);
        Assert.False(entry.OutputTruncated);
        Assert.True(entry.OutputSpilled);
        Assert.Null(entry.SpillPath);
    }

    [Fact]
    public async Task HistoryRuntime_Rerun_redacts_send_code_and_ilogic_outputs_and_captures_spill_path()
    {
        McpSessionLog.ConfigLoader = () => new IptPrivacyConfig(_ => null);
        var log = new McpSessionLog();
        var dispatcher = new CommandDispatcher(new Dictionary<string, IInventorCommand>(), 5_000_000);
        var spillFile = Path.Combine(_tempRoot, "spill-run", "send_code-result.json");
        Directory.CreateDirectory(Path.GetDirectoryName(spillFile)!);
        File.WriteAllText(spillFile, "{}");

        using var runtime = new HistoryRuntime(log, dispatcher, (cmd, _) =>
        {
            if (cmd == "send_code")
            {
                return Task.FromResult(InventorCommandResult.Success(Guid.NewGuid(), new JObject
                {
                    ["result"] = "secret_output_text",
                    ["stdout"] = "user C:\\Users\\Alice\\secret.ipt",
                    ["result_file"] = spillFile,
                    ["result_bytes"] = 70000,
                    ["result_truncated"] = true
                }, new InventorResponseMeta()));
            }
            return Task.FromResult(InventorCommandResult.Fail(Guid.NewGuid(), "API_ERROR",
                "cannot open D:\\SecretProject\\Part1.ipt", new InventorResponseMeta()));
        });

        var sendOut = await runtime.Rerun(new HistoryRerunRequest
        {
            OriginalIndex = 1,
            ToolName = "send_code",
            ParamsJson = "{\"code\":\"return 1;\"}"
        });
        Assert.True(sendOut.Entry.OutputSpilled);
        Assert.Equal(spillFile, sendOut.Entry.SpillPath);
        Assert.Equal(70000, sendOut.Entry.OutputBytes);
        Assert.NotNull(sendOut.Entry.ResultJson);
        Assert.DoesNotContain("secret_output_text", sendOut.Entry.ResultJson!);
        Assert.DoesNotContain("Alice", sendOut.Entry.ResultJson!);

        var ilogicOut = await runtime.Rerun(new HistoryRerunRequest
        {
            OriginalIndex = 2,
            ToolName = "ilogic_run_snippet",
            ParamsJson = "{\"code\":\"MsgBox(1)\"}"
        });
        Assert.False(ilogicOut.Entry.Success);
        Assert.NotNull(ilogicOut.Entry.ErrorMessage);
        Assert.DoesNotContain("SecretProject", ilogicOut.Entry.ErrorMessage!);
    }

    [Fact]
    public void Input_inspector_normalizes_keys_strips_Json_suffix_and_emits_wire_names()
    {
        const string schema = @"{
            ""type"": ""object"",
            ""properties"": {
                ""sketchName"": { ""type"": ""string"" },
                ""paramsJson"": { ""type"": ""object"" },
                ""filtersJson"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
                ""distance_mm"": { ""type"": ""number"" }
            },
            ""required"": [""sketchName"", ""distance_mm""]
        }";
        const string wire = @"{""sketch_name"":""Sketch1"",""params"":{""a"":1},""filters"":[""x""],""distance_mm"":12.5}";

        var model = ActivityInputInspector.Inspect(schema, wire);
        Assert.True(model.HasSchema);
        Assert.False(model.ParseFailed);
        Assert.Equal(4, model.PassedCount);
        Assert.DoesNotContain(model.Parameters, p => p.IsExtra);
        Assert.Equal(new[] { "sketch_name", "params", "filters", "distance_mm" },
            model.Parameters.Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task Send_code_with_compile_only_and_redaction_sets_script_blocks_rerun_and_shows_mode()
    {
        McpSessionLog.ConfigLoader = () => new IptPrivacyConfig(_ => null);
        var log = new McpSessionLog();
        var compileEntry = new McpCallEntry
        {
            ToolName = "send_code",
            ParamsJson = "{\"code\":\"return 1;\",\"compile_only\":true}",
            CodeSnippet = "return 1;",
            Success = true,
            DurationMs = 15,
        };
        log.Add(compileEntry);

        Assert.True(compileEntry.SourceBodyRedacted);
        Assert.NotNull(compileEntry.Script);
        Assert.Equal("script", compileEntry.Script!.Value<string>("execution_kind"));
        Assert.True(compileEntry.Script.Value<bool>("compile_only"));

        var runSummary = ActivityRunSummary.Build(compileEntry);
        var modeField = Assert.Single(runSummary.Fields, f => f.Label == "Mode");
        Assert.Equal("script · compile_only", modeField.Value);

        var runtime = new StubHistoryRuntime(log);
        using var vm = new ActivityHistoryViewModel(runtime, new StubHistoryDialogs());
        vm.SelectedEntry = compileEntry;
        Assert.False(vm.CanRerun(compileEntry));

        // Defensive refusal in Rerun() even if Script was not populated on a compile_only payload.
        var unflaggedCompile = new McpCallEntry
        {
            Index = 9,
            ToolName = "send_code",
            ParamsJson = "{\"code\":\"return 1;\",\"compile_only\":true}",
            CodeSnippet = "return 1;",
            Success = true
        };
        vm.SelectedEntry = unflaggedCompile;
        await vm.RerunCommand.ExecuteAsync();
        Assert.Equal(0, runtime.RerunInvocations);

        // Non-default modifiers (data, modules, silent, raw_numbers, result_contract) mark Script; plain defaults do not.
        foreach (var modifierJson in new[]
        {
            "{\"code\":\"return 1;\",\"data\":{\"x\":1}}",
            "{\"code\":\"return 1;\",\"data_json\":\"{\\\"x\\\":1}\"}",
            "{\"code\":\"return 1;\",\"modules\":[\"geo\"]}",
            "{\"code\":\"return 1;\",\"resolved_modules\":[{\"name\":\"geo\"}]}",
            "{\"code\":\"return 1;\",\"silent\":true}",
            "{\"code\":\"return 1;\",\"raw_numbers\":true}",
            "{\"code\":\"return 1;\",\"result_contract\":\"task_v1\"}"
        })
        {
            var e = new McpCallEntry { ToolName = "send_code", ParamsJson = modifierJson, CodeSnippet = "return 1;" };
            log.Add(e);
            Assert.NotNull(e.Script);
            Assert.False(e.Script!.Value<bool>("compile_only"));
            Assert.False(vm.CanRerun(e));
        }

        var plain = new McpCallEntry
        {
            ToolName = "send_code",
            ParamsJson = "{\"code\":\"return 1;\",\"modules\":[],\"silent\":false,\"raw_numbers\":false,\"result_contract\":\"legacy\"}",
            CodeSnippet = "return 1;"
        };
        log.Add(plain);
        Assert.Null(plain.Script);

        // SessionLogHistoryLoader also flags historical send_code entries with compile_only params.
        var histDir = Path.Combine(_tempRoot, "hist-script");
        Directory.CreateDirectory(histDir);
        File.WriteAllText(Path.Combine(histDir, "mcp-calls.jsonl"),
            JsonConvert.SerializeObject(new
            {
                timestamp = DateTime.UtcNow.ToString("o"),
                session_id = "20261216-100000-abcd",
                call_id = "c-script-1",
                tool = "send_code",
                success = true,
                duration_ms = 12,
                @params = new { compile_only = true, code_hash = "h", code_length = 9 }
            }, Formatting.None) + "\n");
        var loaded = SessionLogHistoryLoader.LoadPastSessions(histDir, "other", 0);
        var histEntry = Assert.Single(loaded);
        Assert.NotNull(histEntry.Script);
        Assert.True(histEntry.Script!.Value<bool>("compile_only"));
    }

    [Fact]
    public void McpSessionLog_RefreshHistory_fires_Refreshed_and_batch_child_footer_omits_0ms()
    {
        var log = new McpSessionLog();
        var refreshedCount = 0;
        log.Refreshed += () => refreshedCount++;
        log.RefreshHistory(new[]
        {
            new McpCallEntry { CallId = "h1", IsHistorical = true, ToolName = "list_bodies", Timestamp = DateTime.Now }
        });
        Assert.Equal(1, refreshedCount);

        var parent = new McpCallEntry { Index = 1, ToolName = "batch_execute" };
        var runtime = new StubHistoryRuntime(log);
        using var vm = new ActivityHistoryViewModel(runtime, new StubHistoryDialogs());

        var childOk = new McpCallEntry { BatchParent = parent, BatchChildIndex = 1, ToolName = "list_bodies", Success = true, DurationMs = 0 };
        vm.SelectedEntry = childOk;
        Assert.DoesNotContain("0ms", vm.StatusText);
        Assert.Equal("OK · ↳", vm.StatusText);

        var childFail = new McpCallEntry { BatchParent = parent, BatchChildIndex = 2, ToolName = "extrude", Success = false, DurationMs = 0 };
        vm.SelectedEntry = childFail;
        Assert.DoesNotContain("0ms", vm.StatusText);
        Assert.Equal("FAIL · ↳", vm.StatusText);

        var childSkipped = new McpCallEntry { BatchParent = parent, BatchChildIndex = 3, ToolName = "extrude", BatchSkipped = true, DurationMs = 0 };
        vm.SelectedEntry = childSkipped;
        Assert.DoesNotContain("0ms", vm.StatusText);
        Assert.Equal("– Skipped · ↳", vm.StatusText);

        var childUnknown = new McpCallEntry { BatchParent = parent, BatchChildIndex = 4, ToolName = "extrude", BatchOutcomeUnknown = true, DurationMs = 0 };
        vm.SelectedEntry = childUnknown;
        Assert.DoesNotContain("0ms", vm.StatusText);
        Assert.Equal("? Unknown · ↳", vm.StatusText);
    }

    private sealed class StubHistoryDialogs : IHistoryDialogs
    {
        public bool ConfirmNewSession() => true;
        public bool ConfirmRerun(bool redacted) => true;
    }

    private sealed class StubHistoryRuntime : IHistoryRuntime
    {
        private readonly McpSessionLog _log;
        public int RerunInvocations { get; private set; }
        public StubHistoryRuntime(McpSessionLog log) => _log = log;
        public System.Collections.ObjectModel.ObservableCollection<McpCallEntry> Entries => _log.Entries;
        public event EventHandler? LanguageChanged { add { } remove { } }
        public int LanguageVersion => 1;
        public void Activate() { }
        public void Deactivate() { }
        public int LoadPastSessions() => 0;
        public void ClearSession() => _log.Clear();
        public void RefreshSummaries() { }
        public string? Description(string? toolName) => toolName;
        public string? ServerDescription(string? toolName) => toolName;
        public string? ParametersSchema(string? toolName) => null;
        public bool? IsReadOnly(string? toolName) => null;
        public string? FindCode(string hash) => "return 1;";
        public void OpenLogs() { }
        public Task<HistoryRerunOutput> Rerun(HistoryRerunRequest request)
        {
            RerunInvocations++;
            return Task.FromResult(new HistoryRerunOutput
            {
                OriginalIndex = request.OriginalIndex,
                Entry = new McpCallEntry { ToolName = request.ToolName, Success = true },
                CompletedAt = DateTime.Now
            });
        }
        public void Dispose() { }
    }
}
