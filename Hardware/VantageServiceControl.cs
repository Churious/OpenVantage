using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;

namespace OpenVantage.Hardware;

public sealed record VantageServiceInfo(bool Installed, string Status, string StartMode);

public static class VantageServiceControl
{
    private const string ServiceName = "LenovoVantageService";
    private const string RegistryPath = @"SYSTEM\CurrentControlSet\Services\LenovoVantageService";

    public static VantageServiceInfo ReadInfo()
    {
        using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: false);
        if (key is null) return new(false, "Not installed", "None");

        int start = Convert.ToInt32(key.GetValue("Start") ?? throw new InvalidOperationException("LenovoVantageService Start value was not found."));
        string startMode = start switch { 2 => "Auto", 3 => "Manual", 4 => "Disabled", _ => $"Unknown ({start})" };
        string status;
        try
        {
            using var service = new ServiceController(ServiceName);
            status = service.Status.ToString();
        }
        catch (InvalidOperationException) { status = "Unavailable"; }
        return new(true, status, startMode);
    }

    public static string BuildDisableCommand() => "/c sc.exe stop LenovoVantageService & sc.exe config LenovoVantageService start= disabled";
    public static string BuildEnableCommand() => "/c sc.exe config LenovoVantageService start= auto & sc.exe start LenovoVantageService";

    public static int RunElevatedControl(bool disable)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = disable ? BuildDisableCommand() : BuildEnableCommand(),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("The elevated service control process could not be started.");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return 1223; }
    }
}
