# OpenVantage 贡献指南

[English](CONTRIBUTING.md) · [한국어](CONTRIBUTING.ko.md) · **简体中文**

OpenVantage 目前仅在一台基准设备上维护：**Lenovo ThinkBook 14 G9 AHP (`21V0`, BIOS `SQCN26WW`)**。
其他联想笔记本电脑（ThinkBook、IdeaPad、Yoga、Legion、ThinkPad）以及 Linux 系统的支持均由**社区驱动**。

## 维护机制（低摩擦策略）

由于维护者不可能持有所有联想机型：
- 针对其他联想机型与 Linux 后端的 Pull Request，主要依据 **CI 自动化检查**与**贡献者提供的实机回读（readback）验证记录**进行审核，而不依赖维护者手动实机测试。
- 缺少实机回读证据的功能必须保持 `UnverifiedWrite`、`VerifiedReadOnly` 或 `UnsupportedOnHardware` 状态。
- 未经验证的硬件写入猜测、占位/虚构传感器数据或静默提权代码不会被合并。

## 添加其他联想机型支持

记录或验证一款新机型无需编写任何 C# 代码。

1. 在你的笔记本上运行只读探测命令：
   - **Windows**：`OpenVantage.Cli.exe status --json`
   - **Linux**：`dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json`
2. 将 `profiles/thinkbook-14-g9-ahp-21v0.json` 复制为 `profiles/<你的机型标识>.json`。
3. 将 `maintainerTier` 设为 `"community"`（已完成实机回读验证）或 `"experimental"`。
4. 为每一个标记为 `VerifiedReadWrite` 的条目补充 `verifiedEvidence`（验证日期及修改前/修改后/恢复后的回读值）。
5. 在本地校验配置文件：
   ```bash
   dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- validate-profiles profiles
   ```
6. 提交 Pull Request，并将只读探测输出粘贴到 PR 模板中。

## 添加或改进翻译（i18n）

内置界面语言文件位于 `Resources/Strings.<locale>.xaml`（`en`、`ko`、`ja`、`zh-Hans`、`zh-Hant`、`de`、`es`）。英文（`Strings.en.xaml`）为基准回退词典。

### 修正现有翻译
1. 直接编辑对应的 `Resources/Strings.<locale>.xaml` 文件。
2. 保持所有 `x:Key` 名称以及 `{0}` / `{1:F0}` 等格式化占位符完整不变。
3. 请勿在 UI 字符串中使用 Emoji。

### 添加新语言
1. 将 `Resources/Strings.en.xaml` 复制为 `Resources/Strings.<bcp47>.xaml`（例如 `Resources/Strings.fr.xaml`）并翻译其中的值。
2. 在 `State/WidgetSettings.cs` 的 `AppLanguage` 枚举中添加该语言。
3. 在 `Localization/LocalizationManager.cs`（`ResolveCultureCode`）中添加枚举及系统区域代码映射。
4. 在 `MainWindow.xaml` 的 `AppLanguageCombo` 中添加该语言的本地名称选项（例如 `Français`）。
5. 运行 `HardwareVerificationChecks`——测试会自动校验所有 `Resources/Strings.*.xaml` 与 `Strings.en.xaml` 键集合完全一致，确保无缺失、多余或空值：
   ```powershell
   dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj -c Release --nologo -warnaserror
   .\tests\HardwareVerificationChecks\bin\Release\net10.0-windows\HardwareVerificationChecks.exe
   ```

## 贡献代码（Windows 或 Linux）

- **Windows 应用与 CLI**：`.NET 10` (`net10.0-windows`)，WPF Fluent 主题（`ThemeMode="System"`）。
  - 运行 `dotnet build OpenVantage.csproj -c Release --nologo -warnaserror`（必须 0 警告、0 错误）。
  - 运行 `HardwareVerificationChecks`（必须 100% 通过）。
- **核心库与 Linux CLI**：位于 `src/OpenVantage.Core/` 与 `src/OpenVantage.LinuxCli/` 下的 `.NET 10` (`net10.0`)。
  - 运行 `dotnet build src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -c Release --nologo -warnaserror`。
  - 运行 `dotnet run --project tests/CoreAndLinuxChecks/CoreAndLinuxChecks.csproj -c Release`。
- **工程与硬件规范**（详见 `AGENTS.md`）：
  - 保持架构扁平直接，避免引入不必要的 DI 容器或工厂包装层。
  - 绝不返回占位遥测数据，也不得静默吞掉硬件异常。
  - 绝不将未经验证的 IOCTL 或 `sysfs` 写入暴露为可切换的 UI 开关。
  - 界面文案、日志和文档中不使用 Emoji。
  - 只读展示属性的 XAML 绑定必须显式声明 `Mode=OneWay`。

## 模块维护者（Area Maintainers）

持续参与 Linux 后端、界面翻译或特定联想机型系列实机验证与维护的贡献者，可加入 `.github/CODEOWNERS` 负责 `profiles/`、`Resources/`、`src/OpenVantage.LinuxCli/` 或 `linux/` 目录的评审。
