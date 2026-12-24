# MCP Tool Catalog (155 Tools)

`ipt-mcp` exposes **155 tools** across **19 toolsets** by default (`--toolsets all`): **149 tools** with `--disable-send-code`, and **41 read-only tools** under `--read-only`. All MCP tool names start with `inventor_`.

All length inputs use **mm** and angles use **degrees**; the add-in converts to Inventor's internal centimeters and radians at the handler boundary.

## Shared Runtime Conventions

- **Targeting a document (`document`):** Document-level tools accept an optional `document` argument (full path, display name, file name, or unique substring of a document already in Inventor memory, including assembly references). It never opens or activates a file automatically; ambiguous or unknown names return candidates. Omit it to target the active document.
- **Occurrence selectors:** Bulk assembly tools share one selector shape: `{names?: [glob], regex?, file?: glob, path_contains?, leaf?: false, max_depth?, include_suppressed?: false, limit?}` (or a string / array of strings). Globs support `*` and `?`; a glob containing `/` matches occurrence paths (`SUB:1/PART:2`). Zero matches or exceeding `limit` fails with closest candidates and never truncates silently.
- **Dialogs (`silent=true`):** Save, open, close, export, batch document tools, and drawing title-block tools (`new_drawing`, `add_sheet`, `set_title_block`) run under `Application.SilentOperation` by default so Inventor answers prompts with defaults instead of blocking on hidden modal dialogs. Fill prompted title-block entries with `inventor_set_title_block`.
- **Host busy vs timeout:** While a modal dialog is open or the STA queue is full, every command except health returns `HOST_BUSY` immediately (command not started; safe to retry once free). `TARGET_BUSY` and `TARGET_UNAVAILABLE` also confirm nothing ran. `TIMEOUT` means the command started and did not finish in time; inspect document state before retrying writes. `inventor_health` probes `host_busy`, `busy_reason` (`modal_dialog` or `sta_busy`), and `modal_dialog {open, title}` without touching Inventor's STA thread, and the add-in accepts up to 4 concurrent connections.

## `meta` (6 tools, 3 read-only)

Server-side target discovery and binding, workflow guides and user skills (never round-trip to the add-in except when verifying).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_list_available_targets` | Yes | List detected live Inventor add-in targets (year, PID, transport, active document, `selected` flag). |
| `inventor_get_current_target` | Yes | Report the bound target without selecting one (`bound=false` with live candidates if unbound). |
| `inventor_switch_target` | No | Pin target by `pid:<n>`, `id:<target_id>`, `auto`, or year (`2022-2027`); `rebind=true` leaves a live target; `verify=true` confirms the active document for writes. Excluded under `--read-only`. |
| `inventor_get_workflow` | Yes | Read a bundled workflow guide (`change`, `getting_started`, `save`, `typed_tools`) or a user skill, or list them (`source`: `built-in` or `user`); read-only fallback for clients without MCP Skills. |
| `inventor_save_skill` | No | Save a user Markdown skill (`name`, `description`, `content`, `overwrite`) to `%LOCALAPPDATA%\Bimwright\ipt-mcp\skills\<name>\SKILL.md`; served at once in MCP Skills (`skills/list`, `resources/list`) and `inventor_get_workflow`. Bundled skills cannot be replaced; at most 50 skills of 96 KiB (`CONFLICT`, `LIMIT_EXCEEDED`); arguments are masked in the call journal and History. Excluded under `--read-only`. |
| `inventor_delete_skill` | No | Delete a user skill by name or `skill://<name>/SKILL.md` (`NOT_FOUND` when missing); bundled skills cannot be deleted. Excluded under `--read-only`. |

## `query` (12 tools, 12 read-only)

