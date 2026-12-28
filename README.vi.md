<!-- mcp-name: io.github.bimwright/ipt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/ipt-mcp.png" alt="ipt-mcp" width="160" />
</p>

<h1 align="center">ipt-mcp</h1>

<p align="center">
  Cổng Model Context Protocol (MCP) cục bộ cho Autodesk Inventor 2022-2027.
</p>

<p align="center">
  <a href="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#phien-ban-ho-tro"><img src="https://img.shields.io/badge/Inventor-2022--2027-F5A300" alt="Inventor 2022-2027" /></a>
  <a href="#cong-cu"><img src="https://img.shields.io/badge/MCP-155%20tools-6C47FF" alt="MCP 155 tools" /></a>
  <a href="https://github.com/bimwright/ipt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/ipt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | Tiếng Việt | <a href="README.zh-CN.md">简体中文</a> | <a href="README.ja.md">日本語</a>
</p>

## Tổng quan

`ipt-mcp` kết nối các AI client hỗ trợ MCP (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw và các stdio MCP client khác) trực tiếp tới phiên Autodesk Inventor 2022-2027 cục bộ qua .NET API gốc. Mô hình hóa chi tiết tham số (part), lắp ráp và kiểm tra cụm (assembly), tự động hóa bản vẽ gốc (drawing), liên kết bảng Excel, Standard iPart, kim loại tấm, iLogic và chạy script C# ngay trên máy mà không qua máy chủ đám mây.

| Hạng mục | Chi tiết |
|---|---|
| Ứng dụng chủ | Autodesk Inventor 2022-2027 (Windows) |
| Kiến trúc | MCP stdio server .NET 10 + add-in theo từng năm trong tiến trình Inventor (điều phối STA) |
| Kênh truyền cục bộ | Loopback TCP (2022-2024) và Named Pipe (2025-2027), xác thực bằng token phiên |
| Bề mặt công cụ | 155 công cụ có kiểu rõ ràng trên 19 nhóm (149 khi bật `--disable-send-code`), kèm C# và ToolBaker |
| Kiểm soát an toàn | Chế độ `--read-only` (41 công cụ chỉ đọc), ghim PID/tài liệu, giới hạn đầu ra, checkpoint |
| Giao thức MCP | MCP stdio (Tools, Prompts, chú thích quyền rõ ràng, giới hạn dung lượng phản hồi) |
| Giấy phép | Apache-2.0 |

## Khả năng chính

| Nhóm chức năng | Những gì có thể làm |
|---|---|
| Chi tiết tham số và sketch | Tạo sketch 2D, đường, tròn, cung, chữ nhật, chữ, ràng buộc và kích thước điểm sketch; extrude, revolve, loft, sweep, fillet, chamfer, hole, pattern, combine hoặc dựng trọn chi tiết từ công thức JSON (`inventor_create_part`, `inventor_build_solids`). |
| Tham số, iProperties, Excel, iPart | Đọc/sửa tham số mô hình và người dùng, liên kết và tải lại bảng `.xlsx`, đọc iProperties và đặc tính khối lượng, quản lý Standard iPart factory và danh mục Excel. |
| Cụm lắp ráp và kiểm chứng | Đặt một hoặc hàng loạt chi tiết, tạo iMate, gắn ràng buộc, tạo design view và ngoại quan; kiểm tra BOM, bậc tự do (DOF), sức khỏe ràng buộc, va chạm và khoảng cách tối thiểu. |
| Bản vẽ kỹ thuật gốc | Tạo bản vẽ `.idw`/`.dwg`, hình chiếu chính/chiếu/cắt/trích, kích thước gắn kết, balloon, ghi chú, ký hiệu, bảng tùy chỉnh, sketch trên hình chiếu, style cục bộ, chụp PNG và xuất PDF/DWG/DXF. |
| Kim loại tấm và iLogic | Tạo chi tiết kim loại tấm, mặt nền, bẻ mép (flange), cắt lỗ, ghi đè bề dày, trải thử và flat pattern; xem và chạy quy tắc iLogic nội bộ/bên ngoài, lệnh UI và undo. |
| Xuất dữ liệu và kiểm tra trực quan | Điều khiển camera và trạng thái hiển thị, chụp nhiều góc PNG, tạo envelope nhẹ, xuất STEP, STL (cả tài liệu, hoặc solid có tên theo từng body cho CFD như OpenFOAM), ACIS SAT (liên thông Revit) và DXF. |
| Script C#, ToolBaker, giao diện chủ | Chạy Roslyn C# đồng bộ (`inventor_send_code`) cùng module mã tái sử dụng, đóng gói quy trình lặp bằng ToolBaker, theo dõi thẻ thông báo WPF, lịch sử lệnh và báo cáo tác vụ đã lưu. |

