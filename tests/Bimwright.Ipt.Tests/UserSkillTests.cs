using System.Diagnostics;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Prompts;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Q9 9.3 (rvt-mcp parity): inventor_save_skill / inventor_delete_skill keep user Markdown skills in
/// <c>&lt;data&gt;\skills\&lt;name&gt;\SKILL.md</c>. A saved skill is served next to the bundled skills in skills/list,
/// resources/list and inventor_get_workflow, and disappears from all of them after delete. Fixtures are synthetic
/// and live under a temp root; the real %LOCALAPPDATA% is never touched.
/// </summary>
#pragma warning disable MCPEXP005
[Collection("CallLog")]
public sealed class UserSkillTests : IDisposable
{
    private const string SkillName = "company-standards";
    private const string SkillUri = "skill://company-standards/SKILL.md";
    private const string Body = "# Company standards\n1. Check the part number iProperty.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-userskills-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldFeatureLog = McpFeatureLogging.LogPathOverride;
    private string? _junction;

    public UserSkillTests()
    {
        Directory.CreateDirectory(_root);
        McpFeatureLogging.LogPathOverride = Path.Combine(_root, McpFeatureLogging.LogFileName);
    }

    public void Dispose()
    {
        McpFeatureLogging.LogPathOverride = _oldFeatureLog;
        ServerLogger.Configure(false, ServerLogger.ResolveLogPath(Environment.GetEnvironmentVariable(ServerLogger.LogPathEnvVar)));
        try { if (_junction != null && Directory.Exists(_junction)) Directory.Delete(_junction); } catch { }
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private string SkillsDir => Path.Combine(_root, "skills");

    private InventorMcpConfig Config(bool readOnly = false) =>
        new() { DescriptorDirectory = _root, Toolsets = { "all" }, ReadOnly = readOnly };

    private MetaTools Tools(bool readOnly = false) =>
        new(new PluginClient(Config(readOnly)), new UserSkillStore(SkillsDir));

    private static JObject Json(string text) => JObject.Parse(text);
    private static string? Code(string text) => (string?)JObject.Parse(text)["error"]?["code"];
    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    // Q9 9.3: save over MCP, then the skill is listed after the bundled ones in skills/list and resources/list,
    // skills/get + resources/read serve it with a verified digest, inventor_get_workflow lists and reads it,
    // and after delete it is gone from all of them. SKILL-PROMPT-LOG: the feature log never names it.
    [Fact]
    public async Task Saved_skill_is_served_with_the_bundled_skills_and_disappears_after_delete()
    {
        await WithPipeClientAsync(Config(), new UserSkillStore(SkillsDir), async (client, ct) =>
        {
            var bundledUris = WorkflowCatalog.All.Select(w => w.SkillUri).ToArray();
            Assert.Equal(bundledUris, (await client.ListSkillsAsync(cancellationToken: ct)).Select(s => s.Uri));
            Assert.DoesNotContain(SkillUri, (await client.ListResourcesAsync(cancellationToken: ct)).Select(r => r.Uri));

            var saved = await client.CallToolAsync("inventor_save_skill", new Dictionary<string, object?>
            {
                ["name"] = SkillName,
                ["description"] = "Company part naming checklist.",
                ["content"] = Body,
            }, cancellationToken: ct);
            Assert.False(saved.IsError == true, Text(saved));
            var savedJson = Json(Text(saved));
            Assert.Equal("created", (string?)savedJson["action"]);
            Assert.Equal(SkillUri, (string?)savedJson["skill"]);
            Assert.Equal(Path.Combine(SkillsDir, SkillName, "SKILL.md"), (string?)savedJson["path"]);
            Assert.Matches("^[0-9a-f]{64}$", (string?)savedJson["sha256"]);

            var skills = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Equal(bundledUris.Append(SkillUri), skills.Select(s => s.Uri));
            Assert.Equal("Company part naming checklist.", skills[^1].Description);
            var resources = (await client.ListResourcesAsync(cancellationToken: ct)).Select(r => r.Uri).ToArray();
            Assert.Contains(SkillUri, resources);
            Assert.All(bundledUris, uri => Assert.Contains(uri, resources));

            var detail = await client.GetSkillAsync(SkillUri, cancellationToken: ct);
            var read = await client.ReadSkillResourceAsync(detail, detail.Uri, cancellationToken: ct);
            var markdown = ((TextResourceContents)Assert.Single(read.Contents)).Text;
            Assert.StartsWith("---\nname: company-standards\ndescription: \"Company part naming checklist.\"\n---\n\n", markdown, StringComparison.Ordinal);
            Assert.Contains(UserSkillStore.ServedNotice, markdown, StringComparison.Ordinal);
            Assert.Contains(Body, markdown, StringComparison.Ordinal);
            // The file on disk holds the canonical skill without the served notice.
            Assert.DoesNotContain(UserSkillStore.ServedNotice, File.ReadAllText(Path.Combine(SkillsDir, SkillName, "SKILL.md")));

            var listed = Json(Text(await client.CallToolAsync("inventor_get_workflow", cancellationToken: ct)));
            var workflows = (JArray)listed["workflows"]!;
            Assert.Equal(new[] { "change", "getting_started", "save", "typed_tools", SkillName }, workflows.Select(w => (string)w["name"]!));
            Assert.Equal("user", (string?)workflows[workflows.Count - 1]["source"]);
            Assert.All(workflows.Take(4), w => Assert.Equal("built-in", (string?)w["source"]));
            foreach (var alias in new[] { SkillName, SkillUri })
            {
                var body = Text(await client.CallToolAsync("inventor_get_workflow",
                    new Dictionary<string, object?> { ["name"] = alias }, cancellationToken: ct));
                Assert.Equal(UserSkillStore.ServedNotice + "\n\n" + Body, body);
            }

            var conflict = await client.CallToolAsync("inventor_save_skill", new Dictionary<string, object?>
            {
                ["name"] = SkillName, ["description"] = "Second.", ["content"] = "# Second",
            }, cancellationToken: ct);
            Assert.True(conflict.IsError == true);
            Assert.Equal(InventorErrorCodes.CONFLICT, Code(Text(conflict)));
            var updated = await client.CallToolAsync("inventor_save_skill", new Dictionary<string, object?>
            {
                ["name"] = SkillName, ["description"] = "Second.", ["content"] = "# Second", ["overwrite"] = true,
            }, cancellationToken: ct);
            Assert.Equal("updated", (string?)Json(Text(updated))["action"]);
            var reread = await client.ReadSkillResourceAsync(await client.GetSkillAsync(SkillUri, cancellationToken: ct), SkillUri, cancellationToken: ct);
            Assert.Contains("# Second", ((TextResourceContents)Assert.Single(reread.Contents)).Text, StringComparison.Ordinal);

            var deleted = await client.CallToolAsync("inventor_delete_skill",
                new Dictionary<string, object?> { ["name"] = SkillUri }, cancellationToken: ct);
            Assert.False(deleted.IsError == true, Text(deleted));
            Assert.True(Json(Text(deleted)).Value<bool>("deleted"));
            Assert.False(Directory.Exists(Path.Combine(SkillsDir, SkillName)));

            Assert.Equal(bundledUris, (await client.ListSkillsAsync(cancellationToken: ct)).Select(s => s.Uri));
            Assert.DoesNotContain(SkillUri, (await client.ListResourcesAsync(cancellationToken: ct)).Select(r => r.Uri));
            await Assert.ThrowsAnyAsync<Exception>(() => client.GetSkillAsync(SkillUri, cancellationToken: ct).AsTask());
            var after = Json(Text(await client.CallToolAsync("inventor_get_workflow", cancellationToken: ct)));
            Assert.Equal(new[] { "change", "getting_started", "save", "typed_tools" }, ((JArray)after["workflows"]!).Select(w => (string)w["name"]!));
            var unknown = await client.CallToolAsync("inventor_get_workflow",
                new Dictionary<string, object?> { ["name"] = SkillName }, cancellationToken: ct);
            Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(Text(unknown)));

            var missing = await client.CallToolAsync("inventor_delete_skill",
                new Dictionary<string, object?> { ["name"] = SkillName }, cancellationToken: ct);
            Assert.True(missing.IsError == true);
            Assert.Equal(InventorErrorCodes.NOT_FOUND, Code(Text(missing)));
        });

        var log = File.ReadAllText(McpFeatureLogging.LogPath);
        Assert.DoesNotContain(SkillName, log);
        Assert.Contains("[Skills] skills/list count=5 ", log);
    }

