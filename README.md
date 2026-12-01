# ZenVF

AMD Zen 4 / Zen 5 的 PBO 频率-电压（V/F）测试工具，用于绘制 V/F 曲线并支持导出 PNG / CSV / Markdown。

![](docs/screenshot.png)

## 主要功能

- **全核测试**：所选 CCD 同时运行 128-bit SSE2 满载，记录每核电压并绘制每 CCD 最高电压核心曲线与「每核 V/F」曲线。
- **每核单独测试**：逐一单核满载，采集「单核 V/F」曲线。
- **每核电压窗口**：对比同一频率档位下各核心电压分布。

## 支持平台与要求

- **系统**：Windows 10/11 x64，管理员权限（启动时自动请求），PawnIO 驱动（首次可从界面直接安装）。
- **支持的处理器**：
  - **Ryzen 7000 系**（桌面版、7045 移动版）
  - **Ryzen 8000G / 7040 / 8040 系**（桌面 APU / 移动版）
  - **Ryzen 9000 系**（桌面版、9955HX 移动版）
  - **Ryzen AI 300 系**（移动版）

> 自包含发布包（`ZenVF-*-win-x64.zip`）已内置运行环境，解压即可运行 `ZenVF.exe`。

## 快速开始

1. 运行 `ZenVF.exe` 并授予管理员权限。
2. 选择 CCD 与扫频范围（默认预热 `3 s`、采样 `3 s`）。
3. 打开 **「最高频率接管」**，点击 **「开始全核测试」** 或 **「开始每核单独测试」**。
4. 测试结束、手动停止或退出程序时会自动恢复原始 FMax。

## 安全与常见问题

- **SMU 初始化失败 / PCI 锁冲突**：HWiNFO、MSI Center 等监控工具可能短暂占用 PCI 总线锁，稍等后点 SMU 状态行右侧的 **「重新连接」** 即可。
- **风险提示**：SMU 写入存在一定风险，请确认散热与供电余量；不要在写入时强制结束进程。若异常退出后频率未恢复，重启系统即可清除。

## 本地构建

需要 .NET 10 SDK：

```powershell
dotnet build src/ZenVF/ZenVF.csproj -c Release
dotnet test tests/ZenVF.Tests/ZenVF.Tests.csproj -c Release
.\publish.ps1
```

## 第三方组件

ZenVF 与 AMD、PawnIO、LibreHardwareMonitor、OxyPlot、HWiNFO 均无隶属关系。第三方授权说明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 `licenses/`。
