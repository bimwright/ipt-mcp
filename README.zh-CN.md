<!-- mcp-name: io.github.bimwright/ipt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/ipt-mcp.png" alt="ipt-mcp" width="160" />
</p>

<h1 align="center">ipt-mcp</h1>

<p align="center">
  面向 Autodesk Inventor 2022-2027 的本地 Model Context Protocol (MCP) 网关。
</p>

<p align="center">
  <a href="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#支持的版本"><img src="https://img.shields.io/badge/Inventor-2022--2027-F5A300" alt="Inventor 2022-2027" /></a>
  <a href="#工具"><img src="https://img.shields.io/badge/MCP-155%20tools-6C47FF" alt="MCP 155 tools" /></a>
  <a href="https://github.com/bimwright/ipt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/ipt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | <a href="README.vi.md">Tiếng Việt</a> | 简体中文 | <a href="README.ja.md">日本語</a>
</p>

## 概览

`ipt-mcp` 通过原生 .NET API 将支持 MCP 的 AI 客户端（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 及其他 stdio MCP 客户端）直接连接到本地 Autodesk Inventor 2022-2027 会话。可在本地完成参数化零件建模、装配体构建与校验、原生工程图自动化、Excel 参数联动、标准 iPart、钣金、iLogic 及 C# 脚本执行，无需云端中转。

| 项目 | 说明 |
|---|---|
| 宿主应用 | Autodesk Inventor 2022-2027 (Windows) |
| 架构 | .NET 10 MCP stdio 服务器 + 按年份编译的进程内 Inventor 插件（STA 线程调度） |
| 本地传输 | Loopback TCP (2022-2024) 与 Named Pipe (2025-2027)，会话令牌认证 |
| 工具范围 | 19 个工具集共 155 个类型化工具（`--disable-send-code` 下 149 个），含 C# 脚本与 ToolBaker |
| 安全控制 | `--read-only` 模式（41 个只读工具）、显式 PID 与文档锁定、输出预算与检查点 |
| MCP 协议 | MCP stdio（Tools、Prompts、显式权限注解、响应体积预算） |
| 许可证 | Apache-2.0 |

## 核心能力

| 领域 | 可执行的操作 |
|---|---|
| 参数化零件与草图 | 创建草图、直线、圆、圆弧、矩形、文字、几何约束与草图点尺寸；支持拉伸、旋转、放样、扫掠、圆角、倒角、孔、阵列、布尔运算及 JSON 配方建件（`inventor_create_part`、`inventor_build_solids`）。 |
| 参数、iProperties、Excel、iPart | 读写模型和用户参数，链接并重载 `.xlsx` 参数表，读取 iProperties 与质量属性，管理标准 iPart 工厂与 Excel 目录。 |
| 装配体与数值校验 | 单个或批量放置零部件、创建 iMate、添加约束、配置设计视图与外观；检查 BOM、自由度（DOF）、约束健康度、干涉与最小间隙距离。 |
| 原生工程图 | 创建 `.idw`/`.dwg` 图纸、基本/投影/剖视/局部放大视图、关联尺寸、序号球、注释、符号、自定义表格、视图草图、本地样式、PNG 截图与 PDF/DWG/DXF 导出。 |
| 钣金与 iLogic | 创建钣金零件、平板、凸缘、剪切、厚度覆写、试展开与展开模式；查看并运行内部/外部 iLogic 规则、Inventor 命令与撤销。 |
| 导出与视觉检查 | 控制相机与视图状态、多角度 PNG 截图、派生轻量化包络体，导出 STEP、STL（整个文档，或按实体命名的 solid，供 OpenFOAM 等 CFD 使用）、ACIS SAT（Revit 互通）和 DXF。 |
| C# 脚本、ToolBaker 与宿主 UI | 运行同步 Roslyn C#（`inventor_send_code`）与可复用代码模块，通过 ToolBaker 固化高频流程，并监控 WPF 活动卡片、命令历史与任务报告。 |

## 实例展示

[![使用 ipt-mcp 生成的原生 Inventor 工程图：装配图、爆炸视图、剖视图、局部放大、尺寸标注、明细表和 BIMwright 标题栏](.github/assets/showcase/inventor-assembly-drawing.png)](.github/assets/showcase/inventor-assembly-drawing.png)