    // Q9 9.3 (secret masking, rvt-mcp parity): a secret in a saved skill's arguments is masked in the call journal.
    // The skill itself is stored as written, as in rvt-mcp.
    [Fact]
    public async Task Secret_in_saved_skill_arguments_is_masked_in_the_call_journal()
    {
        var journal = Path.Combine(_root, "journal.jsonl");
        ServerLogger.Configure(true, journal);
        await WithPipeClientAsync(Config(), new UserSkillStore(SkillsDir), async (client, ct) =>
        {
            var saved = await client.CallToolAsync("inventor_save_skill", new Dictionary<string, object?>
            {
                ["name"] = "vault-access",
                ["description"] = "Vault login with Bearer DoNotJournalSecret2x",
                ["content"] = "# Vault\nUse password=\"DO_NOT_JOURNAL_SECRET_1\" to sign in.",
            }, cancellationToken: ct);
            Assert.False(saved.IsError == true, Text(saved));
            Assert.Equal("created", (string?)Json(Text(saved))["action"]);
        });

        var text = File.ReadAllText(journal);
        Assert.Contains("inventor_save_skill", text);
        Assert.Contains("password=\\\"***\\\"", text);
        Assert.DoesNotContain("DO_NOT_JOURNAL_SECRET_1", text);
        Assert.DoesNotContain("DoNotJournalSecret2x", text);
        Assert.Contains("DO_NOT_JOURNAL_SECRET_1", File.ReadAllText(Path.Combine(SkillsDir, "vault-access", "SKILL.md")));
    }

