# Contributing to OpenVantage

**English** · [한국어](CONTRIBUTING.ko.md) · [简体中文](CONTRIBUTING.zh-CN.md)

OpenVantage is maintained on a single reference laptop: **Lenovo ThinkBook 14 G9 AHP (`21V0`, BIOS `SQCN26WW`)**.
Support for other Lenovo laptops (ThinkBook, IdeaPad, Yoga, Legion, ThinkPad) and Linux systems is **community-driven**.

## How Maintenance Works (Low-Friction Policy)

Because the maintainer does not own every Lenovo model:
- Pull requests for other Lenovo models and Linux backends are evaluated through **automated CI checks** and **contributor-supplied readback verification evidence**, not manual hardware testing by the maintainer.
- Features without live readback evidence must remain `UnverifiedWrite`, `VerifiedReadOnly`, or `UnsupportedOnHardware`.
- Unverified hardware write guesses, placeholder telemetry, or silent elevation requests will not be merged.

## Adding Support for Another Lenovo Model

You do not need to write C# code just to document or verify a new model.

1. Run a read-only probe on your laptop:
   - **Windows**: `OpenVantage.Cli.exe status --json`
   - **Linux**: `dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json`
2. Copy `profiles/thinkbook-14-g9-ahp-21v0.json` to `profiles/<your-model-slug>.json`.
3. Set `maintainerTier` to `"community"` (if you verified features with readback) or `"experimental"`.
4. Include `verifiedEvidence` for every `VerifiedReadWrite` entry (date + before/changed/restored readback values).
5. Validate locally:
   ```bash
   dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- validate-profiles profiles
   ```
6. Open a pull request and paste your read-only probe output into the PR template.

## Adding or Improving Translations (i18n)

Built-in UI languages live in `Resources/Strings.<locale>.xaml` (`en`, `ko`, `ja`, `zh-Hans`, `zh-Hant`, `de`, `es`). English (`Strings.en.xaml`) is the canonical fallback dictionary.

### Fixing an Existing Translation
1. Edit the corresponding `Resources/Strings.<locale>.xaml` file directly.
2. Keep every `x:Key` name and `{0}` / `{1:F0}` format placeholder intact.
3. Do not use emojis in UI strings.

### Adding a New Language
1. Copy `Resources/Strings.en.xaml` to `Resources/Strings.<bcp47>.xaml` (for example `Resources/Strings.fr.xaml`) and translate the values.
2. Add the language to `AppLanguage` in `State/WidgetSettings.cs`.
3. Map the enum and OS culture code in `Localization/LocalizationManager.cs` (`ResolveCultureCode`).
4. Add a native endonym item (for example `Français`) to `AppLanguageCombo` in `MainWindow.xaml`.
5. Run `HardwareVerificationChecks` — it automatically verifies that every `Resources/Strings.*.xaml` file matches `Strings.en.xaml` with zero missing, extra, or empty keys:
   ```powershell
   dotnet build tests\HardwareVerificationChecks\HardwareVerificationChecks.csproj -c Release --nologo -warnaserror
   .\tests\HardwareVerificationChecks\bin\Release\net10.0-windows\HardwareVerificationChecks.exe
   ```

## Contributing Code (Windows or Linux)

- **Windows app & CLI**: `.NET 10` (`net10.0-windows`), WPF Fluent theme (`ThemeMode="System"`).
  - Run `dotnet build OpenVantage.csproj -c Release --nologo -warnaserror` (must have 0 warnings and 0 errors).
  - Run `HardwareVerificationChecks` (must pass 100%).
- **Core & Linux CLI**: `.NET 10` (`net10.0`) under `src/OpenVantage.Core/` and `src/OpenVantage.LinuxCli/`.
  - Run `dotnet build src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -c Release --nologo -warnaserror`.
  - Run `dotnet run --project tests/CoreAndLinuxChecks/CoreAndLinuxChecks.csproj -c Release`.
- **Engineering & hardware rules** (see `AGENTS.md`):
  - Keep the architecture flat and direct; avoid unnecessary DI containers or wrapper factories.
  - Never return placeholder telemetry or silently swallow hardware errors.
  - Never expose unverified IOCTL or sysfs writes as enabled UI toggles.
  - No emojis in UI strings, logs, or documentation.
  - Keep XAML bindings explicit `Mode=OneWay` on read-only presentation properties.

## Area Maintainers

Contributors who actively verify and maintain a Linux backend, translations, or a specific Lenovo model family can be added to `.github/CODEOWNERS` for `profiles/`, `Resources/`, `src/OpenVantage.LinuxCli/`, or `linux/`.
