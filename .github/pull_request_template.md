## Summary

- What changed:
- Target OS (`Windows` / `Linux` / `Both`):
- Target Lenovo model & BIOS (if hardware-related):

## Verification Evidence

> Required for any hardware write change or `VerifiedReadWrite` entry in `profiles/*.json`.
> Paste read-only probe output (`status --json` / `probe --json`) and before -> changed -> restored readback values.

```text
(paste command output or write "N/A - no hardware control changes")
```

## Automated Checks Checklist

- [ ] `dotnet build` completed with 0 warnings and 0 errors
- [ ] `CoreAndLinuxChecks` passed (`dotnet run --project tests/CoreAndLinuxChecks/CoreAndLinuxChecks.csproj -c Release`)
- [ ] `validate-profiles` passed (`dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -c Release -- validate-profiles profiles`)
- [ ] `HardwareVerificationChecks` passed (if Windows files were changed)
- [ ] No unverified hardware writes exposed in UI, no fabricated telemetry, and no emojis in UI/docs