*基于 Autodesk Inventor 2027 通过 `ipt-mcp` 工作流并经人工复核生成的原生机械装配与安装工程图（15 个视图、111 个原生尺寸、21 个零件序号、2 张明细表、自定义标题栏）。点击查看原图（`4096 x 2893`）。*

基准测试记录与验证范围：[docs/benchmarks/README.md](docs/benchmarks/README.md)（[v0.2.1 Inventor 2027 实测记录](docs/benchmarks/v0.2.1-inventor-2027.md)）。

可立即尝试的示例提示词：

- "检查当前装配体的 BOM，列出异常约束，执行干涉分析，并汇总小于 5 mm 的间隙。"
- "创建一个以 mm 为单位的参数化安装支架零件，通过用户参数驱动 4 孔螺栓阵列，并汇报质量属性。"
- "将 `C:/parts/flange.xlsx`（从 `A6` 开始）链接到当前零件，验证参数回读并截取等轴测预览图。"
- "检查当前工程图的图纸与视图，在文档本地统一标注样式，并将第 1 张图纸导出为 PNG。"

## 快速开始

### 方式 1：AI Agent 自动安装

将以下提示词粘贴到具备本地终端权限的 AI Agent（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 等）：

```text
Check the current version of Inventor in this PC and install the BIMwright ipt-mcp latest release for me
```

### 方式 2：手动安装（Windows 安装程序或 PowerShell ZIP）

**Windows 安装程序（.exe，自 v2.6.1 起）：** 从 [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest) 下载 `IptMcp.Setup-<tag>-win-x64.exe`，关闭 Inventor 后运行，然后选择 Inventor 版本和要连接的 AI 应用。无需管理员权限。该文件尚未进行代码签名，如果 Windows 在运行前提示确认，请先与 `.sha256` 文件核对。如需卸载，请打开 **Windows 设置 -> 应用 -> 安装的应用 -> ipt-mcp**。

**PowerShell Setup ZIP：**

1. **下载最新版本：** 打开 [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest)，下载 `IptMcp.Setup-<tag>-win-x64.zip`（及 `.zip.sha256` 校验文件）并解压到文件夹。
2. **运行安装脚本：** 关闭 Inventor，在解压目录打开 PowerShell，先用 `-WhatIf` 预览再执行安装：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

3. **或从源码构建安装：** 克隆仓库，构建服务器（无需安装 Inventor）或打包插件（同样无需安装 Inventor；用 `-Years` 限定 Inventor 年份）并运行 `install.ps1`：

```powershell
git clone https://github.com/bimwright/ipt-mcp.git
cd ipt-mcp
dotnet build src/server -c Release
pwsh -NoProfile -File .\scripts\package-client-setup.ps1 -Years 2026
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

**验证：** 在 AI 客户端中配置 `%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe`，重启客户端，在 Inventor 中打开文件并让 Agent 运行 `inventor_get_document_info`。

**Agent 找不到 Inventor？** 在您允许之前，Inventor 会阻止新插件，并且可能不显示提示。在 Inventor 中打开 **Tools > Add-Ins**，选择 **Bimwright Inventor MCP &lt;年份&gt;**，取消勾选 **Block**，勾选 **Loaded/Unloaded** 和 **Load Automatically**，点击 **OK**，然后重启 Inventor。

完整安装说明（校验和、升级、卸载、源码构建、各客户端配置）：[docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)。

## 架构

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP over stdio
  v
Bimwright.Ipt.Server (.NET 10 控制台网关；无 Inventor SDK 依赖)
  |  Loopback TCP (2022-2024) 或 Named Pipe (2025-2027) + 会话令牌
  v
Bimwright.Ipt.Plugin.InvNN (Inventor.exe 进程内按年份加载的插件)
  |  InventorStaDispatcher (隐藏 WinForms 窗口 STA 主线程调度)
  v
Autodesk Inventor .NET API (2022-2027)
```

