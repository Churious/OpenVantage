using System.Runtime.InteropServices;

namespace OpenVantage.Hardware;

public sealed record TouchpadReading(bool Supported, bool? Enabled, string DeviceId, string? Error = null);

public static class TouchpadControl
{
    private const string DevicePrefix = @"HID\ELAN06FA&COL03\";
    private const uint CmGetIdListFilterEnumerator = 0x00000001;
    private const uint CmLocateDevNodePhantom = 0x00000001;
    private const uint CrSuccess = 0;
    private const uint DnHasProblem = 0x00000400;

    private static TouchpadReading? _cached;
    private static long _cachedAt;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint bufferLength, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);

    public static void InvalidateCache() => Volatile.Write(ref _cached, null);

    public static TouchpadReading Read()
    {
        var cached = Volatile.Read(ref _cached);
        if (cached is not null && Environment.TickCount64 - Interlocked.Read(ref _cachedAt) < 30000) return cached;

        // Read-only Win32 Configuration Manager query avoids the ~49s cold WMI Win32_PnPEntity scan.
        uint sizeResult = CM_Get_Device_ID_List_SizeW(out uint length, "HID", CmGetIdListFilterEnumerator);
        if (sizeResult != CrSuccess || length == 0)
            return new(false, null, "", $"Could not enumerate HID devices (CM status {sizeResult}).");

        char[] buffer = new char[length];
        uint listResult = CM_Get_Device_ID_ListW("HID", buffer, length, CmGetIdListFilterEnumerator);
        if (listResult != CrSuccess)
            return new(false, null, "", $"Could not read HID device list (CM status {listResult}).");

        string[] matches = new string(buffer)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(id => id.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matches.Length == 0) return new(false, null, "", "Verified ELAN touchpad HID collection was not found.");
        if (matches.Length != 1) return new(false, null, "", $"Expected one ELAN touchpad HID collection; found {matches.Length}.");

        string deviceId = matches[0];
        uint locateResult = CM_Locate_DevNodeW(out uint devInst, deviceId, CmLocateDevNodePhantom);
        if (locateResult != CrSuccess)
            return new(false, null, deviceId, $"Could not locate touchpad device node (CM status {locateResult}).");

        uint statusResult = CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0);
        if (statusResult != CrSuccess)
            return new(false, null, deviceId, $"Could not query touchpad device node status (CM status {statusResult}).");

        int errorCode = (status & DnHasProblem) != 0 ? checked((int)problem) : 0;
        bool enabled = ParseEnabledState(errorCode);
        var reading = new TouchpadReading(true, enabled, deviceId);
        Interlocked.Exchange(ref _cachedAt, Environment.TickCount64);
        Volatile.Write(ref _cached, reading);
        return reading;
    }

    public static bool ParseEnabledState(int configManagerErrorCode) => configManagerErrorCode switch
    {
        0 => true,
        22 => false,
        _ => throw new InvalidOperationException($"Touchpad PnP status is unexpected (ConfigManagerErrorCode={configManagerErrorCode}).")
    };
}