Read-only host health, model inspection, and agent task reporting tools.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_health` | Yes | Check host connectivity, modal/STA state, and loaded server/plugin identities; pass `check_updates=true` once at session start. |
| `inventor_report_task_result` | Yes | Submit an agent-reported job outcome (`task_id`, `outcome`, `summary`, optional Markdown `body`); displays summary toast and saves report JSON without changing the model. |
| `inventor_get_report_history` | Yes | Read saved agent reports under `%LOCALAPPDATA%\Bimwright\ipt-mcp\reports\` (paginated summaries or full report by `report_id`). |
| `inventor_list_open_documents` | Yes | List documents loaded in Inventor memory (title, path, type, `is_active`, `dirty`, `visible`; optional `filter` or `dirty_only`). |
| `inventor_get_document_state` | Yes | Inspect save readiness (`mode`, `is_modified`, `dirty_references`, `modifiable`, `saved_in_version`, `needs_migrating`, `document_id`, save policy, and `old_versions_to_keep`). |
| `inventor_get_document_info` | Yes | Return title, full path, document type, dirty flag, and optional file references (`references=true`). |
| `inventor_list_bodies` | Yes | List solid bodies (`body:N`, name, `volume_mm3`, `bbox_mm`, `face_count`, `created_by`, `visible`). |
| `inventor_list_features` | Yes | List part features in tree order (`name`, `type`, `health`, `suppressed`, `body_names`). |
| `inventor_list_faces` | Yes | List part faces (`body:B/face:F`, `surface_type`, geometry parameters, area, normal/axis). |
| `inventor_list_edges` | Yes | List part edges (`body:B/edge:E`, `curve_type`, endpoints, radius/center, adjacent faces). |
| `inventor_probe_brep` | Yes | Survey part B-rep for port mouths: planar faces with inner-loop circular edges (corrected normal, `center_mm`, `port_diameter_mm`, edge refs). |
| `inventor_list_sketch_points` | Yes | Inspect a named 2D sketch: opaque `point_ref` handles, XY coordinates in mm, roles (`circle_center`, endpoints), and `origin_ref` (`max_items` default 200, 1-1000). |

## `document` (12 tools, 0 read-only)

Document creation, opening, saving, closing, units, material, and checkpoint lifecycle.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_new_part` | No | Create a new part document (`.ipt`); optional template path. |
| `inventor_new_assembly` | No | Create a new assembly document (`.iam`); optional template path. |
| `inventor_open_document` | No | Open an existing Inventor document from a full path (`visible=false` loads without window). |
| `inventor_save_document` | No | Save active or targeted document enforcing `inventor_get_document_state` policy (refuses templates/read-only/never-saved in place; `allow_format_upgrade=true` for older files; `path` Save-As never overwrites). |
| `inventor_close_document` | No | Close active or targeted document (`save=true` enforces save policy and keeps the document open if save is refused). |
| `inventor_set_units` | No | Set the active document's length unit (`mm`, `cm`, `m`, `in`, `ft`). |
| `inventor_set_material` | No | Assign an existing material from the document's material library to a part. |
| `inventor_save_all` | No | Update and save a root document plus dirty referenced documents silently (`dry_run` supported; enforces save policy). |
| `inventor_open_documents` | No | Open multiple documents in one call silently (`visible=false` default for `document`-targeted edits). |
| `inventor_close_documents` | No | Close multiple documents by path/name or all visible ones (`keep_active`, `save=true` enforces per-file save policy). |
| `inventor_save_checkpoint` | No | Copy confirmed active local file into `<name>.checkpoints\` (saving first if dirty), SHA-256 verified and indexed (`REFERENCES_NOT_CAPTURED` for assemblies/drawings). |
| `inventor_manage_checkpoints` | No | `action=list`, `prune` (`dry_run=true` preview + `plan_hash` apply; keeps milestones), or `restore` to `<name>-restored-<id>.<ext>` without overwriting the working file. |

## `parameters` (7 tools, 3 read-only)

Model parameters, user parameters, and native linked `.xlsx` parameter tables (first worksheet, columns `name`, `value`, `units`, optional `comment`; local drive `.xlsx`, max 16 MiB and 1,000 rows, no macros or external links).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_list_parameters` | Yes | List model and user parameters (`name`, `expression`, value, `unit`, `kind`). |
| `inventor_get_parameter` | Yes | Read one parameter by name (`expression`, value, `unit`). |
| `inventor_set_parameter` | No | Update an existing parameter's expression or value and recompute the document. |
| `inventor_create_parameter` | No | Create a new user parameter (`name`, `expression`, `unit`). |
| `inventor_list_excel_tables` | Yes | List native spreadsheet parameter tables, stable `table_id`s, parameter values, and health. |
| `inventor_link_excel_table` | No | Link a saved local `.xlsx` parameter block (`start_cell` at first parameter row) and verify native readback after recompute. |
| `inventor_reload_excel_table` | No | Reload a linked table by `table_id`, verify saved values and geometry health, and report `changed_parameters` (or `rollback_failed` / `recovery_required` on partial abort). |