- 两个本地 Windows 进程：MCP 服务器无需安装 Inventor 即可构建和测试；各年份插件共享 `src/shared/**` 源码并针对真实 `Autodesk.Inventor.Interop.dll` 编译。
- STA 线程安全：Inventor 没有类似 Revit 的 `ExternalEvent`，所有命令经由 `InventorStaDispatcher` 调度到主 STA 线程，WPF 通知卡片运行在独立 STA UI 线程。
- 完整架构、实例发现与线协议说明：[ARCHITECTURE.md](ARCHITECTURE.md)。

## 支持的版本

| 版本 | 目标框架 | 传输方式 | 验证状态 |
|---|---|---|---|
| 2022-2023 | `net48` | Loopback TCP | 已基于 Autodesk Inventor API 参考程序集完成编译验证（未进行实机验证） |
| 2024 | `net48` | Loopback TCP | 已完成实机验证（由共享源码编译的各年份外壳） |
| 2025-2026 | `net8.0-windows7.0` | Named Pipe | 已完成实机验证（避免现代 Windows 的回环防火墙提示） |
| 2027 | `net10.0-windows7.0` | Named Pipe | 已完成实机验证（原生 .NET 10 目标，`UseInventorAssemblyContext`） |

官方安装包预打包全部 6 个年份插件（`2022-2027`，清单见 `manifest.json`）；实机验证覆盖 Inventor `2024-2027`，`2022-2023` 仅完成编译验证。所有配置均使用 4 位公历年份（`2022-2027`），不要使用旧版代号。

## 工具

| 工具集 | 默认启用 | 只读数 | 总数 | 示例 |
|---|---:|---:|---:|---|
| `meta` | 是 | 3 | 6 | `inventor_list_available_targets`, `inventor_get_current_target`, `inventor_switch_target`, `inventor_get_workflow`, `inventor_save_skill` |
| `query` | 是 | 12 | 12 | `inventor_health`, `inventor_get_document_state`, `inventor_list_bodies`, `inventor_probe_brep` |
| `document` | 是 | 0 | 12 | `inventor_new_part`, `inventor_open_document`, `inventor_save_document`, `inventor_save_checkpoint` |
| `parameters` | 是 | 3 | 7 | `inventor_list_parameters`, `inventor_set_parameter`, `inventor_link_excel_table`, `inventor_reload_excel_table` |
| `properties` | 是 | 3 | 4 | `inventor_get_iproperty`, `inventor_set_iproperty`, `inventor_list_iproperty_sets`, `inventor_get_mass_properties` |
| `sketch` | 是 | 0 | 11 | `inventor_create_sketch`, `inventor_draw_rectangle`, `inventor_add_sketch_point_dimension`, `inventor_close_sketch` |
| `feature` | 是 | 0 | 17 | `inventor_extrude`, `inventor_fillet`, `inventor_hole`, `inventor_create_part`, `inventor_build_solids`, `inventor_batch_execute` |
| `export` | 是 | 1 | 12 | `inventor_capture_view`, `inventor_export_step`, `inventor_export_sat`, `inventor_export_dxf`, `inventor_view_fit` |
| `assembly` | 是 | 0 | 9 | `inventor_place_occurrence`, `inventor_place_occurrences`, `inventor_add_constraint`, `inventor_create_design_view` |
| `assembly_query` | 是 | 7 | 7 | `inventor_audit_model`, `inventor_get_assembly_bom`, `inventor_list_constraints`, `inventor_check_interference`, `inventor_measure_min_distance` |
| `drawing_query` | 是 | 2 | 2 | `inventor_get_drawing_info`, `inventor_find_view_geometry` |
| `drawing` | 是 | 0 | 20 | `inventor_new_drawing`, `inventor_add_drawing_view`, `inventor_add_section_view`, `inventor_add_drawing_dimension`, `inventor_export_drawing` |
| `sheet_fabrication_query` | 是 | 1 | 1 | `inventor_sheet_fabrication_info` |
| `sheet_fabrication` | 是 | 0 | 7 | `inventor_new_sheet_fabrication_part`, `inventor_sheet_fabrication_flange`, `inventor_flat_pattern`, `inventor_unwrap_try` |
| `ilogic` | 是 | 4 | 8 | `inventor_ilogic_list_rules`, `inventor_ilogic_run_rule`, `inventor_list_commands`, `inventor_undo` |
| `ipart` | 是 | 1 | 8 | `inventor_get_ipart_info`, `inventor_create_ipart_factory`, `inventor_sync_ipart_excel`, `inventor_generate_ipart_members` |
| `code` | 是 | 1 | 6 | `inventor_send_code`, `inventor_save_code_module`, `inventor_list_code_modules`, `inventor_ilogic_upsert_rule` |
| `toolbaker` | 是 | 3 | 3 | `inventor_list_baked_tools`, `inventor_list_bake_suggestions`, `inventor_create_bake_issue_draft` |
| `toolbaker_write` | 是 | 0 | 3 | `inventor_run_baked_tool`, `inventor_accept_bake_suggestion`, `inventor_dismiss_bake_suggestion` |