    // Q9 9.3: a bundled skill can be neither overwritten nor deleted, by id, prompt, skill name or URI.
    [Theory]
    [InlineData("change")]
    [InlineData("inventor-change")]
    [InlineData("getting-started")]
    [InlineData("typed-tools")]
    [InlineData("inventor-typed-tools")]
    [InlineData("skill://inventor-save/SKILL.md")]
    public void Bundled_skills_cannot_be_overwritten_or_deleted(string name)
    {
        var tools = Tools();
        var save = tools.SaveSkill(name, "Replacement.", "# Replacement", overwrite: true);
        var delete = tools.DeleteSkill(name);

        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(save));
        Assert.Contains("built-in", (string?)Json(save)["error"]?["message"]);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(delete));
        Assert.False(Directory.Exists(SkillsDir));
    }

    // Q9 9.3, FC-ERR-02: name and path validation; every refusal is INVALID_ARGUMENT and writes nothing.
    [Theory]
    [InlineData("")]
    [InlineData("Company")]
    [InlineData("company_standards")]
    [InlineData("-leading")]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("con")]
    [InlineData("lpt1")]
    [InlineData("skill://a/b/SKILL.md")]
    [InlineData("this-name-is-far-too-long-for-a-skill-folder-because-it-runs-past-64")]
    public void Invalid_skill_names_are_refused(string name)
    {
        var tools = Tools();
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.SaveSkill(name, "Desc.", "# Body")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.DeleteSkill(name)));
        Assert.False(Directory.Exists(SkillsDir));
    }

    // Q9 9.3: description and content limits (500 characters, 96 KiB file), plus empty values.
    [Fact]
    public void Description_and_content_limits_are_enforced()
    {
        var tools = Tools();
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.SaveSkill("a1", " ", "# Body")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.SaveSkill("a1", new string('d', 501), "# Body")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.SaveSkill("a1", "Desc.", "   ")));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.SaveSkill("a1", "Desc.", "# A\0B")));
        var tooLarge = tools.SaveSkill("a1", "Desc.", "# Big\n" + new string('x', UserSkillStore.MaxSkillFileBytes));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tooLarge));
        Assert.Contains("byte limit", (string?)Json(tooLarge)["error"]?["message"]);
        Assert.False(Directory.Exists(SkillsDir));

        var ok = Json(tools.SaveSkill("a1", new string('d', 500), "# Fits"));
        Assert.True(ok.Value<bool>("ok"));
    }

    // Q9 9.3: at most 50 user skills; the 51st is LIMIT_EXCEEDED, while updating an existing one still works.
    [Fact]
    public void Count_limit_returns_LIMIT_EXCEEDED_and_updates_still_work()
    {
        var tools = Tools();
        for (var i = 0; i < UserSkillStore.MaxUserSkills; i++)
            Assert.True(Json(tools.SaveSkill($"skill-{i:00}", "Desc.", "# Body")).Value<bool>("ok"));

        var full = tools.SaveSkill("one-more", "Desc.", "# Body");
        Assert.Equal(InventorErrorCodes.LIMIT_EXCEEDED, Code(full));
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "one-more")));
        Assert.Equal("updated", (string?)Json(tools.SaveSkill("skill-00", "Desc.", "# New", overwrite: true))["action"]);
    }

    // Q9 9.3 (rvt-mcp rule): pasted frontmatter is stripped when it matches; a different name or a
    // required_toolsets setting is refused rather than dropped.
    [Fact]
    public void Pasted_frontmatter_is_stripped_or_refused()
    {
        var tools = Tools();
        var stripped = Json(tools.SaveSkill("pasted", "From the argument.",
            "---\nname: pasted\ndescription: \"From the file.\"\n---\n\n# Pasted body"));
        Assert.True(stripped.Value<bool>("ok"), stripped.ToString());
        Assert.Equal("From the argument.", (string?)stripped["description"]);
        Assert.Equal("---\nname: pasted\ndescription: \"From the argument.\"\n---\n\n# Pasted body\n",
            File.ReadAllText(Path.Combine(SkillsDir, "pasted", "SKILL.md")));

        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.SaveSkill("other", "Desc.", "---\nname: pasted\n---\n\n# Body")));
        var toolsets = tools.SaveSkill("other", "Desc.", "---\nname: other\nrequired_toolsets: drawing\n---\n\n# Body");
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(toolsets));
        Assert.Contains("required_toolsets", (string?)Json(toolsets)["error"]?["message"]);

        // A Markdown rule at the start is content, not frontmatter.
        Assert.True(Json(tools.SaveSkill("rule-first", "Desc.", "---\n\n# Body after a rule")).Value<bool>("ok"));
    }

    // Q9 9.3: a junctioned skills folder is refused for writes and never served (symlink/reparse refusal).
    [Fact]
    public void Junctioned_skills_folder_is_refused_and_not_served()
    {
        var real = Path.Combine(_root, "real-skills");
        Directory.CreateDirectory(Path.Combine(real, "planted"));
        File.WriteAllText(Path.Combine(real, "planted", "SKILL.md"), "---\nname: planted\ndescription: \"Planted.\"\n---\n\n# Planted\n");
        _junction = SkillsDir;
        var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{_junction}\" \"{real}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
        Assert.True(new DirectoryInfo(_junction).Attributes.HasFlag(FileAttributes.ReparsePoint));

        var tools = Tools();
        var save = tools.SaveSkill("new-skill", "Desc.", "# Body");
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(save));
        Assert.Contains("symlink or reparse point", (string?)Json(save)["error"]?["message"]);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.DeleteSkill("planted")));
        Assert.Empty(new UserSkillStore(SkillsDir).ListAll());
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, Code(tools.GetWorkflow("planted")));
        Assert.False(Directory.Exists(Path.Combine(real, "new-skill")));
        Assert.True(File.Exists(Path.Combine(real, "planted", "SKILL.md")));
    }

    // Q9 9.3, FC-SRV-08 style: registered in meta under the default and send-code-off profiles, hidden under
    // --read-only and by --toolsets without meta, never an add-in wire command (so batch_execute cannot reach it).
    [Fact]
    public void Skill_edit_tools_are_meta_write_tools_hidden_under_read_only_and_never_wire_commands()
    {
        static string[] Names(InventorMcpConfig cfg) => Program.ResolveToolTypesForRegistration(cfg)
            .SelectMany(t => t.GetMethods())
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>())
            .Where(a => a?.Name != null && (!cfg.ReadOnly || a.ReadOnly))
            .Select(a => a!.Name!)
            .ToArray();

        var skillTools = new[] { "inventor_save_skill", "inventor_delete_skill" };
        Assert.All(skillTools, t => Assert.Contains(t, Names(new InventorMcpConfig())));
        Assert.All(skillTools, t => Assert.Contains(t, Names(new InventorMcpConfig { EnableSendCode = false })));
        Assert.All(skillTools, t => Assert.Contains(t, Names(new InventorMcpConfig { Toolsets = { "meta" } })));
        Assert.All(skillTools, t => Assert.DoesNotContain(t, Names(new InventorMcpConfig { Toolsets = { "all" }, ReadOnly = true })));
        Assert.All(skillTools, t => Assert.DoesNotContain(t, Names(new InventorMcpConfig { Toolsets = { "query" } })));
        Assert.Contains("inventor_get_workflow", Names(new InventorMcpConfig { Toolsets = { "all" }, ReadOnly = true }));

        var wire = ToolCatalog.ActiveWireCommands(new InventorMcpConfig { Toolsets = { "all" } });
        Assert.DoesNotContain("save_skill", wire);
        Assert.DoesNotContain("delete_skill", wire);

        foreach (var name in new[] { nameof(MetaTools.SaveSkill), nameof(MetaTools.DeleteSkill) })
        {
            var method = typeof(MetaTools).GetMethod(name)!;
            var attr = method.GetCustomAttribute<McpServerToolAttribute>()!;
            Assert.False(attr.ReadOnly);
            Assert.True(attr.Destructive);
            Assert.False(attr.Idempotent);
            Assert.False(attr.OpenWorld);
            Assert.Contains("Inventor undo cannot restore it", method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description);
            Assert.Equal("meta", ToolCatalog.ForCommand(attr.Name!.Substring("inventor_".Length), 0)!.Toolset);
        }
    }

    // Defense in depth: a read-only gateway refuses edits even if called directly; a host without a store refuses them.
    [Fact]
    public void Direct_calls_refuse_under_read_only_and_without_a_skill_store()
    {
        var readOnly = Tools(readOnly: true);
        Assert.Equal(InventorErrorCodes.READ_ONLY, Code(readOnly.SaveSkill("a1", "Desc.", "# Body")));
        Assert.Equal(InventorErrorCodes.READ_ONLY, Code(readOnly.DeleteSkill("a1")));
        Assert.False(Directory.Exists(SkillsDir));

        var noStore = new MetaTools(new PluginClient(Config()));
        Assert.Equal(InventorErrorCodes.TOOL_DISABLED, Code(noStore.SaveSkill("a1", "Desc.", "# Body")));
        Assert.Equal(InventorErrorCodes.TOOL_DISABLED, Code(noStore.DeleteSkill("a1")));
        var listed = Json(noStore.GetWorkflow());
        Assert.Equal(4, ((JArray)listed["workflows"]!).Count);
    }

    // A hand-edited file is served only when it parses: frontmatter with a description and a matching name.
    [Fact]
    public void Only_well_formed_skill_files_on_disk_are_listed()
    {
        void Put(string folder, string text)
        {
            Directory.CreateDirectory(Path.Combine(SkillsDir, folder));
            File.WriteAllText(Path.Combine(SkillsDir, folder, "SKILL.md"), text, new UTF8Encoding(false));
        }
        Put("good-one", "---\r\nname: good-one\r\ndescription: Hand written.\r\n---\r\n\r\n# Good\r\n");
        Put("no-frontmatter", "# Body only\n");
        Put("wrong-name", "---\nname: other\ndescription: \"x\"\n---\n\n# Body\n");
        Put("no-description", "---\nname: no-description\n---\n\n# Body\n");
        Put("with-toolsets", "---\nname: with-toolsets\ndescription: \"x\"\nrequired_toolsets: drawing\n---\n\n# Body\n");
        Put("Upper", "---\nname: Upper\ndescription: \"x\"\n---\n\n# Body\n");
        Put("inventor-change", "---\nname: inventor-change\ndescription: \"x\"\n---\n\n# Shadow\n");

        var listed = new UserSkillStore(SkillsDir).ListAll();
        var skill = Assert.Single(listed);
        Assert.Equal("good-one", skill.Name);
        Assert.Equal("Hand written.", skill.Description);
        Assert.Equal("# Good", skill.Body);
    }

    private async Task WithPipeClientAsync(InventorMcpConfig cfg, UserSkillStore store, Func<McpClient, CancellationToken, Task> assertion)
    {
        var pluginClient = new PluginClient(cfg);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(cfg);
        builder.Services.AddSingleton<ServerState>();
        builder.Services.AddSingleton(pluginClient);
        builder.Services.AddSingleton(_ => new CodeModuleStore(Path.Combine(_root, "modules")));
        builder.Services.AddSingleton(store);

        var c2s = new Pipe();
        var s2c = new Pipe();
        var mcp = builder.Services
            .AddMcpServer(Program.ConfigureMcpServerOptions)
            .WithStreamServerTransport(c2s.Reader.AsStream(), s2c.Writer.AsStream());
        Program.RegisterMcpSurface(mcp, cfg, pluginClient.GatewayIdentity);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(c2s.Writer.AsStream(), s2c.Reader.AsStream()),
                new McpClientOptions { ClientInfo = new Implementation { Name = "ipt-userskills-client", Version = "1.0" } },
                cancellationToken: cts.Token);
            await assertion(client, cts.Token);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }
}
#pragma warning restore MCPEXP005
