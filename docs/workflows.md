# Recommended Engineering Workflows

This guide collects repeatable patterns for driving Autodesk Inventor 2022-2027 safely through `ipt-mcp`.

## 1. Session Startup and Verification Checklist

1. Run `inventor_list_available_targets` if multiple Inventor windows are open.
2. Bind and confirm the active document once before any write: `inventor_switch_target(target="pid:<n>", verify=true)`.
3. Run `inventor_health(check_updates=true)` once at session start; keep routine checks offline.
4. Before saving or ending work, inspect `inventor_get_document_state` and create a milestone backup with `inventor_save_checkpoint` when needed.
5. After verifying a finished job, call `inventor_report_task_result` once with a concise summary.

## 2. Parametric Part and Sketch Point Dimensioning

1. Create or open a part (`inventor_new_part` / `inventor_open_document`), or build a whole part in one call via `inventor_create_part` (JSON recipe) or `inventor_build_solids`.
2. Create a sketch (`inventor_create_sketch`), draw geometry (`inventor_draw_rectangle`, `inventor_draw_circle`, etc.), and close it (`inventor_close_sketch`).
3. To drive a hole location parametrically:
   - Call `inventor_list_sketch_points` for the sketch and pick the point with role `circle_center` plus `origin_ref`.
   - Call `inventor_add_sketch_point_dimension` twice (`orientation="horizontal", value="HoleX"` and `orientation="vertical", value="HoleY"`).
   - Expressions can reference existing user or linked Excel parameters. Distances must be positive (use geometric constraints for zero offsets).
4. Extrude, fillet, chamfer, pattern, or add holes (`inventor_extrude`, `inventor_fillet`, `inventor_hole`, etc.), then inspect `inventor_list_bodies`, `inventor_list_features`, and `inventor_get_mass_properties`.

## 3. Excel-Linked Parameter Tables

1. Prepare a local `.xlsx` workbook (first worksheet, vertical columns `name`, `value`, `units`, optional `comment`; recalculate and save in Excel).
2. Link it to an open part: `inventor_link_excel_table(path="C:/parts/flange.xlsx", start_cell="A6", document="flange.ipt")`.
3. Reference the linked parameter names in sketch dimensions, thickness, or pattern counts.
4. After updating and saving the workbook, run `inventor_reload_excel_table` using the `table_id` returned by `inventor_list_excel_tables`, and verify `changed_parameters` and feature health. If a failed geometry update reports `rollback_failed` / `recovery_required`, restore the last verified Excel values and reload before saving.

## 4. Standard iPart Family and Excel Catalog

Follow the strict one-way pipeline: **edit Excel -> sync table -> generate selected members -> place or switch occurrences**.

1. Start from a clean, saved ordinary solid part with independent parameters and call `inventor_create_ipart_factory` (copies to a new local `.ipt` path with configured parameter, material, description, and feature-suppression columns).
2. Either upsert rows with `inventor_update_ipart_table` (before Excel ownership) or bind and sync a saved `.xlsx` catalog with `inventor_sync_ipart_excel` (`dry_run=true` first, then `dry_run=false`).
3. Generate 1-50 named members with `inventor_generate_ipart_members` (`dry_run=true` preview, then `dry_run=false`). Native bodies and properties are read back and verified automatically.
4. Place verified members in an assembly with `inventor_place_ipart_member` or switch a top-level occurrence with `inventor_change_ipart_member`. Keep the factory, its adjacent `.ipart-mcp.json` checkpoint, workbook, and generated member folder together.

## 5. Assembly Composition and Numeric Self-Checks

1. Place components with `inventor_place_occurrence` or batch-place up to 200 items in one undo step with `inventor_place_occurrences` (supporting `lock="workplanes"` for persistent hidden flush planes).
2. Author deterministic part interfaces (`inventor_create_imate`) and mate components (`inventor_add_constraint`); always check `health == "up_to_date"`.
3. Run the read-only verification battery:
   - `inventor_get_assembly_bom` (occurrence tree, grounded flags, translation/rotation DOF).
   - `inventor_list_constraints` (relationship graph and health).
   - `inventor_check_interference` (pairwise or `set_a` x `set_b` selector interference check).
   - `inventor_measure_min_distance` (single or batch clearance checks with `threshold_mm`).
4. Apply visual styling or design views (`inventor_set_appearance`, `inventor_create_design_view`), orient the camera (`inventor_view_fit`, `inventor_set_view_orientation`, `inventor_set_camera`), and capture review images (`inventor_capture_view`).

## 6. Native Drawing Automation

1. Create a drawing from an explicit `.idw` or native `.dwg` template (`inventor_new_drawing`) and fill prompted title-block fields (`inventor_set_title_block`).
2. Add base, projected, detail, and section views (`inventor_add_drawing_view`, `inventor_add_section_view`), then inspect projected geometry via `inventor_find_view_geometry`.
3. Attach native dimensions, balloons, notes, symbols, and custom tables (`inventor_add_drawing_dimension`, `inventor_add_balloon`, `inventor_add_drawing_note`, `inventor_add_drawing_table`), adjusting document-local styles with `inventor_set_drawing_styles`.
4. Visually review sheets with `inventor_capture_sheet` and export deliverables with `inventor_export_drawing` (PDF, DWG, DXF). See [docs/testing/drawing-phase1.md](testing/drawing-phase1.md), [drawing-phase2.md](testing/drawing-phase2.md), and [drawing-phase3.md](testing/drawing-phase3.md).

## 7. Sheet Fabrication and Flat Pattern

1. Create a sheet fabrication part (`inventor_new_sheet_fabrication_part`), set thickness (`inventor_set_sheet_fabrication_thickness`), and create a base face (`inventor_sheet_fabrication_face`).
2. Add flanges (`inventor_sheet_fabrication_flange`) and cutouts (`inventor_sheet_fabrication_cut`), inspect state (`inventor_sheet_fabrication_info`), and test manufacturability (`inventor_unwrap_try`).
3. Create and inspect the flat pattern (`inventor_flat_pattern`) and export DXF (`inventor_export_dxf` with `source="flat_pattern"`).

## 8. Smoke Checklist

For full manual smoke verification against a live Inventor instance, follow [docs/testing/manual-smoke.md](testing/manual-smoke.md). For benchmark scope and live records, see [docs/benchmarks/README.md](benchmarks/README.md).
