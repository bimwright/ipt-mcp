using System;
using System.Linq;
using System.Reflection;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Declares the surface: 155 all-enabled, 149 code-off and 41 read-only.
/// These expectations do not claim that the current source has been built or tested.
/// </summary>
public sealed class RegistrationCountTests
{
    private static Type[] Types(InventorMcpConfig cfg)
        => Program.ResolveToolTypesForRegistration(cfg).ToArray();

    /// <summary>Every MCP tool name (the <c>[McpServerTool(Name=...)]</c>) exposed under a config.</summary>
    private static string[] ToolNames(InventorMcpConfig cfg)
        => Types(cfg)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Where(m => !cfg.ReadOnly || m.GetCustomAttribute<McpServerToolAttribute>()?.ReadOnly == true)
            .Select(m => m.GetCustomAttributes(typeof(McpServerToolAttribute), false)
                          .Cast<McpServerToolAttribute>().FirstOrDefault()?.Name)
            .Where(n => n is not null)
            .Select(n => n!)
            .ToArray();

    private static InventorMcpConfig AllEnabled() => new InventorMcpConfig
    {
        Toolsets = { "all" },
        EnableSendCode = true,   // surface the `code` toolset
        EnableToolBaker = true,  // default, but explicit for clarity
    };

    [Fact]
    public void All_toolsets_with_send_code_register_exactly_146_tools()
    {
        var names = ToolNames(AllEnabled());

        // No duplicate MCP names may collide.
        var distinct = names.Distinct(StringComparer.Ordinal).ToArray();
        Assert.Equal(distinct.Length, names.Length);

        Assert.Equal(155, names.Length);
    }

