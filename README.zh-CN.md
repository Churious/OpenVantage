<p align="center">
  <img src="Assets/OpenVantage.svg" width="72" height="72" alt="OpenVantage">
</p>

<h1 align="center">OpenVantage</h1>

<p align="center">
  无需安装 Lenovo Vantage 的开源联想 ThinkBook 硬件控制、托盘工具与桌面小组件套件。
</p>

<p align="center">
  <a href="README.md">English</a> · <a href="README.ko.md">한국어</a> · <strong>简体中文</strong>
</p>

<p align="center">
  <a href="https://github.com/Churious/OpenVantage/releases"><img src="https://img.shields.io/github/v/release/Churious/OpenVantage?style=flat-square&color=1A5CE0" alt="最新版本"></a>
  <a href="https://github.com/Churious/OpenVantage/actions/workflows/ci.yml"><img src="https://github.com/Churious/OpenVantage/actions/workflows/ci.yml/badge.svg" alt="CI 状态"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-334155?style=flat-square" alt="许可证: GPL-3.0"></a>
  <img src="https://img.shields.io/badge/languages-7-10b981?style=flat-square" alt="支持 7 种语言">
  <img src="https://img.shields.io/badge/elevation-non--admin-1E2430?style=flat-square" alt="默认非管理员运行">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET_10-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/Windows_11_WPF_Fluent-0078D4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 11 WPF Fluent">
  <img src="https://img.shields.io/badge/Linux_CLI_(sysfs)-1E2430?style=flat-square&logo=linux&logoColor=white" alt="Linux CLI (sysfs)">
  <img src="https://img.shields.io/badge/target-ThinkBook_14_G9_AHP_(21V0)-E2231A?style=flat-square" alt="主要目标机型: ThinkBook 14 G9 AHP (21V0)">
</p>

<p align="center">
  <img src="docs/media/showcase.png" alt="OpenVantage 快速面板、桌面浮窗与任务栏监视器在 Windows 11 深色和浅色主题下的界面展示" width="900">
</p>

OpenVantage 是一款原生 C# / `.NET 10` 工具，直接与经实机验证的联想 ACPI 驱动（`\\.\EnergyDrv`）、Windows 电池 WMI 以及 Windows 11 电源模式覆盖层通信。默认以普通非管理员用户进程运行，不包含遥测上报、常驻冗余服务或虚构的占位传感器数据。

> 本项目与联想（Lenovo）无任何隶属关系。硬件写入控制主要在 **ThinkBook 14 G9 AHP (`21V0`)** 上完成实机回读验证；其他联想机型通过社区维护的 JSON 机型配置文件进行扩展支持。

## 核心功能

- **经验证的硬件控制（非管理员）**：电池养护模式（Conservation Mode）、快速充电（Rapid Charge）、关机 USB 供电（Always-On USB，`0x831020E8`）、联想性能/散热模式（`LenovoProcessManagement`）、Windows 电源模式覆盖（`powrprof.dll`）、屏幕刷新率、面板亮度以及键盘背光（`关` / `低` / `高`）。
- **桌面浮窗（Desktop Overlay）**：无边框 Windows 11 Fluent 风格监控浮窗，支持`横向`、`纵向`、`紧凑`三种布局、等宽数字、自定义圆角（`0–24 px`）、`0–100%` 背景透明度、屏幕四角/边缘吸附、位置锁定、鼠标穿透（支持从托盘或主窗口安全解除）、全屏自动隐藏，以及多显示器与 Per-Monitor DPI 自动恢复。
- **任务栏监视器（Taskbar Monitor）**：不向任务栏注入 DLL，定位在经过校验的任务栏空白区域中；支持 Z-order 自动恢复，在开启任务栏自动隐藏、全屏应用或任务栏拥挤时自动隐藏并回退到系统托盘图标。
- **快速面板（Quick Panel）**：可从系统托盘、桌面浮窗或任务栏监视器一键打开的 Windows 11 快速设置风格浮层，提供滑动平均电池功率/剩余时间以及经验证的硬件开关。
- **系统管理与多语言**：支持带 SHA-256 校验的联想目录更新检查、检查电源适配器的 BIOS 更新提示、快速硬件诊断、插电/电池电源自动化、显式 UAC 提权的 `LenovoVantageService` 停用/恢复工具，以及 7 种界面语言实时切换（`English`、`한국어`、`日本語`、`简体中文`、`繁體中文`、`Deutsch`、`Español`，支持自动跟随系统区域设置）。
- **CLI 与 Linux 支持**：提供适用于脚本自动化的独立 `OpenVantage.Cli.exe`（`status --json`、硬件开关、`verify`），以及基于标准内核 `sysfs` 的跨平台 `.NET 10` Linux CLI（`src/OpenVantage.LinuxCli`）。

## 已验证硬件支持矩阵（`21V0`）

