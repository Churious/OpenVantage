using Microsoft.Win32;
using OpenVantage.State;
namespace OpenVantage.Hardware;
public enum HardwareEventReason { PowerStatusChanged, SystemResumed, DisplayChanged, PeriodicFallback }
public sealed class HardwareEventSignal(HardwareEventReason reason) : EventArgs
{
    public HardwareEventReason Reason { get; } = reason;
}
public sealed class EnergyDrvEventMonitor : IDisposable
{
    private bool _disposed;
    public bool IsKernelEventSubscribed => false;
    public string StatusReason => "FallbackPolling: EnergyDrv 0x831020D4 registration/clear contract is shared and non-isolated (see docs/research/energydrv-events.md); using OS power/display events + adaptive bounded polling.";
    public event EventHandler<HardwareEventSignal>? SignalReceived;
    public EnergyDrvEventMonitor()
    {
        SystemEvents.PowerModeChanged += OnPower;
        SystemEvents.DisplaySettingsChanged += OnDisplay;
        AppLogger.Default.Info(nameof(EnergyDrvEventMonitor), "Started. " + StatusReason);
    }
    private void OnPower(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            AppLogger.Default.Info(nameof(EnergyDrvEventMonitor), "System resume detected.");
            Signal(HardwareEventReason.SystemResumed);
        }
        else if (e.Mode == PowerModes.StatusChange) Signal(HardwareEventReason.PowerStatusChanged);
    }
    private void OnDisplay(object? sender, EventArgs e) => Signal(HardwareEventReason.DisplayChanged);
    public void NotifyPeriodicFallback() => Signal(HardwareEventReason.PeriodicFallback);
    private void Signal(HardwareEventReason reason) { if (!_disposed) SignalReceived?.Invoke(this, new(reason)); }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.PowerModeChanged -= OnPower;
        SystemEvents.DisplaySettingsChanged -= OnDisplay;
        SignalReceived = null;
        AppLogger.Default.Info(nameof(EnergyDrvEventMonitor), "Stopped and disposed.");
    }
}