    [Fact]
    public void The_146_tools_match_the_frozen_surface()
    {
        var names = new HashSet<string>(ToolNames(AllEnabled()), StringComparer.Ordinal);

        var expected = new[]
        {
            "inventor_get_ipart_info", "inventor_create_ipart_factory", "inventor_update_ipart_table", "inventor_set_ipart_row",
            "inventor_generate_ipart_members", "inventor_sync_ipart_excel", "inventor_place_ipart_member", "inventor_change_ipart_member",
            "inventor_list_sketch_points", "inventor_add_sketch_point_dimension",
            // drawing (22: 2 query, 20 write)
            "inventor_find_view_geometry", "inventor_sketch_on_view", "inventor_hide_view_edges",
            "inventor_get_drawing_info", "inventor_new_drawing", "inventor_add_sheet", "inventor_set_title_block",
            "inventor_add_drawing_view", "inventor_add_section_view", "inventor_edit_drawing_view",
            "inventor_add_drawing_dimension", "inventor_add_balloon", "inventor_export_drawing", "inventor_capture_sheet", "inventor_add_drawing_note", "inventor_add_drawing_table", "inventor_add_drawing_symbol", "inventor_edit_drawing_annotation", "inventor_delete_drawing_items", "inventor_edit_drawing_table", "inventor_set_drawing_styles", "inventor_edit_sheet",
            // meta (6)
            "inventor_list_available_targets", "inventor_get_current_target", "inventor_switch_target", "inventor_get_workflow",
            "inventor_save_skill", "inventor_delete_skill",
            // query (9) + document (7)
            "inventor_report_task_result", "inventor_get_report_history", "inventor_health", "inventor_list_open_documents", "inventor_get_document_state", "inventor_get_document_info",
            "inventor_list_bodies", "inventor_list_features", "inventor_list_faces", "inventor_list_edges", "inventor_probe_brep",
            "inventor_new_part", "inventor_new_assembly", "inventor_open_document",
            "inventor_save_document", "inventor_close_document", "inventor_set_units", "inventor_set_material",
            "inventor_save_all", "inventor_open_documents", "inventor_close_documents", "inventor_save_checkpoint", "inventor_manage_checkpoints",
            // parameters (7)
            "inventor_list_parameters", "inventor_get_parameter", "inventor_set_parameter", "inventor_create_parameter",
            "inventor_list_excel_tables", "inventor_link_excel_table", "inventor_reload_excel_table",
            // properties (4)
            "inventor_get_iproperty", "inventor_set_iproperty", "inventor_get_mass_properties", "inventor_list_iproperty_sets",
            // sketch (10)
            "inventor_create_sketch", "inventor_project_geometry", "inventor_draw_line", "inventor_draw_circle",
            "inventor_draw_rectangle", "inventor_draw_arc", "inventor_add_sketch_dimension",
            "inventor_add_sketch_constraint", "inventor_draw_text", "inventor_close_sketch",
            // feature (17)
            "inventor_extrude", "inventor_revolve", "inventor_fillet", "inventor_chamfer",
            "inventor_create_work_plane", "inventor_create_work_axis",
            "inventor_hole", "inventor_circular_pattern", "inventor_rectangular_pattern", "inventor_combine", "inventor_batch_execute",
            "inventor_loft", "inventor_sweep", "inventor_create_work_point", "inventor_create_bim_connector",
            "inventor_create_part", "inventor_build_solids",
            // export (12)
            "inventor_capture_view", "inventor_export_step", "inventor_export_stl", "inventor_export_dxf",
            "inventor_view_fit", "inventor_set_view_orientation", "inventor_set_camera", "inventor_export_sat",
            "inventor_derive_envelope", "inventor_set_view_state", "inventor_export_bodies_sat", "inventor_export_bodies_stl",
            // code (6: send_code + modules + iLogic source authoring)
            "inventor_send_code", "inventor_save_code_module", "inventor_list_code_modules", "inventor_delete_code_module",
            "inventor_ilogic_run_snippet",
            // toolbaker (6)
            "inventor_list_baked_tools", "inventor_list_bake_suggestions", "inventor_create_bake_issue_draft",
            "inventor_run_baked_tool", "inventor_accept_bake_suggestion", "inventor_dismiss_bake_suggestion",
            // assembly (3 write)
            "inventor_place_occurrence", "inventor_add_constraint", "inventor_create_imate",
            "inventor_place_occurrences", "inventor_delete_occurrences", "inventor_set_occurrence_state",
            "inventor_set_appearance", "inventor_reset_appearance",
            "inventor_create_design_view",
            // assembly_query (7 read-only)
            "inventor_list_interfaces", "inventor_check_interference", "inventor_measure_min_distance",
            "inventor_get_assembly_bom", "inventor_list_constraints", "inventor_list_occurrences",
            "inventor_audit_model",
            // sheet_fabrication (7 write) + sheet_fabrication_query (1 read-only)
            "inventor_new_sheet_fabrication_part", "inventor_sheet_fabrication_face", "inventor_sheet_fabrication_flange",
            "inventor_sheet_fabrication_cut", "inventor_flat_pattern", "inventor_set_sheet_fabrication_thickness",
            "inventor_unwrap_try", "inventor_sheet_fabrication_info",
            // ilogic (4 read-only: list_rules/get_rule/read_log/list_commands; 4 write)
            "inventor_ilogic_list_rules", "inventor_ilogic_get_rule", "inventor_ilogic_read_log",
            "inventor_ilogic_run_rule", "inventor_ilogic_run_external_rule", "inventor_ilogic_upsert_rule",
            "inventor_list_commands", "inventor_run_command", "inventor_undo",
        };

        Assert.Equal(155, expected.Length);
        foreach (var e in expected)
            Assert.True(names.Contains(e), $"missing expected tool: {e}");
        // and nothing extra beyond the expected surface
        foreach (var n in names)
            Assert.True(expected.Contains(n), $"unexpected extra tool: {n}");
    }

    [Fact]
    public void Health_is_present_and_read_only_survivable()
    {
        // Present when all enabled.
        Assert.Contains("inventor_health", ToolNames(AllEnabled()));

        // Survives --read-only because it lives in QueryTools and the handler is read-only.
        var ro = new InventorMcpConfig { Toolsets = { "all" }, ReadOnly = true, EnableSendCode = true };
        Assert.Contains("inventor_health", ToolNames(ro));
    }