## `properties` (4 tools, 3 read-only)

iProperties discovery, read/write, and mass properties.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_get_iproperty` | Yes | Get an iProperty value by property-set name and property name. |
| `inventor_set_iproperty` | No | Set an iProperty value by property-set name and property name. |
| `inventor_list_iproperty_sets` | Yes | List iProperty sets (`name`, `internal_name`, property names, optional `include_values=true`). |
| `inventor_get_mass_properties` | Yes | Read mass (g), volume (mm^3), surface area (mm^2), center of mass (mm), and bounding box. |

## `sketch` (11 tools, 0 read-only)

2D sketch creation, geometry, driving dimensions, geometric constraints, and text.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_create_sketch` | No | Create a 2D sketch on `XY`/`XZ`/`YZ` or a face/work-plane reference. |
| `inventor_project_geometry` | No | Project model edges or vertices (`edge_ids`) into the active sketch. |
| `inventor_draw_line` | No | Draw a sketch line from `(x1,y1)` to `(x2,y2)` in mm. |
| `inventor_draw_circle` | No | Draw a sketch circle from center and radius in mm. |
| `inventor_draw_rectangle` | No | Draw a two-point sketch rectangle from opposite corners in mm. |
| `inventor_draw_arc` | No | Draw a sketch arc by center, radius (mm), and start/end degrees (CCW). |
| `inventor_add_sketch_dimension` | No | Add a driving length or radius dimension to a sketch entity (`entity_id`). |
| `inventor_add_sketch_point_dimension` | No | Drive horizontal, vertical, or aligned positive distance (mm or parameter expression) between two `point_ref`s from `inventor_list_sketch_points`. |
| `inventor_add_sketch_constraint` | No | Add a geometric constraint (`coincident`, `parallel`, `perpendicular`, `horizontal`, `vertical`, `tangent`, `concentric`, `equal`, etc.). |
| `inventor_draw_text` | No | Add a fitted sketch text box at `[x,y]` mm (optional `font_size_mm`, `rotation_deg` in 90-degree increments). |
| `inventor_close_sketch` | No | Exit sketch edit mode for the active or named sketch. |

## `feature` (17 tools, 0 read-only)

