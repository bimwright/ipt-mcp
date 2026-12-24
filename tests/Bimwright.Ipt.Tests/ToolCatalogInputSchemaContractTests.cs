using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Bake;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Presentation.History;
using Bimwright.Ipt.Shared.ToolCatalog;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

public sealed class ToolCatalogInputSchemaContractTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-contract-" + Guid.NewGuid().ToString("N"));
    private readonly string _pipeName = "BimwrightIptContract-" + Guid.NewGuid().ToString("N");

    public ToolCatalogInputSchemaContractTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        ToolCatalogStore.Clear();
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task Every_dispatched_tool_wire_params_match_ToolCatalog_schema_with_zero_extra_parameters()
    {
        var allConfig = InventorMcpConfig.Load(new[] { "--local-app-data", _root });
        allConfig.TimeoutMs = 5000;
        allConfig.EnableSendCode = true;
        allConfig.EnableToolBaker = true;
        allConfig.Toolsets.Clear();
        allConfig.Toolsets.Add("all");
        allConfig.ReportDirectory = Path.Combine(_root, "reports");
        Directory.CreateDirectory(allConfig.DescriptorDirectory);

        var descriptor = new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            InventorYear = 2027,
            ProcessId = Environment.ProcessId,
            HostApp = "Inventor",
            Transport = "pipe",
            PipeName = _pipeName,
            AuthToken = "test-token",
            Capabilities = DocumentTargetFixture.Capabilities.Concat(new[] { ToolMetadata.ToolCatalogCapability }).ToArray(),
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };
        File.WriteAllText(Path.Combine(allConfig.DescriptorDirectory, "target.json"), JsonConvert.SerializeObject(descriptor));

        var catalogTypes = Program.ResolveToolTypesForRegistration(allConfig);
        var catalog = ToolCatalog.Build(catalogTypes);
        Assert.True(ToolCatalogStore.AcceptCatalogJson(JsonConvert.SerializeObject(new { tools = ToolCatalog.AllTools() }, Formatting.None)));

        var modulesDir = Path.Combine(_root, "modules");
        var moduleStore = new CodeModuleStore(modulesDir);

        // Seed a baked tool record so inventor_run_baked_tool dispatches run_baked_tool over the wire.
        BakePaths.EnsureDir(allConfig);
        using (var db = new BakeDb(BakePaths.Db(allConfig)))
        {
            db.Migrate();
            Assert.True(db.TryInsertRegistryRecord(new Shared.ToolBaker.BakedToolRecord
            {
                Name = "preset_extrude",
                Description = "Preset extrude",
                Source = "preset",
                HandlerTool = "extrude",
                ParamsSchema = "{\"type\":\"object\",\"properties\":{\"distance_mm\":{\"type\":\"number\"}}}",
                FixedArgs = "{\"sketch_name\":\"Sketch1\"}",
                Sequence = "[\"extrude\"]",
                SourceCode = "// preset"
            }));
        }

        var captured = new ConcurrentQueue<JObject>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var listenerTask = RunPipeListenerAsync(_pipeName, captured, cts.Token);

        var client = new PluginClient(allConfig).Confirmed();
        var state = new ServerState(allConfig);
        var outDir = Path.Combine(_root, "exports");
        Directory.CreateDirectory(outDir);
        var outSat = Path.Combine(outDir, "part.sat");
        var outStl = Path.Combine(outDir, "part.stl");
        var outStp = Path.Combine(outDir, "part.stp");
        var outDxf = Path.Combine(outDir, "part.dxf");
        var outIpt = Path.Combine(outDir, "envelope.ipt");
        var outPng = Path.Combine(outDir, "view.png");
        var outPdf = Path.Combine(outDir, "drawing.pdf");

        var query = new QueryTools(client);
        var docs = new DocumentTools(client);
        var paramTools = new ParameterTools(client);
        var props = new PropertyTools(client);
        var sketch = new SketchTools(client);
        var feature = new FeatureTools(client);
        var export = new ExportTools(client);
        var code = new CodeTools(client, moduleStore, state);
        var bakerWrite = new ToolBakerWriteTools(client, allConfig, moduleStore, state);
        var asm = new AssemblyTools(client);
        var asmQuery = new AssemblyQueryTools(client);
        var drawQuery = new DrawingQueryTools(client);
        var draw = new DrawingTools(client);
        var sheetQuery = new SheetFabricationQueryTools(client);
        var sheet = new SheetFabricationTools(client);
        var ilogic = new ILogicTools(client);
        var ipart = new IPartTools(client);

        // Save one module so send_code with modules=["geo"] resolves cleanly (SaveCodeModule also exercises send_code dry-compile).
        await code.SaveCodeModule("geo", "static double Sq(double x) => x * x;", ct: cts.Token);

        var invocations = new List<(string ExpectedCommand, Func<Task<string>> Invoke)>
        {
            // QueryTools
            ("health", () => query.Health(check_updates: false, ct: cts.Token)),
            ("report_task_result", () => query.ReportTaskResult("job-1", "completed", "Done", "Body", ct: cts.Token)),
            ("list_open_documents", () => query.ListOpenDocuments(filter: "Part", dirty_only: true, ct: cts.Token)),
            ("get_document_state", () => query.GetDocumentState(document: "P1.ipt", scope: "active", ct: cts.Token)),
            ("get_document_info", () => query.GetDocumentInfo(document: "P1.ipt", references: true, ct: cts.Token)),
            ("list_bodies", () => query.ListBodies(max_items: 50, document: "P1.ipt", ct: cts.Token)),
            ("list_features", () => query.ListFeatures(max_items: 25, include_health: false, document: "P1.ipt", ct: cts.Token)),
            ("list_faces", () => query.ListFaces(body: "body:1", surface_type: "plane", max_items: 20, document: "P1.ipt", ct: cts.Token)),
            ("list_edges", () => query.ListEdges(body: "body:1", curve_type: "circle", max_items: 20, document: "P1.ipt", ct: cts.Token)),
            ("probe_brep", () => query.ProbeBrep(body: "body:1", min_diameter_mm: 5, max_diameter_mm: 50, max_items: 20, ct: cts.Token)),
            ("list_sketch_points", () => query.ListSketchPoints("Sketch1", document: "P1.ipt", max_items: 50, ct: cts.Token)),

            // DocumentTools
            ("new_part", () => docs.NewPart(template: @"C:\templates\Standard.ipt", ct: cts.Token)),
            ("new_assembly", () => docs.NewAssembly(template: @"C:\templates\Standard.iam", ct: cts.Token)),
            ("open_document", () => docs.OpenDocument(@"C:\parts\P1.ipt", visible: true, silent: true, ct: cts.Token)),
            ("save_document", () => docs.SaveDocument(path: @"C:\parts\P1.ipt", document: "P1.ipt", silent: true, allow_format_upgrade: false, ct: cts.Token)),
            ("close_document", () => docs.CloseDocument(save: false, document: "P1.ipt", silent: true, allow_format_upgrade: false, ct: cts.Token)),
            ("set_units", () => docs.SetUnits("mm", ct: cts.Token)),
            ("set_material", () => docs.SetMaterial("Steel", document: "P1.ipt", ct: cts.Token)),
            ("save_all", () => docs.SaveAll(root: "A1.iam", update: true, dry_run: true, silent: true, allow_format_upgrade: false, ct: cts.Token)),
            ("open_documents", () => docs.OpenDocuments(new[] { @"C:\parts\P1.ipt" }, visible: false, silent: true, ct: cts.Token)),
            ("close_documents", () => docs.CloseDocuments(documents: new[] { "P1.ipt" }, all: false, keep_active: true, save: false, silent: true, allow_format_upgrade: false, ct: cts.Token)),
            ("save_checkpoint", () => docs.SaveCheckpoint("chk-1", reason: "before edit", milestone: true, allow_format_upgrade: false, timeout_seconds: 60, ct: cts.Token)),
            ("manage_checkpoints", () => docs.ManageCheckpoints("list", keep_last: 5, dry_run: true, plan_hash: "abc", checkpoint_id: "c1", timeout_seconds: 60, ct: cts.Token)),

            // ParameterTools
            ("list_parameters", () => paramTools.ListParameters(document: "P1.ipt", ct: cts.Token)),
            ("get_parameter", () => paramTools.GetParameter("plate_w", document: "P1.ipt", ct: cts.Token)),
            ("set_parameter", () => paramTools.SetParameter("plate_w", "50 mm", document: "P1.ipt", ct: cts.Token)),
            ("create_parameter", () => paramTools.CreateParameter("rib_h", "12", "mm", document: "P1.ipt", ct: cts.Token)),
            ("list_excel_tables", () => paramTools.ListExcelTables(document: "P1.ipt", ct: cts.Token)),
            ("link_excel_table", () => paramTools.LinkExcelTable(@"C:\data\params.xlsx", start_cell: "A2", document: "P1.ipt", ct: cts.Token)),
            ("reload_excel_table", () => paramTools.ReloadExcelTable("tbl-1", document: "P1.ipt", ct: cts.Token)),

            // PropertyTools
            ("get_iproperty", () => props.GetIProperty("Design Tracking Properties", "Part Number", document: "P1.ipt", ct: cts.Token)),
            ("set_iproperty", () => props.SetIProperty("Design Tracking Properties", "Part Number", "PN-01", document: "P1.ipt", ct: cts.Token)),
            ("list_iproperty_sets", () => props.ListIPropertySets(include_values: true, max_items: 100, document: "P1.ipt", ct: cts.Token)),
            ("get_mass_properties", () => props.GetMassProperties(document: "P1.ipt", ct: cts.Token)),

            // SketchTools
            ("create_sketch", () => sketch.CreateSketch("XY", ct: cts.Token)),
            ("project_geometry", () => sketch.ProjectGeometry(new[] { "edge:1" }, ct: cts.Token)),
            ("draw_line", () => sketch.DrawLine(0, 0, 10, 0, ct: cts.Token)),
            ("draw_circle", () => sketch.DrawCircle(5, 5, 3, ct: cts.Token)),
            ("draw_rectangle", () => sketch.DrawRectangle(0, 0, 20, 10, ct: cts.Token)),
            ("draw_arc", () => sketch.DrawArc(0, 0, 10, 0, 90, ct: cts.Token)),
            ("add_sketch_dimension", () => sketch.AddSketchDimension("line:1", JsonElem("\"25 mm\""), ct: cts.Token)),
            ("add_sketch_point_dimension", () => sketch.AddSketchPointDimension("p1", "p2", "horizontal", JsonElem("15"), document: "P1.ipt", text_position: new[] { 5.0, 2.0 }, ct: cts.Token)),
            ("add_sketch_constraint", () => sketch.AddSketchConstraint("horizontal", new[] { "line:1" }, ct: cts.Token)),
            ("draw_text", () => sketch.DrawText("PORT A", new[] { 5.0, 5.0 }, sketch_name: "Sketch1", font_size_mm: 3.5, rotation_deg: 90, ct: cts.Token)),
            ("close_sketch", () => sketch.CloseSketch(sketchName: "Sketch1", ct: cts.Token)),

            // FeatureTools
            ("extrude", () => feature.Extrude("Sketch1", JsonElem("\"20 mm\""), operation: "join", direction: "positive", name: "Ext1", affected_bodies: new[] { "body:1" }, ct: cts.Token)),
            ("combine", () => feature.Combine("body:1", new[] { "body:2" }, operation: "cut", keep_tool_bodies: true, name: "Comb1", ct: cts.Token)),
            ("batch_execute", () => feature.BatchExecute(JsonElem("[{\"command\":\"list_bodies\",\"params\":{}}]"), continue_on_error: true, ct: cts.Token)),
            ("loft", () => feature.Loft(new[] { "S1", "S2" }, operation: "join", centerline: "Path1", merge_tangent_faces: true, closed: false, name: "Loft1", ct: cts.Token)),
            ("sweep", () => feature.Sweep("Prof1", "Path1", operation: "join", orientation: "normal_to_path", name: "Sweep1", ct: cts.Token)),
            ("revolve", () => feature.Revolve("Sketch1", "XAxis", JsonElem("180"), operation: "join", ct: cts.Token)),
            ("fillet", () => feature.Fillet(2.5, edgeIds: new[] { "edge:1" }, edges: JsonElem("{\"kind\":\"circular\"}"), ct: cts.Token)),
            ("chamfer", () => feature.Chamfer(new[] { "edge:1" }, 1.5, ct: cts.Token)),
            ("create_work_plane", () => feature.CreateWorkPlane("fixed", refs: new[] { "XY Plane" }, offset: 10, origin: JsonElem("[0,0,10]"), x_axis: JsonElem("[1,0,0]"), y_axis: JsonElem("[0,1,0]"), name: "WP1", visible: false, ct: cts.Token)),
            ("create_work_point", () => feature.CreateWorkPoint(JsonElem("[10,20,30]"), construction: true, name: "WPT1", visible: true, ct: cts.Token)),
            ("create_bim_connector", () => feature.CreateBimConnector("body:1/edge:3", kind: "pipe", name: "Conn1", nominal_diameter_mm: 50, system_type: "domestic_cold", flow_direction: "in", connection_type: "threaded", description: "inlet", ct: cts.Token)),
            ("create_work_axis", () => feature.CreateWorkAxis("edge", new[] { "edge:1" }, ct: cts.Token)),
            ("hole", () => feature.Hole(new HoleFaceDto { Kind = "planar", Normal = "+Z", Extreme = "max", NearMm = new[] { 0.0, 0.0, 5.0 } }, new[] { new[] { 10.0, 10.0, 5.0 } }, 6.5, kind: "counterbore", through: false, depth_mm: 8, cbore_diameter_mm: 10, cbore_depth_mm: 3, csink_diameter_mm: 11, csink_angle_deg: 82, tapped: new HoleTappedDto { Designation = "M6x1", Class = "6H", RightHanded = true, FullDepth = false, ThreadDepthMm = 6 }, ct: cts.Token)),
            ("circular_pattern", () => feature.CircularPattern(new[] { "Hole1" }, "Z Axis", 4, angle_deg: 360, natural_direction: true, ct: cts.Token)),
            ("rectangular_pattern", () => feature.RectangularPattern(new[] { "Hole1" }, "X Axis", 3, 20, dir2: "Y Axis", count2: 2, spacing_mm2: 10, natural_direction1: true, natural_direction2: false, ct: cts.Token)),
            ("create_part", () => feature.CreatePart(JsonElem("{\"features\":[{\"sketch\":{\"profile\":{\"rect\":[10,10]}}},{\"extrude\":{\"distance\":5}}]}"), dry_run: true, timeout_ms: 10000, ct: cts.Token)),
            ("build_solids", () => feature.BuildSolids(JsonElem("[{\"name\":\"plate\",\"box\":{\"min\":[0,0,0],\"max\":[10,10,5]}}]"), document: "P1.ipt", defaults: JsonElem("{\"box\":{}}"), stop_on_error: true, dry_run: true, detail: true, ct: cts.Token)),

            // ExportTools
            ("capture_view", () => export.CaptureView(1280, 720, outputPath: outPng, inline: false, design_view: "Default", design_view_create: false, object_visibility: JsonElem("{\"sketches\":false}"), occurrence_visibility: JsonElem("[{\"selector\":\"A:1\",\"visible\":true}]"), orientation: "iso_top_right", camera: JsonElem("{\"eye\":[10,10,10]}"), fit: true, shots: JsonElem("[{\"orientation\":\"front\"}]"), include_image: false, ct: cts.Token)),
            ("set_view_state", () => export.SetViewState(design_view: "Clean", design_view_create: true, object_visibility: JsonElem("{\"sketches\":false}"), occurrence_visibility: JsonElem("[{\"selector\":\"A:1\",\"visible\":false}]"), ct: cts.Token)),
            ("export_step", () => export.ExportStep(outStp, ct: cts.Token)),
            ("export_stl", () => export.ExportStl(outStl, ct: cts.Token)),
            ("export_sat", () => export.ExportSat(outSat, acis_version: 7.0, ct: cts.Token)),
            ("export_bodies_sat", () => export.ExportBodiesSat(JsonElem("[{\"document\":\"P1.ipt\",\"bodies\":[\"body:1\"]}]"), outDir, verify: true, overwrite: true, detail: false, ct: cts.Token)),
            ("export_bodies_stl", () => export.ExportBodiesStl(JsonElem("[{\"document\":\"P1.ipt\",\"bodies\":[\"body:1\"]}]"), outDir, layout: "combined", format: "ascii", units: "m", file_name: "bodies.stl", tolerance_mm: 0.1, verify: true, overwrite: true, detail: false, ct: cts.Token)),
            ("derive_envelope", () => export.DeriveEnvelope(outIpt, sourcePath: @"C:\parts\P1.ipt", deriveStyle: "single_no_seams", includeBodies: new[] { "body:1" }, boundingBox: false, includeParameters: true, useOrientedMinBoundingBox: false, activate: false, ct: cts.Token)),
            ("export_dxf", () => export.ExportDxf(outDxf, "sketch", sketchName: "Sketch1", ct: cts.Token)),
            ("view_fit", () => export.ViewFit(ct: cts.Token)),
            ("set_view_orientation", () => export.SetViewOrientation("iso_top_right", fit: true, ct: cts.Token)),
            ("set_camera", () => export.SetCamera(eye: JsonElem("[10,20,30]"), target: JsonElem("[0,0,0]"), up: JsonElem("[0,0,1]"), perspective: true, extents_mm: new[] { 100.0, 80.0 }, fit: true, ct: cts.Token)),

            // CodeTools
            ("send_code", () => code.SendCode("return 1;", modules: new[] { "geo" }, timeout_ms: 10000, silent: true, data: JsonElem("{\"x\":1}"), compile_only: true, result_contract: "task_v1", usage_context: "test", raw_numbers: true, ct: cts.Token)),
            ("ilogic_upsert_rule", () => code.UpsertRule("Rule1", "MsgBox(1)", document: "P1.ipt", run: false, silent: true, ct: cts.Token)),
            ("ilogic_run_snippet", () => code.ILogicRunSnippet("Dim x = 1", document: "P1.ipt", silent: true, timeout_ms: 10000, ct: cts.Token)),

            // ToolBakerWriteTools
            ("run_baked_tool", () => bakerWrite.RunBakedTool("preset_extrude", "{\"distance_mm\":15}", cts.Token)),

            // AssemblyTools
            ("create_design_view", () => asm.CreateDesignView("CleanView", document: "A1.iam", source: "Master", occurrence_visibility: new[] { JsonElem("{\"occurrence_path\":\"A:1\",\"visible\":true}") }, appearance: new[] { JsonElem("{\"occurrence_path\":\"A:1\",\"asset\":\"Steel\"}") }, activate: true, timeout_ms: 10000, ct: cts.Token)),
            ("place_occurrence", () => asm.PlaceOccurrence(@"C:\parts\P1.ipt", grounded: true, position_mm: new[] { 1.0, 2.0, 3.0 }, rotation_deg_xyz: new[] { 0.0, 0.0, 90.0 }, ct: cts.Token)),
            ("add_constraint", () => asm.AddConstraint("angle", new ConstraintSideDto { Occurrence = "A:1", Ref = "IF_TOP" }, new ConstraintSideDto { Occurrence = "B:1", Ref = "IF_BOTTOM" }, offset_mm: 2, angle_deg: 45, insert_opposed: true, ct: cts.Token)),
            ("create_imate", () => asm.CreateIMate("IF_TOP", "mate", new FaceSelectorDto { Kind = "planar", Normal = "+Z", Extreme = "max" }, offset_mm: 0, insert_opposed: true, distance_mm: 0, ct: cts.Token)),
            ("place_occurrences", () => asm.PlaceOccurrences(JsonElem("[{\"path\":\"C:\\\\parts\\\\P1.ipt\"}]"), continue_on_error: false, document: "A1.iam", ct: cts.Token)),
            ("delete_occurrences", () => asm.DeleteOccurrences(JsonElem("{\"names\":[\"A:1\"]}"), dry_run: true, document: "A1.iam", ct: cts.Token)),
            ("set_occurrence_state", () => asm.SetOccurrenceState(JsonElem("{\"names\":[\"A:1\"]}"), visible: true, suppressed: false, grounded: true, pose: JsonElem("{\"origin_mm\":[0,0,0]}"), @lock: "grounded", dry_run: true, document: "A1.iam", ct: cts.Token)),
            ("set_appearance", () => asm.SetAppearance(occurrences: JsonElem("[\"A:1\"]"), document: "A1.iam", bodies: new[] { "body:1" }, rgb: new[] { 255, 0, 0 }, opacity: 0.8, asset: null, name: "Red", ct: cts.Token)),
            ("reset_appearance", () => asm.ResetAppearance(occurrences: JsonElem("[\"A:1\"]"), document: "A1.iam", bodies: new[] { "body:1" }, ct: cts.Token)),

            // AssemblyQueryTools
            ("list_interfaces", () => asmQuery.ListInterfaces(occurrence: "A:1", ct: cts.Token)),
            ("check_interference", () => asmQuery.CheckInterference(occurrences: new[] { "A:1" }, set_a: JsonElem("[\"A:1\"]"), set_b: JsonElem("[\"B:1\"]"), bbox_prefilter: true, max_pairs: 100, document: "A1.iam", ct: cts.Token)),
            ("measure_min_distance", () => asmQuery.MeasureMinDistance(a: new MeasureSideDto { Occurrence = "A:1", Ref = "IF_TOP" }, b: new MeasureSideDto { Occurrence = "B:1", Ref = "IF_BOT" }, document: "A1.iam", ct: cts.Token)),
            ("measure_min_distance", () => asmQuery.MeasureMinDistance(set_a: JsonElem("[\"A:1\"]"), set_b: JsonElem("[\"B:1\"]"), threshold_mm: 5.0, max_results: 50, document: "A1.iam", ct: cts.Token)),
            ("get_assembly_bom", () => asmQuery.GetAssemblyBom(max_rows: 100, ct: cts.Token)),
            ("list_constraints", () => asmQuery.ListConstraints(ct: cts.Token)),
            ("list_occurrences", () => asmQuery.ListOccurrences(selector: JsonElem("[\"A:1\"]"), fields: new[] { "name" }, output: "inline", document: "A1.iam", ct: cts.Token)),
            ("audit_model", () => asmQuery.AuditModel(document: "A1.iam", checks: new[] { "references", "constraints", "sketches" }, root_dir: @"C:\proj", include_mass: true, max_items: 25, ct: cts.Token)),

            // DrawingQueryTools
            ("get_drawing_info", () => drawQuery.GetDrawingInfo(document: "D1.idw", sheet: "Sheet:1", include: "summary", max_items: 100, offset: 0, references: true, styles: false, timeout_ms: 10000, ct: cts.Token)),
            ("find_view_geometry", () => drawQuery.FindViewGeometry("View1", document: "D1.idw", sheet: "Sheet:1", model_point_mm: new[] { 0.0, 0.0, 0.0 }, occurrence_path: "A:1", kind: "all", visible_only: true, tolerance_mm: 0.5, max_items: 50, offset: 0, refresh: false, timeout_ms: 10000, ct: cts.Token)),

            // DrawingTools
            ("sketch_on_view", () => draw.SketchOnView("SK1", new[] { JsonElem("{\"line\":{\"from\":[0,0],\"to\":[10,0]}}") }, document: "D1.idw", sheet: "Sheet:1", view: "View1", space: "sheet", layer: "0", color_rgb: new[] { 0, 0, 0 }, weight_mm: 0.25, timeout_ms: 10000, ct: cts.Token)),
            ("hide_view_edges", () => draw.HideViewEdges("D1.idw", "Sheet:1", "View1", occurrences: JsonElem("[\"A:1\"]"), max_model_size_mm: 10, dry_run: true, timeout_ms: 10000, ct: cts.Token)),
            ("new_drawing", () => draw.NewDrawing("D1", @"C:\templates\Standard.idw", projection: "third_angle", annotation_defaults: JsonElem("{}"), visible: true, timeout_ms: 10000, ct: cts.Token)),
            ("add_sheet", () => draw.AddSheet("Sheet:2", document: "D1.idw", code: "S2", size: "A3", orientation: "landscape", border: "Default Border", title_block: "ANSI A", prompts: new Dictionary<string, string> { ["TITLE"] = "Part" }, timeout_ms: 10000, ct: cts.Token)),
            ("set_title_block", () => draw.SetTitleBlock("D1.idw", sheet: "Sheet:1", title_block: "ANSI A", prompts: new Dictionary<string, string> { ["TITLE"] = "Part" }, iproperties: JsonElem("[{\"name\":\"Title\",\"value\":\"Part\"}]"), timeout_ms: 10000, ct: cts.Token)),
            ("add_drawing_view", () => draw.AddDrawingView("View1", "base", new[] { 100.0, 100.0 }, document: "D1.idw", sheet: "Sheet:1", model: "P1.ipt", orientation: "front", scale: 1, style: "hidden_line_removed", design_view: "Master", design_view_associative: true, label: "A", timeout_ms: 10000, ct: cts.Token)),
            ("add_section_view", () => draw.AddSectionView("Sec1", "View1", new[] { new[] { 0.0, 0.0 }, new[] { 50.0, 0.0 } }, new[] { 200.0, 100.0 }, document: "D1.idw", sheet: "Sheet:1", direction: "positive", depth_mm: 10, scale: 1, style: "hidden_line_removed", rotation_deg: 0, label: "B", inherit_3d: JsonElem("{}"), timeout_ms: 10000, ct: cts.Token)),
            ("edit_drawing_view", () => draw.EditDrawingView("D1.idw", "Sheet:1", "View1", position_mm: new[] { 120.0, 120.0 }, scale: 0.5, style: "hidden_line", label: "A", suppressed: false, rotation_deg: 0, rebuild: false, timeout_ms: 10000, ct: cts.Token)),
            ("add_drawing_dimension", () => draw.AddDrawingDimension(new[] { new DrawingDimensionItem { Name = "Dim1", View = "View1", Kind = "horizontal", Intents = new[] { JsonElem("{\"model_point_mm\":[0,0,0]}"), JsonElem("{\"model_point_mm\":[10,0,0]}") }, TextPosition = new[] { 50.0, 50.0 } } }, document: "D1.idw", sheet: "Sheet:1", timeout_ms: 10000, ct: cts.Token)),
            ("add_balloon", () => draw.AddBalloon(new[] { new DrawingBalloonItem { Name = "B1", View = "View1", OccurrencePath = "A:1", Text = "1", Position = new[] { 80.0, 80.0 } } }, document: "D1.idw", sheet: "Sheet:1", mode: "symbol", symbol: "SYM1", prompts: new Dictionary<string, string> { ["NO"] = "1" }, allow_model_bom_change: false, timeout_ms: 10000, ct: cts.Token)),
            ("export_drawing", () => draw.ExportDrawing("D1.idw", "pdf", outPdf, sheets: new[] { "Sheet:1" }, all_sheets: false, dpi: 300, overwrite_existing: true, silent: true, timeout_ms: 10000, ct: cts.Token)),
            ("capture_sheet", () => draw.CaptureSheet("D1.idw", "Sheet:1", region_mm: JsonElem("{\"min\":[0,0],\"max\":[100,100]}"), width: 800, height: 600, inline: false, output_path: outPng, include_image: false, timeout_ms: 10000, ct: cts.Token)),
            ("add_drawing_note", () => draw.AddDrawingNote("Note1", "HELLO", new[] { 50.0, 50.0 }, document: "D1.idw", sheet: "Sheet:1", kind: "general", style: "Note Text", layer: "0", box_mm: JsonElem("{\"width\":40,\"height\":10}"), timeout_ms: 10000, ct: cts.Token)),
            ("add_drawing_table", () => draw.AddDrawingTable("Tab1", new[] { new DrawingTableColumn { Heading = "Col1", WidthMm = 20 } }, new[] { new[] { "A" } }, new[] { 20.0, 200.0 }, document: "D1.idw", sheet: "Sheet:1", title: "Table", style: "Default", anchor: "top_left", row_heights_mm: new[] { 8.0 }, timeout_ms: 10000, ct: cts.Token)),
            ("add_drawing_symbol", () => draw.AddDrawingSymbol("Sym1", "symbol", document: "D1.idw", sheet: "Sheet:1", definition: "DEF1", position_mm: new[] { 60.0, 60.0 }, prompts: new Dictionary<string, string> { ["A"] = "1" }, rotation_deg: 0, scale: 1, view: "View1", intent: JsonElem("{\"model_point_mm\":[0,0,0]}"), style: "Default", layer: "0", timeout_ms: 10000, ct: cts.Token)),
            ("edit_drawing_annotation", () => draw.EditDrawingAnnotation(new[] { JsonElem("{\"kind\":\"note\",\"name\":\"Note1\",\"changes\":{\"text_override\":\"UPDATED\"}}") }, document: "D1.idw", sheet: "Sheet:1", rebuild: false, timeout_ms: 10000, ct: cts.Token)),
            ("delete_drawing_items", () => draw.DeleteDrawingItems("D1.idw", "Sheet:1", selector: JsonElem("{\"kind\":\"note\",\"names\":[\"Note1\"]}"), dry_run: true, timeout_ms: 10000, ct: cts.Token)),
            ("edit_drawing_table", () => draw.EditDrawingTable(JsonElem("{\"title\":\"Updated\"}"), name: "Tab1", document: "D1.idw", sheet: "Sheet:1", rebuild: false, timeout_ms: 10000, ct: cts.Token)),
            ("edit_drawing_table", () => draw.EditDrawingTable(JsonElem("{\"title\":\"Updated\"}"), locator: JsonElem("{\"document_id\":\"doc\",\"sheet_id\":\"sh\",\"kind\":\"table\",\"reference_key\":\"AQ==\"}"), document: "D1.idw", sheet: "Sheet:1", rebuild: false, timeout_ms: 10000, ct: cts.Token)),
            ("set_drawing_styles", () => draw.SetDrawingStyles(JsonElem("{\"layers\":[{\"name\":\"0\",\"weight_mm\":0.25}]}"), document: "D1.idw", sheet: "Sheet:1", timeout_ms: 10000, ct: cts.Token)),
            ("edit_sheet", () => draw.EditSheet("Sheet:1", JsonElem("{\"delete\":true}"), document: "D1.idw", contents: new[] { JsonElem("{\"kind\":\"note\",\"name\":\"Note1\"}") }, timeout_ms: 10000, ct: cts.Token)),

            // SheetFabricationQueryTools & SheetFabricationTools
            ("sheet_fabrication_info", () => sheetQuery.SheetFabricationInfo(document: "SM1.ipt", ct: cts.Token)),
            ("new_sheet_fabrication_part", () => sheet.NewSheetFabricationPart(template: @"C:\templates\Sheet Metal (mm).ipt", ct: cts.Token)),
            ("sheet_fabrication_face", () => sheet.SheetFabricationFace("Sketch1", name: "Face1", document: "SM1.ipt", ct: cts.Token)),
            ("sheet_fabrication_flange", () => sheet.SheetFabricationFlange(new[] { "edge:1" }, JsonElem("25"), angle_deg: 90, bend_radius_mm: 1.5, name: "Flange1", document: "SM1.ipt", ct: cts.Token)),
            ("sheet_fabrication_cut", () => sheet.SheetFabricationCut("Slot1", cut_across_bends: true, cut_normal_to_flat: true, direction: "positive", name: "Cut1", document: "SM1.ipt", ct: cts.Token)),
            ("sheet_fabrication_flat_pattern", () => sheet.FlatPattern(face: "face:1", document: "SM1.ipt", ct: cts.Token)),
            ("sheet_fabrication_set_thickness", () => sheet.SetSheetFabricationThickness(JsonElem("\"2.5 mm\""), document: "SM1.ipt", ct: cts.Token)),
            ("unwrap_try", () => sheet.UnwrapTry(new[] { "face:1" }, alignment: "origin", auto_face_chain: true, merge_result_body: false, keep: false, document: "P1.ipt", ct: cts.Token)),

            // ILogicTools
            ("ilogic_list_rules", () => ilogic.ListRules(document: "P1.ipt", ct: cts.Token)),
            ("ilogic_get_rule", () => ilogic.GetRule("Rule1", document: "P1.ipt", ct: cts.Token)),
            ("ilogic_read_log", () => ilogic.ReadLog(max_chars: 4096, ct: cts.Token)),
            ("ilogic_run_rule", () => ilogic.RunRule("Rule1", document: "P1.ipt", arguments: JsonElem("{\"L\":100}"), silent: true, ct: cts.Token)),
            ("ilogic_run_external_rule", () => ilogic.RunExternalRule("ExtRule", document: "P1.ipt", arguments: JsonElem("{\"L\":100}"), silent: true, ct: cts.Token)),
            ("list_commands", () => ilogic.ListCommands(filter: "Zoom", max_items: 50, ct: cts.Token)),
            ("run_command", () => ilogic.RunCommand("AppZoomallCmd", silent: true, ct: cts.Token)),
            ("undo", () => ilogic.Undo(steps: 1, ct: cts.Token)),

            // IPartTools
            ("get_ipart_info", () => ipart.GetInfo(document: "Factory.ipt", max_rows: 50, row_offset: 0, ct: cts.Token)),
            ("create_ipart_factory", () => ipart.CreateFactory(@"C:\parts\Factory.ipt", "M1", JsonElem("[{\"name\":\"W\",\"kind\":\"parameter\",\"target\":\"width\"}]"), document: "P1.ipt", ct: cts.Token)),
            ("update_ipart_table", () => ipart.UpdateTable(JsonElem("[{\"member\":\"M1\",\"part_number\":\"PN-1\",\"values\":{\"W\":\"10 mm\"}}]"), dry_run: true, document: "Factory.ipt", ct: cts.Token)),
            ("set_ipart_row", () => ipart.SetRow("M1", document: "Factory.ipt", ct: cts.Token)),
            ("generate_ipart_members", () => ipart.GenerateMembers(new[] { "M1" }, dry_run: true, document: "Factory.ipt", ct: cts.Token)),
            ("sync_ipart_excel", () => ipart.SyncExcel(path: @"C:\data\cat.xlsx", sheet: "Sheet1", header_cell: "A1", mapping: JsonElem("{}"), dry_run: true, document: "Factory.ipt", ct: cts.Token)),
            ("place_ipart_member", () => ipart.PlaceMember("Factory.ipt", "M1", position_mm: new[] { 0.0, 0.0, 0.0 }, grounded: true, document: "A1.iam", ct: cts.Token)),
            ("change_ipart_member", () => ipart.ChangeMember("M1:1", "M2", document: "A1.iam", ct: cts.Token)),
        };

        // Ensure complete coverage of every plugin-dispatched wire command in ToolCatalog.
        var nonDispatchedServerTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "get_workflow" // MetaTools server-only workflow guide
        };
        var expectedCommands = ToolCatalog.ActiveWireCommands(allConfig)
            .Where(c => !nonDispatchedServerTools.Contains(c)
                && !string.Equals(c, "flat_pattern", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(c, "set_sheet_fabrication_thickness", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var invokedCommands = invocations.Select(i => i.ExpectedCommand).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = expectedCommands.Where(c => !invokedCommands.Contains(c)).OrderBy(c => c).ToArray();
        Assert.True(missing.Length == 0, "Contract test missing plugin-dispatched commands: " + string.Join(", ", missing));

        // Execute every tool invocation and capture wire envelopes.
        var wireEnvelopesByCommand = new List<(string Command, JObject Params)>();
        foreach (var (expectedCommand, invoke) in invocations)
        {
            var beforeCount = captured.Count;
            var responseJson = await invoke();
            var matched = captured.Skip(beforeCount)
                .Where(e => string.Equals((string?)e["command"], expectedCommand, StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.True(matched.Count >= 1,
                $"Tool '{expectedCommand}' did not dispatch onto the wire. Response was: {responseJson}");

            foreach (var env in matched)
            {
                var wireParams = Assert.IsType<JObject>(env["params"]);
                wireEnvelopesByCommand.Add((expectedCommand, wireParams));
            }
        }

        cts.Cancel();
        try { await listenerTask; } catch (OperationCanceledException) { }

        // Validate every captured wire payload against ToolCatalog AND ToolCatalogStore via ActivityInputInspector.
        var failures = new List<string>();
        foreach (var (command, wireParams) in wireEnvelopesByCommand)
        {
            var serverMeta = ToolCatalog.ForCommand(command, 5000);
            var storeEntry = ToolCatalogStore.FindTool(command);
            if (serverMeta == null || string.IsNullOrWhiteSpace(serverMeta.ParametersSchema))
            {
                failures.Add($"{command}: missing ToolCatalog ParametersSchema");
                continue;
            }
            if (storeEntry == null || string.IsNullOrWhiteSpace(storeEntry.ParametersSchema))
            {
                failures.Add($"{command}: missing ToolCatalogStore ParametersSchema");
                continue;
            }

            var model = ActivityInputInspector.Inspect(serverMeta.ParametersSchema, wireParams.ToString(Formatting.None));
            if (!model.HasSchema || model.ParseFailed)
            {
                failures.Add($"{command}: ActivityInputInspector failed (HasSchema={model.HasSchema}, ParseFailed={model.ParseFailed})");
                continue;
            }

            var extras = model.Parameters.Where(p => p.IsExtra).Select(p => p.Name).ToArray();
            if (extras.Length > 0)
            {
                failures.Add($"{command}: unexpected IsExtra parameters [{string.Join(", ", extras)}]; wire={wireParams.ToString(Formatting.None)}");
            }

            var storeModel = ActivityInputInspector.Inspect(storeEntry.ParametersSchema, wireParams.ToString(Formatting.None));
            var storeExtras = storeModel.Parameters.Where(p => p.IsExtra).Select(p => p.Name).ToArray();
            if (storeExtras.Length > 0)
            {
                failures.Add($"{command} (ToolCatalogStore): unexpected IsExtra parameters [{string.Join(", ", storeExtras)}]");
            }
        }

        Assert.True(failures.Count == 0, "Schema-vs-wire contract failures:\n" + string.Join("\n", failures));
    }

    private static JsonElement JsonElem(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static async Task RunPipeListenerAsync(string pipeName, ConcurrentQueue<JObject> captured, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var server = new NamedPipeServerStream(
                pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await server.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            var line = await reader.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(line)) continue;
            var env = JObject.Parse(line);
            captured.Enqueue(env);
            await writer.WriteLineAsync(new JObject
            {
                ["id"] = env["id"],
                ["ok"] = true,
                ["data"] = new JObject { ["ok"] = true, ["accepted"] = true },
                ["meta"] = new JObject(),
            }.ToString(Formatting.None));
        }
    }
}
