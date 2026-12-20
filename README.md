# Agent Token Monitor

Windows 原生本地 AI 编程助手 Token 与费用监控工具（C# / .NET 10 / WinForms），支持 **Codex**（Desktop / CLI / VS Code 扩展）与 **Antigravity** 本地会话日志的只读统计、项目与模型分析、会员回本估算、Codex 本地额度记录以及单行桌面速度小窗。

> 注：本仓库代码工程及主程序入口沿用历史名称 `CodexTokenMonitor`。

> **本地只读 · 零对话上传**：程序不读取认证凭据、不保存对话正文、不发起外部模型或 API 请求；所有统计均基于本机已留存的日志或仅监听 `127.0.0.1` 的可选本地 OTel 补采。可选的「检查更新」功能仅从本仓库公开 GitHub Releases 读取版本信息，可在窗口内随时关闭。

## 主要功能

- **用量总览与活跃热力图**：支持按今天、近 7 天、会员本周期、近 30 天、全部历史及自定义区间查看总 Token、API 等值估算费用、缓存命中率、请求档位分布与每日活跃热力图。
- **多维度分析**：
  - **项目分析**：按工作目录自动归组，支持自定义别名与多目录合并。
  - **模型分析**：支持按基础模型分组及可选「按推理强度」拆分，提供模型堆叠柱状图、对比曲线和单模型趋势，支持 1/3/6/12 小时与按天粒度。
  - **会话与子任务**：区分主会话自身与含子智能体的统计，自动去重重放记录。
- **Codex 本地额度记录**：从本地 Codex 会话日志中提取 5 小时与每周剩余额度及重置时间，展示历史走势与重置断点（不主动联网，不采集 Antigravity 额度面板）。
- **会员回本与费用估算**：内置公开基础单价快照（支持自定义单价）与常见订阅方案预设，支持多币种折算与周期升级计算，剔除已确认 API Key 请求以估算订阅回本倍数。
- **桌面速度小窗与系统托盘**：提供置顶无边框单行 `tok/s` 实时速度小窗；主窗口关闭可最小化到系统托盘并保持每小时自动刷新，亦支持 Windows 计划任务无人值守采集与本地 OTel 实时补采。
- **数据导出与主题**：支持每日汇总与请求明细 CSV 导出，提供浅色/深色主题与高 DPI 适配。
- **可选自动检测与更新**：启动时可静默检查 GitHub Releases 是否有新版本（支持免 API 限流无感回退），发现新版后由用户自主决定是否自动下载（强制校验 SHA-256）、替换并重启；保留本地 `data/` 数据库与配置不动，也可在弹窗中一键关闭自动检查。

## 数据来源与隐私边界

- **Codex 日志**：只读解析 `%USERPROFILE%\.codex`（或 `--codex-home` 指定目录）下的 `sessions/`、`archived_sessions/`（含 `.jsonl` 与 `.jsonl.zst`）及 `session_index.jsonl`。
- **Antigravity 日志**：只读解析 `%USERPROFILE%\.gemini\antigravity`（或 `--antigravity-home` 指定目录）下的本地 SQLite 对话元数据。
- **本地存储**：索引结果仅保存在程序指定的数据目录（`usage.sqlite` 与 `settings.json`），不保存对话或工具调用正文。
- **统计说明**：本地记录的用量与 API 基础单价估算仅作参考，不代表云端账户账单或完整配额。

## 环境要求

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)（开发/构建固定在 `global.json` 指定的 SDK 版本）或 .NET 10 Desktop Runtime (x64)（运行已发布程序）

## 构建与运行

```powershell
# 还原依赖（使用锁文件）
dotnet restore .\CodexTokenMonitor.slnx --locked-mode --disable-parallel -m:1

# 编译 Release
dotnet build .\CodexTokenMonitor.slnx -c Release --no-restore --disable-build-servers -m:1

# 启动桌面看板
dotnet run --project .\src\CodexTokenMonitor -c Release --no-build
```

### 发布为可执行目录

```powershell
dotnet publish .\src\CodexTokenMonitor -c Release -r win-x64 --self-contained false --no-restore --disable-build-servers -m:1 -o .\artifacts\publish
```

### 常用命令行参数

```powershell
# 指定统计库目录启动看板
CodexTokenMonitor.exe --data-dir "D:\path\to\data"

# 无界面执行一次采集并退出（适合配合计划任务）
CodexTokenMonitor.exe --collect --data-dir "D:\path\to\data"

# 启动独立桌面速度小窗
CodexTokenMonitor.exe --speed-monitor

# 启动旧版单会话监控（可指定自定义日志目录或离线 JSONL）
CodexTokenMonitor.exe --session-monitor --codex-home "D:\path\to\codex-home"
```

## 测试

测试项目位于 `tests/CodexTokenMonitor.Tests/`，包含核心解析、计价、增量扫描、额度历史与 WinForms 界面验收测试：

```powershell
$testExe = ".\tests\CodexTokenMonitor.Tests\bin\Release\net10.0-windows\win-x64\CodexTokenMonitor.Tests.exe"
& $testExe
& $testExe --quota-history
& $testExe --quota-trends
& $testExe --updates
& $testExe --dashboard-gui
```

## 第三方依赖与许可

运行时依赖及其许可证文本见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 `licenses/` 目录。

本项目采用 [MIT License](LICENSE) 开源。
