# OpenVantage on Linux (CLI & sysfs Backend)

OpenVantage provides a cross-platform `.NET 10` (`net10.0`) core and Linux CLI backed by standard Linux kernel sysfs interfaces (`ideapad_laptop`, `acpi/platform_profile`, `power_supply`, `leds`, `backlight`).

## Build and Run

```bash
dotnet build src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -c Release
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- status
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- status --json
dotnet run --project src/OpenVantage.LinuxCli/OpenVantage.LinuxCli.csproj -- probe --json
```

## Non-Root Writes (Optional udev Rules)

By default, sysfs toggles are owned by `root:root`. To toggle conservation mode, Always-On USB, Fn Lock, thermal profile, and backlight without `sudo`:

```bash
sudo cp linux/99-openvantage.rules /etc/udev/rules.d/99-openvantage.rules
sudo udevadm control --reload-rules
sudo udevadm trigger
```

Make sure your user is a member of `plugdev` and `video` (or adjust the group names in `99-openvantage.rules` for your distribution).

## Contributing Model Verification on Linux

The primary maintainer tests on Windows 11 (`ThinkBook 14 G9 AHP / 21V0`). Linux verification and model profiles for other Lenovo laptops are community-driven. Run `probe --json` and see [CONTRIBUTING.md](../CONTRIBUTING.md) and [profiles/README.md](../profiles/README.md).
