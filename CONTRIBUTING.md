# Contributing to OpenVantage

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

## Contributing Code (Windows or Linux)

- **Windows app & CLI**: `.NET 10` (`net10.0-windows`), WPF Fluent theme (`ThemeMode="System"`).
  - Run `dotnet build OpenVantage.csproj -c Release --nologo` (must have 0 warnings and 0 errors).
  - Run `HardwareVerificationChecks` (must pass 100%).
- **Core & Linux CLI**: `.NET 10` (`net10.0`) under `src/OpenVantage.Core/` and `src/OpenVantage.LinuxCli/`.
  - Run `dotnet run --project tests/CoreAndLinuxChecks/CoreAndLinuxChecks.csproj -c Release`.
- Follow the engineering rules in `AGENTS.md`:
  - Flat, direct code without unnecessary abstraction layers.
  - No emojis in UI strings, logs, or documentation.
  - Never expose unverified IOCTL or sysfs writes as enabled UI toggles.

## Area Maintainers

Contributors who actively verify and maintain a Linux backend or a specific Lenovo model family can be added to `.github/CODEOWNERS` for `profiles/`, `src/OpenVantage.LinuxCli/`, or `linux/`.