## Minh họa thực tế

[![Bản vẽ lắp ráp Inventor gốc tạo bằng ipt-mcp: hình chiếu lắp, phân rã, mặt cắt, chi tiết phóng đại, kích thước, bảng kê và khung tên BIMwright](.github/assets/showcase/inventor-assembly-drawing.png)](.github/assets/showcase/inventor-assembly-drawing.png)

*Bản vẽ lắp ráp cơ khí gốc trên Autodesk Inventor 2027 (15 hình chiếu, 111 kích thước gốc, 21 nhãn chi tiết, 2 bảng kê, khung tên tùy chỉnh) được tạo và tinh chỉnh qua quy trình `ipt-mcp` có kỹ sư duyệt. Nhấn vào ảnh để xem độ phân giải gốc (`4096 x 2893`).*

Hồ sơ benchmark và phạm vi kiểm chứng: [docs/benchmarks/README.md](docs/benchmarks/README.md) ([bản ghi thực tế v0.2.1 trên Inventor 2027](docs/benchmarks/v0.2.1-inventor-2027.md)).

Ví dụ prompt có thể chạy ngay:

- "Kiểm tra BOM của cụm lắp ráp đang mở, liệt kê ràng buộc lỗi, kiểm tra va chạm và tóm tắt các khe hở nhỏ hơn 5 mm."
- "Tạo chi tiết giá đỡ tham số (đơn vị mm) với 4 lỗ bu-lông gắn tham số người dùng, sau đó báo cáo khối lượng."
- "Liên kết bảng `C:/parts/flange.xlsx` bắt đầu từ `A6` vào chi tiết đang mở, xác minh tham số đọc lại và chụp ảnh isometric."
- "Kiểm tra các tờ và hình chiếu trong bản vẽ đang mở, đồng bộ style kích thước cục bộ và chụp tờ 1 ra PNG."

## Cài đặt nhanh

### Cách 1: Cài đặt nhờ AI agent

Dán prompt sau vào AI agent có quyền mở terminal cục bộ (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, ...):

```text
Check the current version of Inventor in this PC and install the BIMwright ipt-mcp latest release for me
```

### Cách 2: Cài đặt thủ công (Windows Setup hoặc PowerShell ZIP)

**Windows Setup (.exe, từ v2.6.1):** tải `IptMcp.Setup-<tag>-win-x64.exe` từ [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest), đóng Inventor, chạy file, rồi chọn phiên bản Inventor và các ứng dụng AI cần kết nối. Không cần quyền quản trị. File chưa có chữ ký số, nên hãy đối chiếu với file `.sha256` nếu Windows hỏi lại trước khi chạy. Muốn gỡ, vào **Windows Settings -> Apps -> Installed apps -> ipt-mcp**.

**PowerShell Setup ZIP:**

1. **Tải bản phát hành mới nhất:** mở [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest), tải `IptMcp.Setup-<tag>-win-x64.zip` (kèm `.zip.sha256` để đối chiếu) và giải nén vào một thư mục.
2. **Chạy trình cài đặt:** đóng Inventor, mở PowerShell trong thư mục vừa giải nén, xem trước với `-WhatIf` rồi cài đặt:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