Solid modeling, work geometry, recipe-based part generation, multi-solid builds, BIM connectors, and atomic batching.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_extrude` | No | Extrude a named sketch profile (`distance`, `join`/`cut`/`intersect`, direction). |
| `inventor_combine` | No | Boolean solid bodies (`base_body` + `tool_bodies`, `join`/`cut`/`intersect`, `keep_tool_bodies`). |
| `inventor_batch_execute` | No | Run up to 20 unprefixed wire commands in one Inventor transaction (single undo, rollback on error). |
| `inventor_loft` | No | Loft ordered sketch profiles with optional centerline sketch and closed/tangent options. |
| `inventor_sweep` | No | Sweep a section sketch profile along a connected sketch path (`normal_to_path` or `parallel`). |
| `inventor_revolve` | No | Revolve a named sketch profile around a sketch line or origin axis. |
| `inventor_fillet` | No | Add a constant-radius edge fillet by `edgeIds` or deterministic `edges` selector (`circular`, `radius_mm`, `center_mm`, `on_body`, `adjacent_surface_types`). |
| `inventor_chamfer` | No | Add an equal-distance chamfer over specified model `edge_ids`. |
| `inventor_create_work_plane` | No | Create a work plane (`offset`, `three_points`, `tangent`, or fixed origin + axes). |
| `inventor_create_work_point` | No | Create a fixed work point at `{x,y,z}` or `[x,y,z]` mm (optional `construction` flag). |
| `inventor_create_bim_connector` | No | Author a BIM pipe connector on a circular port edge (`body:1/edge:3` from `inventor_probe_brep`) with optional system/flow/connection metadata. |
| `inventor_create_work_axis` | No | Create a work axis (`two_points`, `edge`, `plane_intersection`, `normal_to_face_through_point`). |
| `inventor_hole` | No | Create drilled, counterbore, or countersink holes on a deterministically selected planar face with optional thread metadata. |
| `inventor_circular_pattern` | No | Circular-pattern part features around a named work axis or origin axis. |
| `inventor_rectangular_pattern` | No | Rectangular-pattern part features along one or two named axes. |
| `inventor_create_part` | No | Build a complete part from a JSON recipe in one call (parameters, sketches, extrude/hole/fillet/chamfer, material, iProperties, Save-As; `dry_run` validates only). |
| `inventor_build_solids` | No | Build multiple extruded solids (`box`, `tube`, `prism`, `extrude`) in an existing part in one undo step with pre-validation, volume checks, and resumable `next_index`. |

## `export` (12 tools, 1 read-only)

Camera control, view capture, and CAD/BIM geometry export (paths must stay inside an allowed export root).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_capture_view` | No | Capture active view to PNG (or bounded base64 with `inline=true`); supports view setup and multi-angle `shots`. |
| `inventor_set_view_state` | No | Activate/create a design view, toggle object visibility, and show/hide occurrences by selector. |
| `inventor_export_step` | No | Export active part or assembly to STEP (`.stp`/`.step`). |
| `inventor_export_stl` | No | Export active part or assembly to STL (`.stl`). |
| `inventor_export_sat` | No | Export active part or assembly to ACIS SAT (`.sat`, `acis_version=7` for Revit interop). |
| `inventor_export_bodies_sat` | No | Export solid bodies one SAT file per body across open parts with path preflight and `verify=true` readback. |
| `inventor_export_bodies_stl` | No | Export solid bodies to STL with a named solid per body (OpenFOAM/CFD): one combined ASCII file or one file per body (ASCII/binary), `units=m|mm`, `tolerance_mm`; shared edges merged, triangles outward, `verify=true` reads back and checks closed surface, volume and bbox. |
| `inventor_derive_envelope` | No | Create a derived envelope `.ipt` from a part/assembly (`derive_style`, `include_bodies`, lightweight `bounding_box` mode; the oriented box needs Inventor 2024 or newer). |
| `inventor_export_dxf` | No | Export a 2D DXF declaring explicit source (`sketch` or `flat_pattern`). |
| `inventor_view_fit` | Yes | Zoom-fit the active view to model extents without modifying the document. |
| `inventor_set_view_orientation` | No | Set camera to a standard orientation (`iso_top_right`, `front`, `top`, etc.). |
| `inventor_set_camera` | No | Position camera explicitly (`eye`, `target` in mm, `up`, `perspective`, `extents_mm`, `fit`). |

## `assembly` (9 tools, 0 read-only)