默认启动（`--toolsets all`）暴露 **155 个工具**（`--disable-send-code` 下 **149 个**；`--read-only` 下 **41 个**）。可使用 `--toolsets <csv>` 按需裁剪。
完整 155 工具目录：[docs/tools.md](docs/tools.md)。基准测试：[docs/benchmarks/README.md](docs/benchmarks/README.md)。

## 安全与权限

- 仅限本地回环通信，使用每会话随机令牌认证（MCP meta 工具永不返回令牌）。
- 写入前必须显式确认 PID 与当前活动文档（`inventor_switch_target(target="pid:<n>", verify=true)`）。
- `--read-only` 在注册阶段即移除所有写入和代码执行工具，仅保留 41 个只读工具。
- `inventor_send_code` 与 iLogic 源码编写受 `--disable-send-code` 及宿主开关 `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1` 控制。
- 切勿批准宽泛的 `mcp__ipt-mcp__*` 通配符；请使用 [docs/safety.md](docs/safety.md) 中经过测试验证的 41 工具只读白名单。
- 详细安全策略、自动模式、ToolBaker、响应预算与可选日志：[docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md) | [docs/toolbaker.md](docs/toolbaker.md)。

## 文档

| 文档 | 主题 |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | 进程模型、STA 调度、实例发现、Roslyn 脚本与线协议 |
| [AGENTS.md](AGENTS.md) | AI Agent 安装、更新验证与运行规则 |
| [docs/install.md](docs/install.md) | Setup ZIP、校验和、升级、卸载与源码构建 |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 配置 |
| [docs/tools.md](docs/tools.md) | 全部 155 个 MCP 工具目录、文档定位、选择器与对话框策略 |
| [docs/configuration.md](docs/configuration.md) | CLI 参数、环境变量、输出预算、溢出文件与调用日志 |
| [docs/safety.md](docs/safety.md) | 目标锁定、41 工具只读白名单、权限、C#/iLogic 策略与健康检查 |
| [PRIVACY.md](PRIVACY.md) | 无遥测说明、关闭 GitHub 更新检查、本地数据清单与 AI 客户端边界 |
| [docs/host-ui.md](docs/host-ui.md) | 智能 WPF 活动卡片、任务报告、Ribbon 开关与命令历史 |
| [docs/workflows.md](docs/workflows.md) | 零件、Excel 表、iPart、装配体、工程图、钣金工作流与冒烟清单 |
| [docs/toolbaker.md](docs/toolbaker.md) | ToolBaker 生命周期、调度策略与代码模块 |
| [docs/benchmarks/README.md](docs/benchmarks/README.md) | 公开基准测试记录与验证范围 |
| [CHANGELOG.md](CHANGELOG.md) | 版本历史与发布说明 |

问题或反馈：<https://bimwright.dev/feedback>

## bimwright 家族

| 仓库 | 范围 | 许可证 |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP 网关 | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP 网关 | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP 网关 | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP 网关（本仓库） | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | 双语 BIM 知识库（ISO 19650 与越南 BIM 法规） | CC-BY-SA 4.0 |

## 许可证

[Apache License 2.0](LICENSE)。Autodesk 和 Inventor 为 Autodesk, Inc. 的注册商标；bimwright 是独立开源项目，与 Autodesk, Inc. 无关，未获其赞助或认可。
