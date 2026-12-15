using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Tests;

public sealed class ToolDescriptionLengthTests
{
    // Claude Code truncates a preloaded tool description at 4,096 characters.
    private const int MaxDescriptionLength = 4096;
    private const int MaxParameterDescriptionBytes = 2048;

    // INSTR-MOVE-TO-TOOL: every tool description, inventor_send_code included, fits in 4,096 chars and UTF-8 bytes.
    [Fact]
    public void Every_tool_description_fits_in_4096_characters_INSTR_MOVE_TO_TOOL()
    {
        var all = ServerInstructionsTests.AllToolMethods().ToList();
        Assert.True(all.Count >= 150, "expected the full tool catalog, found " + all.Count);
        var tooLongChars = all.Where(d => d.Description.Length > MaxDescriptionLength)
            .Select(d => d.Name + "=" + d.Description.Length).ToList();
        Assert.True(tooLongChars.Count == 0, "Descriptions over 4096 characters: " + string.Join(", ", tooLongChars));
        var tooLongBytes = all.Where(d => Encoding.UTF8.GetByteCount(d.Description) > MaxDescriptionLength)
            .Select(d => d.Name + "=" + Encoding.UTF8.GetByteCount(d.Description)).ToList();
        Assert.True(tooLongBytes.Count == 0, "Descriptions over 4096 UTF-8 bytes: " + string.Join(", ", tooLongBytes));
    }

    // Keep parameter descriptions bounded so moving detail off a tool description does not recreate truncation in inputSchema.
    [Fact]
    public void Every_tool_parameter_description_fits_in_2048_utf8_bytes()
    {
        var tooLong = ServerInstructionsTests.AllToolMethods()
            .SelectMany(t => t.Method.GetParameters().Select(p => (
                Key: t.Name + "." + p.Name,
                Bytes: Encoding.UTF8.GetByteCount(p.GetCustomAttribute<DescriptionAttribute>()?.Description ?? ""))))
            .Where(x => x.Bytes > MaxParameterDescriptionBytes)
            .Select(x => x.Key + "=" + x.Bytes)
            .ToList();
        Assert.True(tooLong.Count == 0, "Parameter descriptions over 2048 UTF-8 bytes: " + string.Join(", ", tooLong));
    }

    // The send_code detail that left the tool description lives on its parameters, so nothing was dropped.
    [Fact]
    public void Send_code_parameters_carry_the_script_guidance_moved_out_of_the_description()
    {
        var parameters = typeof(CodeTools).GetMethod(nameof(CodeTools.SendCode))!.GetParameters()
            .ToDictionary(p => p.Name!, p => p.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "");
        Assert.Contains(SendCodeHelperGuide.Text, parameters["code"]);
        Assert.Contains("COM interop tips", parameters["code"]);
        Assert.Contains("System.IO.Path.{GetFileName", parameters["code"]);
        Assert.Contains("size_hint", parameters["code"]);
        Assert.Contains("inventor_save_code_module", parameters["modules"]);
        Assert.Contains("600000", parameters["timeout_ms"]);
        Assert.Contains("SilentOperation", parameters["silent"]);
        Assert.Contains("512 KiB", parameters["data"]);
        Assert.Contains("bake_hint", parameters["data"]);
        Assert.Contains("diagnostics", parameters["compile_only"]);
        Assert.Contains("TASK_RESULT_REQUIRED", parameters["result_contract"]);
    }

    // Eager (alwaysLoad) descriptor caps protect clients with shared customization budgets (e.g. Antigravity's
    // 20,000-token pool where oversized eager tools are evicted largest-first): <= 1,200 UTF-8 bytes per eager
    // tool (~400 tokens at 3 B/token) and <= 2,800 UTF-8 bytes total per server (~900 tokens for the 3 startup tools).
    internal const int MaxEagerToolBytes = 1200;
    internal const int MaxServerEagerBytes = 2800;

    private static Tool[] CreateEagerProtocolTools()
    {
        var result = new List<Tool>();
        foreach (var entry in ServerInstructionsTests.AllToolMethods())
        {
            if (!Program.AlwaysLoadToolNames.Contains(entry.Name, StringComparer.Ordinal))
                continue;
            var tool = McpServerTool.Create(entry.Method, _ => throw new InvalidOperationException("not invoked")).ProtocolTool;
            tool.InputSchema = BooleanInputSchema.Normalize(tool.InputSchema);
            result.Add(tool);
        }
        return result.ToArray();
    }

    private static int MeasureEagerDescriptorBytes(Tool tool)
    {
        var json = JsonSerializer.Serialize(new
        {
            name = tool.Name,
            description = tool.Description,
            inputSchema = tool.InputSchema
        }, McpJsonUtilities.DefaultOptions);
        return Encoding.UTF8.GetByteCount(json);
    }

    [Fact]
    public void Always_load_tools_each_fit_eager_descriptor_budget()
    {
        var eager = CreateEagerProtocolTools();
        Assert.Equal(Program.AlwaysLoadToolNames.Length, eager.Length);

        var oversized = new List<string>();
        foreach (var tool in eager)
        {
            var bytes = MeasureEagerDescriptorBytes(tool);
            if (bytes > MaxEagerToolBytes)
                oversized.Add($"{tool.Name}={bytes}B (cap {MaxEagerToolBytes}B)");
            if (tool.Name != "inventor_report_task_result")
                Assert.True((tool.Description ?? "").Length <= 600,
                    $"{tool.Name} description is {(tool.Description ?? "").Length} chars (core cap 600).");
        }
        Assert.True(oversized.Count == 0, "Eager tools over per-tool byte budget: " + string.Join(", ", oversized));
    }

    [Fact]
    public void Always_load_tools_total_fits_server_eager_budget()
    {
        var eager = CreateEagerProtocolTools();
        Assert.Equal(Program.AlwaysLoadToolNames.Length, eager.Length);

        var totalBytes = eager.Sum(MeasureEagerDescriptorBytes);
        Assert.True(totalBytes <= MaxServerEagerBytes,
            $"Total eager tool descriptors = {totalBytes} UTF-8 bytes, cap is {MaxServerEagerBytes} bytes.");
    }
}
