# Hardware Model Profiles

Each JSON file in this directory documents verified capabilities and known hardware limitations for a Lenovo laptop model.

## Rules

1. Every `VerifiedReadWrite` entry must include a non-empty `verifiedEvidence` field referencing a real readback test (date, raw or readback state before -> changed -> restored).
2. Unverified writes must be marked `UnverifiedWrite`, `VerifiedReadOnly`, or `UnsupportedOnHardware`. Never guess IOCTL or sysfs contracts.
3. Validate all profiles locally before opening a pull request:
   ```bash
   dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- validate-profiles profiles
   ```

## Adding a New Model

1. Run a read-only hardware probe on your machine:
   - Windows: `OpenVantage.Cli.exe status --json`
   - Linux: `dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json`
2. Copy `thinkbook-14-g9-ahp-21v0.json` to `profiles/<slug>.json` and set `maintainerTier` to `"community"` or `"experimental"`.
3. Fill in only features verified on your hardware and attach the probe/readback output to your PR.