| 功能 | 后端 / 接口 | 所需权限 | 状态 |
| --- | --- | --- | --- |
| 电池养护模式 | `\\.\EnergyDrv` (`SBMC` / `GBMD`) | 非管理员 | 读 / 写 |
| 快速充电 | `\\.\EnergyDrv` (`SBMC` / `GBMD`) | 非管理员 | 读 / 写 |
| 关机 USB 供电 | `\\.\EnergyDrv` (`0x831020E8`) | 非管理员 | 读 / 写 |
| 联想性能/散热模式 | `LenovoProcessManagement` SCM | 非管理员 | 读 / 写 |
| Windows 电源模式 | `powrprof.dll` 覆盖方案 | 非管理员 | 读 / 写 |
| 屏幕刷新率与亮度 | Win32 Display / WMI | 非管理员 | 读 / 写 |
| 键盘背光 | `\\.\EnergyDrv` (`关` / `低` / `高`) | 非管理员 | 读 / 写 |
| 触控板与摄像头状态 | `\\.\EnergyDrv` | 非管理员 | 只读 |
| Fn 锁定 | `\\.\EnergyDrv`（`SQCN26WW` 固件忽略 `SALS 0x0F`） | 非管理员 | 只读（禁用写入） |

适配器额定功率（`0x8310215C`）与电池温度在 `21V0` 固件上不可用，程序会直接隐藏而不伪造数值。详细信息请参阅 [`docs/hardware-notes.md`](docs/hardware-notes.md)。

## 下载与安装

预编译的 Windows（`OpenVantage-*-win-x64.zip`）与 Linux CLI（`OpenVantage-*-linux-x64.tar.gz`）压缩包及 `SHA256SUMS.txt` 均发布于 [GitHub Releases](https://github.com/Churious/OpenVantage/releases)。

如需从源码进行 Windows 当前用户目录本地安装（`%LOCALAPPDATA%\OpenVantage\app` 与开始菜单快捷方式）：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\install-local.ps1
```

卸载步骤与详细部署说明请参阅 [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md)。

## 构建与测试

在 Windows（需 `.NET 10 SDK`）仓库根目录执行：

```powershell
dotnet build -c Release --nologo -warnaserror
dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj -c Release --nologo -warnaserror
.\tests\HardwareVerificationChecks\bin\Release\net10.0-windows\HardwareVerificationChecks.exe
dotnet run --project tests\CoreAndLinuxChecks\CoreAndLinuxChecks.csproj -c Release
```

## Linux 支持（CLI 与 `sysfs`）

`src/OpenVantage.Core` 与 `src/OpenVantage.LinuxCli` 面向跨平台 `net10.0`，通过标准 Linux 内核 `sysfs` 接口（`ideapad_laptop`、`acpi/platform_profile`、`power_supply`、`leds`、`backlight`）工作：

```bash
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- status --json
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json
```

非 root 用户 `udev` 权限配置请参阅 [`linux/README.md`](linux/README.md) 与 [`linux/99-openvantage.rules`](linux/99-openvantage.rules)。

## 其他联想机型支持与参与贡献

主要维护者仅持有 ThinkBook 14 G9 AHP (`21V0`) 一台设备。其他联想笔记本电脑支持与 Linux 实机验证由社区通过 [`profiles/`](profiles/README.md) 中的声明式 JSON 机型配置文件以及 CI 自动校验（[`.github/workflows/ci.yml`](.github/workflows/ci.yml)）共同推进。

提交 Pull Request 或新机型配置前，请先阅读 [贡献指南（简体中文）](CONTRIBUTING.zh-CN.md)。

## 相关文档

- [贡献与机型支持指南（简体中文）](CONTRIBUTING.zh-CN.md) · [English](CONTRIBUTING.md) · [한국어](CONTRIBUTING.ko.md)
- [硬件机型配置文件](profiles/README.md)
- [Linux CLI 与 sysfs 指南](linux/README.md)
- [功能规范（SPEC）](docs/SPEC.md)
- [重构完成报告](docs/OVERHAUL-REPORT.md)
- [手动验证清单](docs/MANUAL-VERIFICATION-CHECKLIST.md)
- [部署指南](docs/DEPLOYMENT.md)
- [硬件研究笔记](docs/hardware-notes.md)
- [硬件控制审查](docs/hardware-control-review.md)
- [P3 静态逆向分析报告](docs/research/p3-remaining-features.md)

## 许可证

[GNU General Public License v3.0](LICENSE)。

- **允许**：在遵守 GPL-3.0 的前提下使用、研究、修改及再分发代码与二进制文件。
- **必须**：分发修改版本时公开源代码，并保留 GPL-3.0 许可证与版权声明。
- **免责**：按"原样"提供，不附带任何担保；硬件写入控制仅对经过验证的机型能力开放。
