using Microsoft.Win32;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace OpenVantage.Hardware;

public enum LenovoThermalMode { Intelligent = 1, BatterySaving = 2, ExtremePerformance = 3 }
public sealed record ThermalModeReading(bool Supported, LenovoThermalMode? Mode, int RawSetting, int Capability, int DispatcherVersion, string? Error = null);

public static class ThermalModeControl
{
    private const string ServiceName = "LenovoProcessManagement";
    private const string RegistryPath = @"SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider";

    public static ThermalModeReading Read()
    {
        try
        {
            using var service = new ServiceController(ServiceName);
            if (service.Status != ServiceControllerStatus.Running)
                return new(false, null, 0, 0, 0, $"{ServiceName} service is not running.");
        }
        catch (InvalidOperationException ex) { return new(false, null, 0, 0, 0, $"{ServiceName} service is unavailable: {ex.Message}"); }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: false);
            if (key is null) return new(false, null, 0, 0, 0, "Lenovo PowerSlider registry key was not found.");
            int version = ReadInt(key, "Version");
            int capability = ReadInt(key, "ITS_FN_Capability");
            object? setting = key.GetValue("ITS_CurrentSetting") ?? key.GetValue("ITS_CurrentSettingV");
            if (setting is null) return new(false, null, 0, capability, version, "Neither ITS_CurrentSetting nor ITS_CurrentSettingV was found.");
            int raw = Convert.ToInt32(setting);
            if (version < 0x2000) return new(false, null, raw, capability, version, $"Unsupported Lenovo dispatcher version 0x{version:X}.");
            return new(true, ParseRawSetting(raw), raw, capability, version,
                ParseRawSetting(raw) is null ? $"Unknown ITS current setting {raw}; no mode mapping is defined." : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or InvalidCastException or OverflowException or InvalidOperationException)
        { return new(false, null, 0, 0, 0, $"Could not read Lenovo PowerSlider state: {ex.Message}"); }
    }

    private static int ReadInt(RegistryKey key, string name) => Convert.ToInt32(key.GetValue(name) ?? throw new InvalidOperationException($"{name} registry value was not found."));

    public static LenovoThermalMode? ParseRawSetting(int raw) => raw switch
    {
        0 => LenovoThermalMode.Intelligent,
        1 => LenovoThermalMode.BatterySaving,
        3 => LenovoThermalMode.ExtremePerformance,
        _ => null
    };

    public static int ControlCodeFor(LenovoThermalMode mode) => mode switch
    {
        LenovoThermalMode.Intelligent => 163,
        LenovoThermalMode.BatterySaving => 164,
        LenovoThermalMode.ExtremePerformance => 165,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static ThermalModeReading Set(LenovoThermalMode mode)
    {
        ThermalModeReading current = Read();
        if (!current.Supported) throw new NotSupportedException(current.Error ?? "Thermal mode control is unavailable.");
        if (current.Mode == mode) return current;
        int code = ControlCodeFor(mode);
        IntPtr manager = OpenSCManagerW(null, null, 0x0001);
        if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            IntPtr service = OpenServiceW(manager, ServiceName, 0x0100 | 0x0004);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!ControlService(service, code, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }

        ThermalModeReading actual = current;
        for (int attempt = 0; attempt < 15; attempt++)
        {
            Thread.Sleep(100);
            actual = Read();
            if (actual.Supported && actual.Mode == mode) return actual;
        }
        throw new InvalidOperationException($"Thermal mode request {mode} (control code {code}) was not confirmed; last raw setting={actual.RawSetting}, mode={actual.Mode?.ToString() ?? "unknown"}.");
    }

    [StructLayout(LayoutKind.Sequential)] private struct ServiceStatus
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }
    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManagerW(string? machine, string? database, int access);
    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenServiceW(IntPtr manager, string name, int access);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ControlService(IntPtr service, int control, out ServiceStatus status);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseServiceHandle(IntPtr handle);
}
