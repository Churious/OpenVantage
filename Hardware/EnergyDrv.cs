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
    uint FnLockRaw);
public sealed record FnLockReading(bool Supported, bool Enabled, uint Raw);
public sealed record AlwaysOnUsbReading(bool Supported, bool Enabled, uint Raw);

public static class EnergyDrv
{
    private const uint Gbmd = 0x831020F8;
    private const uint Info = 0x831020C4;
    private const uint Kblc = 0x83102144;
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

    public static uint SetConservation(bool enabled) => SetAndVerify(enabled ? (byte)0x03 : (byte)0x05, ConservationBit, enabled, "Conservation Mode");
    public static uint SetRapidCharge(bool enabled) => SetAndVerify(enabled ? (byte)0x07 : (byte)0x08, RapidChargeBit, enabled, "Rapid Charge");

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

    // Reuse a single \\.\EnergyDrv handle across the batch instead of opening 8 handles per refresh.
    public static EnergyReading ReadAll()
    {
        using var device = Open();
        return new EnergyReading(
            Ioctl(device, Gbmd, [0xFF]),
            IoctlValue(device, Info, 0x06),
            IoctlValue(device, Info, 0x07),
            IoctlValue(device, Info, 0x11),
            IoctlValue(device, Info, 0x14),
            IoctlValue(device, Info, 0x15),
            IoctlValue(device, Kblc, 1u),
            IoctlValue(device, Kblc, 0x22u),
            IoctlValue(device, Als, 2u));
    }
}
