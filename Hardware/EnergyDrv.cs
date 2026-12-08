using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpenVantage.Hardware;

public sealed record EnergyReading(
    uint BatteryMode,
    uint Touchpad,
    uint Camera,
    uint QuietMode,
    uint BatteryAdapter,
    uint BatteryModeInfo,
    uint KeyboardBacklightCapability,
    uint KeyboardBacklightState,
    uint FnLockRaw,
    uint NightChargeCapability = 0,
    uint NightChargeState = 0,
    uint BacklightReserveCapability = 0,
    uint BacklightReserveState = 0,
    uint BacklightAutoDimCapability = 0,
    uint BacklightAutoDimState = 0);
public sealed record FnLockReading(bool Supported, bool Enabled, uint Raw);
public sealed record AlwaysOnUsbReading(bool Supported, bool Enabled, uint Raw);
public sealed record NightChargeReading(bool Supported, bool Enabled, uint RawCapability, uint RawState);
public sealed record BacklightToggleReading(bool Supported, bool Enabled, uint RawCapability, uint RawState);

public static class EnergyDrv
{
    private const uint Gbmd = 0x831020F8;
    private const uint Info = 0x831020C4;
    private const uint Kblc = 0x83102144;
    private const uint Bnmc = 0x83102150;
    private const uint Kblr = 0x83102154;
    private const uint Kbla = 0x83102158;
    private const uint Als = 0x831020E8;
    public const uint ConservationBit = 0x20;
    public const uint RapidChargeBit = 0x04;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);

    private static SafeFileHandle Open()
    {
        var handle = CreateFile(@"\\.\EnergyDrv", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, @"Could not open \\.\EnergyDrv.");
        }
        return handle;
    }

    private static uint Ioctl(SafeFileHandle device, uint code, byte[]? input, int outputLength = 4)
        => IoctlWithResult(device, code, input, outputLength).Value;

    private static (uint Value, uint BytesReturned) IoctlWithResult(SafeFileHandle device, uint code, byte[]? input, int outputLength = 4)
    {
        byte[] output = new byte[outputLength];
        if (!DeviceIoControl(device, code, input, (uint)(input?.Length ?? 0), output, (uint)output.Length, out uint returned, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"EnergyDrv IOCTL 0x{code:X8} failed.");
        if (returned < 4)
            throw new InvalidOperationException($"EnergyDrv IOCTL 0x{code:X8} returned fewer than 4 bytes.");
        return (BitConverter.ToUInt32(output), returned);
    }

    private static uint Ioctl(uint code, byte[]? input, int outputLength = 4)
    {
        using var device = Open();
        return Ioctl(device, code, input, outputLength);
    }

    private static void IoctlWrite(SafeFileHandle device, uint code, byte[] input)
    {
        byte[] output = new byte[4];
        if (!DeviceIoControl(device, code, input, (uint)input.Length, output, (uint)output.Length, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"EnergyDrv IOCTL 0x{code:X8} failed.");
    }

    private static uint IoctlValue(SafeFileHandle device, uint code, uint input) => Ioctl(device, code, BitConverter.GetBytes(input));

    public static uint ReadKeyboardBacklightCapability() => Ioctl(Kblc, BitConverter.GetBytes(1u));
    public static uint ReadKeyboardBacklightState() => Ioctl(Kblc, BitConverter.GetBytes(0x22u));
    public static uint ReadFnLockState() => Ioctl(Als, BitConverter.GetBytes(2u));
    public static FnLockReading ReadFnLock()
    {
        uint raw = ReadFnLockState();
        return ParseFnLockState(raw);
    }

    public static FnLockReading ParseFnLockState(uint raw) =>
        new((raw & 0x00000200) != 0, (raw & 0x00000400) != 0, raw);
    public static AlwaysOnUsbReading ReadAlwaysOnUsb() => ParseAlwaysOnUsbState(ReadFnLockState());
    public static AlwaysOnUsbReading ParseAlwaysOnUsbState(uint raw) =>
        new((raw & 0x00000040) != 0, (raw & 0x00000080) != 0, raw);
    public static AlwaysOnUsbReading SetAlwaysOnUsb(bool enabled)
    {
        AlwaysOnUsbReading before = ReadAlwaysOnUsb();
        if (!before.Supported) throw new NotSupportedException($"Always-On USB is not supported by the current EnergyDrv status (0x{before.Raw:X8}).");
        if (before.Enabled == enabled) return before;

        using var device = Open();
        var commandResult = IoctlWithResult(device, Als, [enabled ? (byte)0x0A : (byte)0x0B]);
        Exception? lastReadFailure = null;
        uint lastRaw = before.Raw;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(50);
            try
            {
                lastRaw = IoctlValue(device, Als, 0x02u);
                AlwaysOnUsbReading actual = ParseAlwaysOnUsbState(lastRaw);
                if (actual.Supported && actual.Enabled == enabled) return actual;
            }
            catch (Exception ex) { lastReadFailure = ex; }
        }
        throw new InvalidOperationException($"Always-On USB readback did not confirm {(enabled ? "Enabled" : "Disabled")}; command response 0x{commandResult.Value:X8}, bytesReturned={commandResult.BytesReturned}, last raw state 0x{lastRaw:X8}.", lastReadFailure);
    }
    public static uint ReadBatteryMode() => Ioctl(Gbmd, [0xFF]);

    public static bool ConservationEnabled => (ReadBatteryMode() & ConservationBit) != 0;
    public static bool RapidChargeEnabled => (ReadBatteryMode() & RapidChargeBit) != 0;

    public static uint SetBacklightLevel(int level)
    {
        uint command = level switch
        {
            0 => 0x00023u,
            1 => 0x10023u,
            2 => 0x20023u,
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };
        using var device = Open();
        uint capability = IoctlValue(device, Kblc, 1u);
        if ((capability & 1) == 0)
            throw new NotSupportedException("Keyboard backlight control is not supported by EnergyDrv.");
        uint maximumLevel = capability >> 1;
        if ((uint)level > maximumLevel)
            throw new NotSupportedException($"Keyboard backlight level {level} is not supported; maximum reported level is {maximumLevel}.");
        IoctlWrite(device, Kblc, BitConverter.GetBytes(command));
        uint state = IoctlValue(device, Kblc, 0x22u);
        if (((state >> 1) & 0x3) != (uint)level)
            throw new InvalidOperationException($"Keyboard backlight readback was 0x{state:X8}; expected level {level}.");
        return state;
    }

    public static uint SetConservation(bool enabled)
    {
        // Mirrors IdeaBatteryAgent.dll: enabling Conservation Mode turns Night Charge off first.
        if (enabled)
        {
            try
            {
                NightChargeReading night = ReadNightCharge();
                if (night.Supported && night.Enabled)
                    SetNightCharge(false);
            }
            catch
            {
                // Ignore if BNMC is unavailable on a given model; SBMC still runs cleanly.
            }
        }
        return SetAndVerify(enabled ? (byte)0x03 : (byte)0x05, ConservationBit, enabled, "Conservation Mode");
    }

    public static uint SetRapidCharge(bool enabled) => SetAndVerify(enabled ? (byte)0x07 : (byte)0x08, RapidChargeBit, enabled, "Rapid Charge");

    public static NightChargeReading ParseNightCharge(uint capability, uint state)
    {
        bool supported = (capability & 0x11u) == 0x11u;
        bool enabled = supported && (state & 1u) == 1u && (state & 0x10u) != 0u;
        return new(supported, enabled, capability, state);
    }

    public static BacklightToggleReading ParseBacklightToggle(uint capability, uint state)
    {
        bool supported = capability == 3u;
        bool enabled = supported && state == 3u;
        return new(supported, enabled, capability, state);
    }

    public static NightChargeReading ReadNightCharge()
    {
        using var device = Open();
        uint cap = TryIoctlValue(device, Bnmc, 0x13u);
        uint state = (cap & 0x11u) == 0x11u ? TryIoctlValue(device, Bnmc, 0x11u) : 0u;
        return ParseNightCharge(cap, state);
    }

    public static NightChargeReading SetNightCharge(bool enabled)
    {
        NightChargeReading before = ReadNightCharge();
        if (!before.Supported)
            throw new NotSupportedException($"Night Charge is not supported by EnergyDrv (BNMC cap 0x{before.RawCapability:X8}).");
        if (before.Enabled == enabled) return before;

        bool disabledConservation = false;
        if (enabled && ConservationEnabled)
        {
            // Mirrors IdeaBatteryAgent.dll mutual exclusivity: disable Conservation before enabling Night Charge.
            SetAndVerify(0x05, ConservationBit, false, "Conservation Mode");
            disabledConservation = true;
        }

        try
        {
            using var device = Open();
            uint cmd = enabled ? 0x80000012u : 0x00000012u;
            uint writeResp = IoctlValue(device, Bnmc, cmd);
            uint lastState = before.RawState;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                Thread.Sleep(50);
                lastState = IoctlValue(device, Bnmc, 0x11u);
                NightChargeReading actual = ParseNightCharge(before.RawCapability, lastState);
                if (actual.Supported && actual.Enabled == enabled) return actual;
            }
            throw new InvalidOperationException($"Night Charge readback did not confirm {(enabled ? "On" : "Off")}; writeResp=0x{writeResp:X8}, lastState=0x{lastState:X8}.");
        }
        catch
        {
            if (disabledConservation)
            {
                try { SetAndVerify(0x03, ConservationBit, true, "Conservation Mode"); }
                catch { }
            }
            throw;
        }
    }

    public static BacklightToggleReading ReadBacklightReserve()
    {
        using var device = Open();
        uint cap = TryIoctlValue(device, Kblr, 1u);
        uint state = cap == 3u ? TryIoctlValue(device, Kblr, 2u) : 0u;
        return ParseBacklightToggle(cap, state);
    }

    public static BacklightToggleReading SetBacklightReserve(bool enabled) =>
        SetBacklightToggle(Kblr, enabled, "Keyboard Backlight Reserve");

    public static BacklightToggleReading ReadBacklightAutoDim()
    {
        using var device = Open();
        uint cap = TryIoctlValue(device, Kbla, 1u);
        uint state = cap == 3u ? TryIoctlValue(device, Kbla, 2u) : 0u;
        return ParseBacklightToggle(cap, state);
    }

    public static BacklightToggleReading SetBacklightAutoDim(bool enabled) =>
        SetBacklightToggle(Kbla, enabled, "Keyboard Backlight Auto-Dim");

    private static BacklightToggleReading SetBacklightToggle(uint ioctl, bool enabled, string label)
    {
        using var device = Open();
        uint cap = IoctlValue(device, ioctl, 1u);
        uint cur = cap == 3u ? IoctlValue(device, ioctl, 2u) : 0u;
        BacklightToggleReading before = ParseBacklightToggle(cap, cur);
        if (!before.Supported)
            throw new NotSupportedException($"{label} is not supported by EnergyDrv (cap 0x{cap:X8}).");
        if (before.Enabled == enabled) return before;

        uint writeResp = IoctlValue(device, ioctl, enabled ? 0x13u : 0x03u);
        uint lastState = cur;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(50);
            lastState = IoctlValue(device, ioctl, 2u);
            BacklightToggleReading actual = ParseBacklightToggle(cap, lastState);
            if (actual.Supported && actual.Enabled == enabled) return actual;
        }
        throw new InvalidOperationException($"{label} readback did not confirm {(enabled ? "On" : "Off")}; writeResp=0x{writeResp:X8}, lastState=0x{lastState:X8}.");
    }

    private static uint TryIoctlValue(SafeFileHandle device, uint code, uint input)
    {
        try { return IoctlValue(device, code, input); }
        catch { return 0u; }
    }

    public static FnLockReading SetFnLock(bool enabled)
    {
        var before = ReadFnLock();
        if (!before.Supported)
            throw new NotSupportedException($"Fn Lock is not supported by the current EnergyDrv status (0x{before.Raw:X8}).");
        if (before.Enabled == enabled) return before;

        // Lenovo's installed IdeaNotebookAddin maps false/true to 0x0E/0x0F and confirms status in bit 10.
        using var device = Open();
        var commandResult = IoctlWithResult(device, Als, BitConverter.GetBytes(enabled ? 0x0Fu : 0x0Eu));
        Exception? lastReadFailure = null;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(50);
            try
            {
                uint raw = IoctlValue(device, Als, 0x02u);
                var actual = ParseFnLockState(raw);
                if (actual.Supported && actual.Enabled == enabled) return actual;
            }
            catch (Exception ex)
            {
                lastReadFailure = ex;
            }
        }
        uint lastRaw = ReadFnLockState();
        throw new InvalidOperationException($"Fn Lock readback did not confirm {(enabled ? "On" : "Off")}; command response 0x{commandResult.Value:X8}, bytesReturned={commandResult.BytesReturned}, last raw state 0x{lastRaw:X8}.", lastReadFailure);
    }

    private static uint SetAndVerify(byte command, uint bit, bool enabled, string label)
    {
        using var device = Open();
        // AcpiVpc 0x831020F8 SBMC writes succeed with 0 returned bytes; verify immediately via GBMD readback.
        IoctlWrite(device, Gbmd, [command]);
        uint state = Ioctl(device, Gbmd, [0xFF]);
        if (((state & bit) != 0) != enabled)
            throw new InvalidOperationException($"{label} write did not change GBMD state (0x{state:X8}).");
        return state;
    }

    // Reuse a single \\.\EnergyDrv handle across the batch instead of opening multiple handles per refresh.
    public static EnergyReading ReadAll()
    {
        using var device = Open();
        uint bnmcCap = TryIoctlValue(device, Bnmc, 0x13u);
        uint bnmcState = (bnmcCap & 0x11u) == 0x11u ? TryIoctlValue(device, Bnmc, 0x11u) : 0u;
        uint kblrCap = TryIoctlValue(device, Kblr, 1u);
        uint kblrState = kblrCap == 3u ? TryIoctlValue(device, Kblr, 2u) : 0u;
        uint kblaCap = TryIoctlValue(device, Kbla, 1u);
        uint kblaState = kblaCap == 3u ? TryIoctlValue(device, Kbla, 2u) : 0u;
        return new EnergyReading(
            Ioctl(device, Gbmd, [0xFF]),
            IoctlValue(device, Info, 0x06),
            IoctlValue(device, Info, 0x07),
            IoctlValue(device, Info, 0x11),
            IoctlValue(device, Info, 0x14),
            IoctlValue(device, Info, 0x15),
            IoctlValue(device, Kblc, 1u),
            IoctlValue(device, Kblc, 0x22u),
            IoctlValue(device, Als, 2u),
            bnmcCap,
            bnmcState,
            kblrCap,
            kblrState,
            kblaCap,
            kblaState);
    }
}
