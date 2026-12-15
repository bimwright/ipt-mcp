using Bimwright.Ipt.Server;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Owner decision Q5 (BW-PERM-001): a tool that deletes or overwrites existing data advertises
/// destructiveHint=true, even when Inventor undo can restore it. Annotations are read from the tools
/// that <see cref="Program.RegisterToolsets"/> registers, the same path the server uses for tools/list.
/// </summary>
public sealed class ToolPermissionSemanticsTests
{
    // Write tools that advertised destructiveHint=false before Q5.
    private static readonly string[] MarkedDestructiveUnderQ5 =
    {
        "inventor_delete_occurrences", "inventor_batch_execute",
        "inventor_set_units", "inventor_set_material", "inventor_set_parameter", "inventor_reload_excel_table",
        "inventor_set_iproperty", "inventor_set_view_state", "inventor_set_occurrence_state",
        "inventor_set_appearance", "inventor_reset_appearance", "inventor_set_sheet_fabrication_thickness",
        "inventor_update_ipart_table", "inventor_set_ipart_row", "inventor_generate_ipart_members",
        "inventor_sync_ipart_excel", "inventor_change_ipart_member",
        "inventor_run_baked_tool", "inventor_accept_bake_suggestion", "inventor_dismiss_bake_suggestion",
    };

    // Write tools reviewed under Q5 that stay destructiveHint=false: they create new data, change only the
    // session or the camera, or are left for the owner to decide (constraints that move existing geometry,
    // camera tools). A new write tool must be added here or be marked destructive.
    private static readonly string[] ReviewedNonDestructiveWrites =
    {
        "inventor_switch_target", "inventor_new_part", "inventor_new_assembly", "inventor_open_document",
        "inventor_open_documents", "inventor_create_parameter", "inventor_link_excel_table",
        "inventor_create_sketch", "inventor_project_geometry", "inventor_draw_line", "inventor_draw_circle",
        "inventor_draw_rectangle", "inventor_draw_arc", "inventor_add_sketch_dimension",
        "inventor_add_sketch_point_dimension", "inventor_add_sketch_constraint", "inventor_draw_text",
        "inventor_close_sketch", "inventor_extrude", "inventor_combine", "inventor_loft", "inventor_sweep",
        "inventor_revolve", "inventor_fillet", "inventor_chamfer", "inventor_create_work_plane",
        "inventor_create_work_point", "inventor_create_bim_connector", "inventor_create_work_axis",
        "inventor_hole", "inventor_circular_pattern", "inventor_rectangular_pattern", "inventor_create_part",
        "inventor_build_solids", "inventor_set_view_orientation", "inventor_set_camera",
        "inventor_create_design_view", "inventor_place_occurrence", "inventor_add_constraint",
        "inventor_create_imate", "inventor_place_occurrences", "inventor_sketch_on_view",
        "inventor_new_drawing", "inventor_add_sheet", "inventor_add_drawing_view", "inventor_add_section_view",
        "inventor_add_drawing_dimension", "inventor_capture_sheet", "inventor_add_drawing_note",
        "inventor_add_drawing_table", "inventor_add_drawing_symbol", "inventor_new_sheet_fabrication_part",
        "inventor_sheet_fabrication_face", "inventor_sheet_fabrication_flange", "inventor_sheet_fabrication_cut",
        "inventor_flat_pattern", "inventor_unwrap_try", "inventor_create_ipart_factory",
        "inventor_place_ipart_member",
    };

    public static IEnumerable<object[]> ToolsMarkedDestructiveUnderQ5
        => MarkedDestructiveUnderQ5.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(ToolsMarkedDestructiveUnderQ5))]
    public void Tool_that_deletes_or_overwrites_existing_data_publishes_destructive_hint(string name)
    {
        var tool = Assert.Single(RegisteredTools(), t => t.ProtocolTool.Name == name).ProtocolTool;
        Assert.NotNull(tool.Annotations);
        Assert.False(tool.Annotations!.ReadOnlyHint, name);
        Assert.True(tool.Annotations.DestructiveHint, name);
    }

    [Fact]
    public void Every_non_destructive_write_tool_was_reviewed_under_the_destructive_rule()
    {
        var tools = RegisteredTools().Select(t => t.ProtocolTool).ToList();
        Assert.All(ReviewedNonDestructiveWrites, name => Assert.Contains(tools, t => t.Name == name));
        var unreviewed = tools
            .Where(t => t.Name != "inventor_send_code" && t.Annotations?.ReadOnlyHint != true && t.Annotations?.DestructiveHint != true)
            .Select(t => t.Name)
            .Except(ReviewedNonDestructiveWrites, StringComparer.Ordinal)
            .ToArray();
        Assert.True(unreviewed.Length == 0,
            "Write tools with destructiveHint=false that were not reviewed under Q5: " + string.Join(", ", unreviewed));
    }

    [Theory]
    [InlineData("inventor_save_code_module")]
    [InlineData("inventor_delete_code_module")]
    public void Code_module_write_tools_are_destructive_and_non_idempotent(string name)
    {
        var tool = Assert.Single(RegisteredTools(), t => t.ProtocolTool.Name == name).ProtocolTool;
        Assert.NotNull(tool.Annotations);
        Assert.False(tool.Annotations!.ReadOnlyHint, name);
        Assert.True(tool.Annotations.DestructiveHint, name);
        Assert.False(tool.Annotations.IdempotentHint, name);
        Assert.False(tool.Annotations.OpenWorldHint, name);
    }

    private static IReadOnlyList<McpServerTool> RegisteredTools()
    {
        var config = new InventorMcpConfig { EnableSendCode = true, EnableToolBaker = true, Toolsets = { "all" } };
        var types = Program.ResolveToolTypesForRegistration(config);
        var services = new ServiceCollection();
        Program.RegisterToolsets(services.AddMcpServer(), types);
        using var provider = services.BuildServiceProvider();
        var tools = provider.GetServices<McpServerTool>().ToList();
        var declared = types.SelectMany(t => t.GetMethods())
            .Count(m => m.GetCustomAttributes(typeof(McpServerToolAttribute), false).Length > 0);
        Assert.Equal(declared, tools.Count);
        return tools;
    }
}