3. **Hoặc biên dịch từ mã nguồn:** clone kho mã, build server (không cần cài Inventor) hoặc đóng gói bộ add-in (cũng không cần cài Inventor; `-Years` giới hạn các năm Inventor) rồi chạy `install.ps1`:

```powershell
git clone https://github.com/bimwright/ipt-mcp.git
cd ipt-mcp
dotnet build src/server -c Release
pwsh -NoProfile -File .\scripts\package-client-setup.ps1 -Years 2026
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

**Kiểm tra kết nối:** trỏ AI client tới `%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe`, khởi động lại client, mở một tệp trong Inventor và yêu cầu agent chạy `inventor_get_document_info`.

**Agent không tìm thấy Inventor?** Inventor chặn add-in mới cho tới khi bạn cho phép, và có thể không báo gì. Trong Inventor, mở **Tools > Add-Ins**, chọn **Bimwright Inventor MCP &lt;năm&gt;**, bỏ chọn **Block**, chọn **Loaded/Unloaded** và **Load Automatically**, nhấn **OK**, rồi khởi động lại Inventor.

Hướng dẫn cài đặt đầy đủ (kiểm tra checksum, nâng cấp, gỡ cài đặt, build từ nguồn, cấu hình từng client): [docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md).

## Kiến trúc

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP qua stdio
  v
Bimwright.Ipt.Server (cổng console .NET 10; không phụ thuộc Inventor SDK)
  |  Loopback TCP (2022-2024) hoặc Named Pipe (2025-2027) + token phiên
  v
Bimwright.Ipt.Plugin.InvNN (ApplicationAddInServer theo năm trong Inventor.exe)
  |  InventorStaDispatcher (điều phối luồng STA bằng WinForms ẩn)
  v
Autodesk Inventor .NET API (2022-2027)
```

- Hai tiến trình Windows cục bộ: MCP server build và chạy unit test không cần cài Inventor; add-in theo từng năm biên dịch từ cùng mã nguồn `src/shared/**` với `Autodesk.Inventor.Interop.dll` thật.
- An toàn luồng STA: do Inventor không có `ExternalEvent` như Revit, mọi lệnh đều chuyển lên luồng STA chính qua `InventorStaDispatcher`, còn thẻ toast WPF chạy trên luồng UI STA riêng.
- Thiết kế đầy đủ, cơ chế phát hiện phiên và giao thức truyền tải: [ARCHITECTURE.md](ARCHITECTURE.md).

## Phiên bản hỗ trợ

| Phiên bản | Target Framework | Kênh truyền | Trạng thái xác minh |
|---|---|---|---|
| 2022-2023 | `net48` | Loopback TCP | Đã xác minh biên dịch với bộ tham chiếu Autodesk Inventor API (chưa kiểm chứng trực tiếp) |
| 2024 | `net48` | Loopback TCP | Đã xác minh trực tiếp (shell theo năm biên dịch từ mã nguồn dùng chung) |
| 2025-2026 | `net8.0-windows7.0` | Named Pipe | Đã xác minh trực tiếp (tránh cảnh báo tường lửa loopback trên Windows mới) |
| 2027 | `net10.0-windows7.0` | Named Pipe | Đã xác minh trực tiếp (mục tiêu .NET 10 gốc, `UseInventorAssemblyContext`) |

Gói phát hành đóng gói sẵn add-in cho đủ 6 năm (`2022-2027`, liệt kê trong `manifest.json`); xác minh trực tiếp áp dụng cho Inventor `2024-2027`, còn `2022-2023` chỉ mới xác minh biên dịch. Luôn dùng năm lịch 4 chữ số (`2022-2027`), không dùng mã phiên bản cũ.

## Công cụ