    [Fact]
    public void Disabling_source_execution_hides_upsert_but_keeps_existing_rule_execution()
    {
        var names = ToolNames(new InventorMcpConfig { Toolsets = { "all" }, EnableSendCode = false });
        Assert.Equal(149, names.Length);
        Assert.DoesNotContain("inventor_ilogic_upsert_rule", names);
        Assert.DoesNotContain("inventor_ilogic_run_snippet", names);
        Assert.Contains("inventor_ilogic_run_rule", names);
        Assert.Contains("inventor_ilogic_run_external_rule", names);
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 1)]
    public void SheetFabrication_toolsets_can_be_selected_by_their_new_names(bool readOnly, int expectedCount)
    {
        var cfg = new InventorMcpConfig
        {
            Toolsets = { "SHEET_FABRICATION", "sheet_fabrication_query" },
            ReadOnly = readOnly,
        };
        var names = ToolNames(cfg);

        Assert.Equal(expectedCount, names.Length);
        Assert.Contains("inventor_sheet_fabrication_info", names);
        if (readOnly)
            Assert.DoesNotContain("inventor_sheet_fabrication_flange", names);
        else
            Assert.Contains("inventor_sheet_fabrication_flange", names);
    }

    [Fact]
    public void ReadOnly_registration_keeps_meta_query_assemblyquery_and_readonly_toolbaker_types()
    {
        var cfg = new InventorMcpConfig { Toolsets = { "all" }, ReadOnly = true, EnableSendCode = true };
        var types = Types(cfg);
        var names = ToolNames(cfg);

        // Kept: meta (MetaTools), query (QueryTools), assembly_query (AssemblyQueryTools), read-only toolbaker (ToolBakerTools).
        Assert.Contains(typeof(MetaTools), types);
        Assert.Contains(typeof(QueryTools), types);
        Assert.Contains(typeof(AssemblyQueryTools), types);
        Assert.Contains(typeof(ToolBakerTools), types);
        Assert.Contains(typeof(DrawingQueryTools), types);
        Assert.DoesNotContain(typeof(DrawingTools), types);
        Assert.Contains(typeof(SheetFabricationQueryTools), types);
        Assert.DoesNotContain(typeof(SheetFabricationTools), types);
        Assert.Contains(typeof(ILogicTools), types);
        Assert.Equal(12, types.Length);
        Assert.Equal(41, names.Length);
        Assert.Contains($"({names.Length} tools)", Program.HelpText());
        Assert.Contains("inventor_find_view_geometry", names);
        Assert.Contains("inventor_audit_model", names);

        // Dropped: every write/export/code/toolbaker_write owner.
        Assert.DoesNotContain(typeof(DocumentTools), types);
        Assert.Contains(typeof(ParameterTools), types);
        Assert.Contains(typeof(PropertyTools), types);
        Assert.DoesNotContain(typeof(SketchTools), types);
        Assert.DoesNotContain(typeof(FeatureTools), types);
        Assert.Contains(typeof(ExportTools), types);
        Assert.Contains(typeof(CodeTools), types);
        Assert.DoesNotContain(typeof(ToolBakerWriteTools), types);
        Assert.DoesNotContain(typeof(AssemblyTools), types);

        foreach (var writeTool in new[]
                 {
                     "inventor_new_part", "inventor_new_assembly", "inventor_open_document",
                     "inventor_save_document", "inventor_close_document", "inventor_set_units",
                     "inventor_set_material", "inventor_place_occurrence", "inventor_add_constraint",
                     "inventor_create_imate", "inventor_sketch_on_view", "inventor_hide_view_edges", "inventor_create_design_view"
                 })
            Assert.DoesNotContain(writeTool, names);
    }

    [Fact]
    public void Default_config_registers_150_tools_with_send_code()
    {
        var names = ToolNames(new InventorMcpConfig());
        Assert.Contains("inventor_send_code", names);
        Assert.Contains("inventor_ilogic_run_snippet", names);
        Assert.Equal(155, names.Length);
    }
}