Assembly composition, constraints, iMates, bulk occurrence edits, appearances, and design views.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_create_design_view` | No | Copy an assembly design view with exact nested occurrence visibility and appearance overrides in one transaction. |
| `inventor_place_occurrence` | No | Place one `.ipt`/`.iam` component into the active assembly with initial pose and optional `grounded`. |
| `inventor_add_constraint` | No | Add `mate`, `flush`, `insert`, or `angle` constraint between named refs (always check returned `health`). |
| `inventor_create_imate` | No | Author a named iMate (`IF_*`) on the active part using a deterministic planar or cylindrical face selector. |
| `inventor_place_occurrences` | No | Batch-place up to 200 components in one undo step with pose and `lock` (`none`, `grounded`, or `workplanes`). |
| `inventor_delete_occurrences` | No | Delete selector-matched top-level occurrences and their lock planes in one undo step (`dry_run` supported). |
| `inventor_set_occurrence_state` | No | Update `visible`, `suppressed`, `grounded`, `pose`, and `lock` for selector-matched occurrences in one undo step (`dry_run` supported). |
| `inventor_set_appearance` | No | Apply RGB/opacity or library appearance overrides to selector-matched occurrences or part bodies in one undo step. |
| `inventor_reset_appearance` | No | Remove appearance overrides from occurrences or part bodies in one undo step. |

## `assembly_query` (7 tools, 7 read-only)

Numeric self-check and assembly inspection battery; all 7 survive `--read-only`.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_list_interfaces` | Yes | List named interfaces (iMates, user work features, origin geometry) on the active document or one occurrence. |
| `inventor_check_interference` | Yes | Run assembly interference analysis over occurrence names or `set_a` x `set_b` selectors sorted by volume (`max_pairs`). |
| `inventor_measure_min_distance` | Yes | Measure minimum 3D distance (mm) between two refs/occurrences or a batch with `threshold_mm` clearance checks. |
| `inventor_get_assembly_bom` | Yes | Return full occurrence tree (grounded flag, translation/rotation DOF) plus grouped BOM. |
| `inventor_list_constraints` | Yes | List every assembly constraint with `type`, `health`, `suppressed`, and both occurrence names. |
| `inventor_list_occurrences` | Yes | Selector-filtered occurrence report with chosen fields (`path`, `file`, `bbox_mm`, `transform`, `visibility`, `grounded`, `material`, `mass`, `volume`). |
| `inventor_audit_model` | Yes | Single-call read-only health audit for an assembly or part: missing/external references, sick constraints/features, free occurrences (DOF), unsaved/requires-update documents, opt-in 2D sketches, and optional mass. |

## `drawing_query` (2 tools, 2 read-only)

Read-only inspection of loaded `.idw` / native `.dwg` drawings.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_get_drawing_info` | Yes | Inspect sheets, views, title-block/symbol definitions, and annotation counts on a loaded drawing. |
| `inventor_find_view_geometry` | Yes | Inspect up to 50,000 curves in one drawing view by `model_point_mm`, `model_edge`, or `region_mm`. |

## `drawing` (20 tools, 0 read-only)

Native drawing authoring, views, sections, dimensions, balloons, notes, tables, styles, captures, and export.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_sketch_on_view` | No | Create a named drawing sketch on a view with 1-500 native lines, circles, arcs, or text entities. |
| `inventor_hide_view_edges` | No | Hide visible native curve segments in a drawing view in one undoable transaction. |
| `inventor_new_drawing` | No | Create an unsaved drawing from an explicit `.idw` or native `.dwg` template (`first_angle`/`third_angle`). |
| `inventor_add_sheet` | No | Add a named sheet (`A0`-`A4` or custom mm, landscape/portrait) with border and title block. |
| `inventor_set_title_block` | No | Update drawing title block, prompted texts, and iProperties in one undoable transaction. |
| `inventor_add_drawing_view` | No | Create a named base, projected, arbitrary, or detail view at sheet `position_mm`. |
| `inventor_add_section_view` | No | Create a named section view from a sheet-space `cut_line_mm` on `parent_view` (optional `depth_mm`). |
| `inventor_edit_drawing_view` | No | Move, scale, rotate, or edit display options on an explicitly scoped drawing view. |
| `inventor_add_drawing_dimension` | No | Create 1-100 attached horizontal, vertical, aligned, diameter, or radius dimensions atomically. |
| `inventor_add_balloon` | No | Create 1-100 leadered item/symbol balloons attached to visible occurrence geometry. |
| `inventor_export_drawing` | No | Export an explicitly scoped drawing to PDF, AutoCAD DWG, or DXF. |
| `inventor_capture_sheet` | No | Capture one drawing sheet or `region_mm` to PNG (default 1600x1100; excluded from `--read-only`). |
| `inventor_add_drawing_note` | No | Create a named general, sheet-title, or leadered drawing note at `position_mm`. |
| `inventor_add_drawing_table` | No | Create a named custom table (1-50 columns, 0-500 rows) at `position_mm`. |
| `inventor_add_drawing_symbol` | No | Place a named sketched symbol or attached centermark on a sheet/view. |
| `inventor_edit_drawing_annotation` | No | Edit 1-100 exact drawing annotations atomically in one undoable transaction. |
| `inventor_delete_drawing_items` | No | Preview (`dry_run=true`) or delete views, dimensions, balloons, notes, tables, or symbols on a sheet. |
| `inventor_edit_drawing_table` | No | Edit cells, rows, columns, or position of an unlinked custom table atomically. |
| `inventor_set_drawing_styles` | No | Update document-local drawing styles in one undoable transaction (never writes to the global style library). |
| `inventor_edit_sheet` | No | Rename, reorder, activate, resize, or delete one drawing sheet. |