| Nhóm công cụ | Mặc định | Chỉ đọc | Tổng | Ví dụ |
|---|---:|---:|---:|---|
| `meta` | Có | 3 | 6 | `inventor_list_available_targets`, `inventor_get_current_target`, `inventor_switch_target`, `inventor_get_workflow`, `inventor_save_skill` |
| `query` | Có | 12 | 12 | `inventor_health`, `inventor_get_document_state`, `inventor_list_bodies`, `inventor_probe_brep` |
| `document` | Có | 0 | 12 | `inventor_new_part`, `inventor_open_document`, `inventor_save_document`, `inventor_save_checkpoint` |
| `parameters` | Có | 3 | 7 | `inventor_list_parameters`, `inventor_set_parameter`, `inventor_link_excel_table`, `inventor_reload_excel_table` |
| `properties` | Có | 3 | 4 | `inventor_get_iproperty`, `inventor_set_iproperty`, `inventor_list_iproperty_sets`, `inventor_get_mass_properties` |
| `sketch` | Có | 0 | 11 | `inventor_create_sketch`, `inventor_draw_rectangle`, `inventor_add_sketch_point_dimension`, `inventor_close_sketch` |
| `feature` | Có | 0 | 17 | `inventor_extrude`, `inventor_fillet`, `inventor_hole`, `inventor_create_part`, `inventor_build_solids`, `inventor_batch_execute` |
| `export` | Có | 1 | 12 | `inventor_capture_view`, `inventor_export_step`, `inventor_export_sat`, `inventor_export_dxf`, `inventor_view_fit` |
| `assembly` | Có | 0 | 9 | `inventor_place_occurrence`, `inventor_place_occurrences`, `inventor_add_constraint`, `inventor_create_design_view` |
| `assembly_query` | Có | 7 | 7 | `inventor_audit_model`, `inventor_get_assembly_bom`, `inventor_list_constraints`, `inventor_check_interference`, `inventor_measure_min_distance` |
| `drawing_query` | Có | 2 | 2 | `inventor_get_drawing_info`, `inventor_find_view_geometry` |
| `drawing` | Có | 0 | 20 | `inventor_new_drawing`, `inventor_add_drawing_view`, `inventor_add_section_view`, `inventor_add_drawing_dimension`, `inventor_export_drawing` |
| `sheet_fabrication_query` | Có | 1 | 1 | `inventor_sheet_fabrication_info` |
| `sheet_fabrication` | Có | 0 | 7 | `inventor_new_sheet_fabrication_part`, `inventor_sheet_fabrication_flange`, `inventor_flat_pattern`, `inventor_unwrap_try` |
| `ilogic` | Có | 4 | 8 | `inventor_ilogic_list_rules`, `inventor_ilogic_run_rule`, `inventor_list_commands`, `inventor_undo` |
| `ipart` | Có | 1 | 8 | `inventor_get_ipart_info`, `inventor_create_ipart_factory`, `inventor_sync_ipart_excel`, `inventor_generate_ipart_members` |
| `code` | Có | 1 | 6 | `inventor_send_code`, `inventor_save_code_module`, `inventor_list_code_modules`, `inventor_ilogic_upsert_rule` |
| `toolbaker` | Có | 3 | 3 | `inventor_list_baked_tools`, `inventor_list_bake_suggestions`, `inventor_create_bake_issue_draft` |
| `toolbaker_write` | Có | 0 | 3 | `inventor_run_baked_tool`, `inventor_accept_bake_suggestion`, `inventor_dismiss_bake_suggestion` |

Khởi động mặc định (`--toolsets all`) mở **155 công cụ** (**149** khi bật `--disable-send-code`; **41** khi bật `--read-only`). Dùng `--toolsets <csv>` để thu hẹp phạm vi.
Danh mục đầy đủ 155 công cụ: [docs/tools.md](docs/tools.md). Benchmark: [docs/benchmarks/README.md](docs/benchmarks/README.md).

## An toàn và phân quyền

- Kênh truyền loopback cục bộ xác thực bằng token phiên ngẫu nhiên (không bao giờ trả ra qua công cụ meta).
- Bắt buộc xác nhận PID và tài liệu đang mở trước khi ghi (`inventor_switch_target(target="pid:<n>", verify=true)`).
- `--read-only` loại bỏ toàn bộ công cụ ghi và thực thi mã ngay lúc đăng ký, chỉ giữ lại 41 công cụ chỉ đọc.
- `inventor_send_code` và ghi mã nguồn iLogic bị chặn bởi `--disable-send-code` hoặc công tắc máy chủ `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1`.
- Không phê duyệt wildcard rộng `mcp__ipt-mcp__*`; hãy dùng danh sách cho phép 41 công cụ chỉ đọc đã kiểm chứng trong [docs/safety.md](docs/safety.md).
- Chính sách bảo mật, auto mode, ToolBaker, giới hạn đầu ra và ghi nhật ký tùy chọn: [docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md) | [docs/toolbaker.md](docs/toolbaker.md).

## Tài liệu

| Tài liệu | Nội dung |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Mô hình tiến trình, điều phối STA, phát hiện phiên, Roslyn, giao thức |
| [AGENTS.md](AGENTS.md) | Hướng dẫn cài đặt, kiểm tra bản cập nhật và vận hành cho AI agent |
| [docs/install.md](docs/install.md) | Setup ZIP, kiểm tra checksum, nâng cấp, gỡ cài đặt, build từ nguồn |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Cấu hình cho Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw |
| [docs/tools.md](docs/tools.md) | Danh mục đầy đủ 155 công cụ MCP, nhắm mục tiêu tài liệu, bộ chọn, hộp thoại |
| [docs/configuration.md](docs/configuration.md) | Cờ CLI, biến môi trường, giới hạn đầu ra, tệp spill, nhật ký gọi lệnh |
| [docs/safety.md](docs/safety.md) | Ghim phiên, danh sách 41 công cụ chỉ đọc, quyền, chính sách C#/iLogic, health |
| [PRIVACY.md](PRIVACY.md) | Không telemetry, cách tắt kiểm tra cập nhật GitHub, dữ liệu lưu cục bộ, ranh giới AI client |
| [docs/host-ui.md](docs/host-ui.md) | Thẻ toast WPF thông minh, báo cáo tác vụ, nút ribbon, lịch sử lệnh |
| [docs/workflows.md](docs/workflows.md) | Quy trình part, bảng Excel, iPart, assembly, drawing, kim loại tấm, smoke checklist |
| [docs/toolbaker.md](docs/toolbaker.md) | Vòng đời ToolBaker, chính sách điều phối và code module |
| [docs/benchmarks/README.md](docs/benchmarks/README.md) | Hồ sơ benchmark thực tế công khai và phạm vi kiểm chứng |
| [CHANGELOG.md](CHANGELOG.md) | Lịch sử phiên bản và ghi chú phát hành |

Sự cố hoặc góp ý: <https://bimwright.dev/feedback>

## Hệ sinh thái bimwright

| Kho mã nguồn | Phạm vi | Giấy phép |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Cổng MCP cho Autodesk Revit 2022-2027 | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Cổng MCP cho Autodesk AutoCAD 2022-2027 | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Cổng MCP cho Autodesk Navisworks Manage 2022-2027 | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Cổng MCP cho Autodesk Inventor 2022-2027 (kho mã nguồn này) | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | Cơ sở tri thức BIM song ngữ (ISO 19650 và quy định BIM Việt Nam) | CC-BY-SA 4.0 |

## Giấy phép

[Apache License 2.0](LICENSE). Autodesk và Inventor là nhãn hiệu đã đăng ký của Autodesk, Inc.; bimwright là dự án mã nguồn mở độc lập, không liên kết, tài trợ hay xác nhận bởi Autodesk, Inc.