## `sheet_fabrication_query` (1 tool, 1 read-only)

Read-only inspection of sheet fabrication parts.

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_sheet_fabrication_info` | Yes | Inspect `is_sheet_fabrication`, `thickness_mm`, `thickness_expression`, `bend_radius_mm`, `use_sheet_fabrication_style_thickness`, and flat-pattern state. |

## `sheet_fabrication` (7 tools, 0 read-only)

Sheet metal authoring, flat patterns, and trial unwrapping (Autodesk `SheetMetal*` APIs and templates remain unchanged).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_new_sheet_fabrication_part` | No | Create and activate a sheet fabrication part from a sheet metal template (cannot run inside `batch_execute`). |
| `inventor_sheet_fabrication_face` | No | Create a base plate face from a closed sketch profile. |
| `inventor_sheet_fabrication_flange` | No | Bend a flange up from selected boundary `edges` (optional positive finite bend radius override). |
| `inventor_sheet_fabrication_cut` | No | Cut a closed sketch profile through the sheet (optional `cut_across_bends` tracking Thickness). |
| `inventor_flat_pattern` | No | Create the flat pattern if missing and report flat extents and bend metadata. |
| `inventor_set_sheet_fabrication_thickness` | No | Override part thickness with a mm number or parameter expression (restores previous state on failure). |
| `inventor_unwrap_try` | No | Trial-unwrap faces into a flat surface body, measure extents, and roll back unless `keep=true`. |

## `ilogic` (8 tools, 4 read-only)

Inspect and run existing iLogic rules, enumerate/invoke Inventor commands, and undo (blocked inside `batch_execute`).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_ilogic_list_rules` | Yes | List internal iLogic rules stored in the target document (`name`, `is_active`, `is_codeblocks`). |
| `inventor_ilogic_get_rule` | Yes | Read the VB source text of one internal iLogic rule. |
| `inventor_ilogic_read_log` | Yes | Read the tail of the session iLogic log (`max_chars` default 65,536, max 1,048,576; `0` reads full file). |
| `inventor_ilogic_run_rule` | No | Execute an existing internal iLogic rule with flat JSON arguments (side effects are not rolled back). |
| `inventor_ilogic_run_external_rule` | No | Execute an external file-backed iLogic rule by name with flat JSON arguments. |
| `inventor_list_commands` | Yes | Enumerate live `CommandManager.ControlDefinitions` (`internal_name`, `display_name`, `type`). |
| `inventor_run_command` | No | Execute an Inventor control definition by `internal_name` (`Execute2`). |
| `inventor_undo` | No | Undo 1-20 operations on the active document (`AppUndoCmd`). |

## `ipart` (8 tools, 1 read-only)

Managed Standard iPart factories and one-way `.xlsx` catalogs (clean saved ordinary parts only; max 16 MiB, 1,000 rows, 48 configured columns, 1-50 generated members per call; no macros, custom iParts, sheet metal, or iAssemblies).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_get_ipart_info` | Yes | Inspect an open part, factory, or member, its native table rows, Excel binding, and generated-member state. |
| `inventor_create_ipart_factory` | No | Copy a clean saved ordinary part to a new local `.ipt` factory with parameter, material, description, and suppression columns. |
| `inventor_update_ipart_table` | No | Preview (`dry_run=true`) or apply complete row upserts before an Excel catalog owns the table. |
| `inventor_set_ipart_row` | No | Select, rebuild, verify, and save one factory row without modifying assembly occurrences. |
| `inventor_generate_ipart_members` | No | Preview (`dry_run=true`) or generate 1-50 named members, verifying bodies and properties and reusing unchanged files. |
| `inventor_sync_ipart_excel` | No | Preview (`dry_run=true`) or apply one-way sync from a saved `.xlsx` catalog to the managed factory table. |
| `inventor_place_ipart_member` | No | Place an already generated, verified Standard iPart member into an open assembly. |
| `inventor_change_ipart_member` | No | Switch one exact top-level assembly occurrence to another generated, verified row of the same factory. |

## `code` (6 tools, 1 read-only)

Inline C# scripting, reusable code modules, and iLogic VB source authoring (gated by `--disable-send-code` and `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1`).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_send_code` | No | Compile and execute synchronous Roslyn C# inside Inventor (`app`, nullable `doc`, optional `modules`, `usage_context`); single active-doc undo transaction. |
| `inventor_save_code_module` | No | Policy-check, dry-compile, and save a reusable C# helper module under `%LOCALAPPDATA%\Bimwright\ipt-mcp\modules\`; optional `expected_hash` (from `inventor_list_code_modules`) saves only over that version, else `MODULE_CONFLICT`. |
| `inventor_list_code_modules` | Yes | List saved C# helper modules with hash, description, dependencies, and declared signatures. |
| `inventor_delete_code_module` | No | Delete a saved helper module by name (refused while another module requires it); optional `expected_hash` deletes only that version, else `MODULE_CONFLICT`. |
| `inventor_ilogic_upsert_rule` | No | Create or replace an internal iLogic rule's VB source under the send-code gate (`run=true` executes after replacing). |
| `inventor_ilogic_run_snippet` | No | Run temporary iLogic VB source under the send-code gate, returning string output via `iProperties.Value("Custom", "MCP_RESULT")` (max 65,536 chars). |

## `toolbaker` (3 tools, 3 read-only)

Read-only ToolBaker inspection against the local server-side SQLite bake registry (see [docs/toolbaker.md](toolbaker.md)).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_list_baked_tools` | Yes | List verified, compiled, registered baked tools. |
| `inventor_list_bake_suggestions` | Yes | List active ToolBaker suggestions from recurrent workflows. |
| `inventor_create_bake_issue_draft` | Yes | Draft a GitHub issue for a ToolBaker suggestion without submitting it. |

## `toolbaker_write` (3 tools, 0 read-only)

Execute registered baked tools and manage suggestion lifecycle (excluded under `--read-only`).

| Tool | Read-only | Purpose |
|---|---:|---|
| `inventor_run_baked_tool` | No | Execute a registered baked tool by name with JSON parameters (subject to dispatch allowlist or `send_code` gates). |
| `inventor_accept_bake_suggestion` | No | Validate, compile, apply, and persist a suggestion as a registered baked tool. |
| `inventor_dismiss_bake_suggestion` | No | Dismiss or snooze an active ToolBaker suggestion. |
