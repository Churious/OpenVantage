using System.Runtime.InteropServices;

namespace OpenVantage.Hardware;

public enum PowerMode { Battery, Balanced, Performance }

public static class PowerModeControl
{
    private static readonly Guid Battery = new("961CC777-2547-4F9D-8174-7D86181B8A7A");
    private static readonly Guid Balanced = Guid.Empty;
    private static readonly Guid Performance = new("DED574B5-45A0-4F42-8737-46345C09C238");

    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(ref Guid scheme);
    public static PowerMode Get()
    {
        uint result = PowerGetEffectiveOverlayScheme(out Guid current);
        if (result != 0) throw new InvalidOperationException($"PowerGetEffectiveOverlayScheme failed with code {result}.");
        if (current == Battery) return PowerMode.Battery;
        if (current == Balanced) return PowerMode.Balanced;
        if (current == Performance) return PowerMode.Performance;
        throw new NotSupportedException($"Unknown Windows power overlay scheme: {current}.");
    }
    public static void Set(PowerMode mode)
    {
        Guid scheme = mode switch { PowerMode.Battery => Battery, PowerMode.Balanced => Balanced, PowerMode.Performance => Performance, _ => throw new ArgumentOutOfRangeException(nameof(mode)) };
        uint result = PowerSetActiveOverlayScheme(ref scheme);
        if (result != 0) throw new InvalidOperationException($"PowerSetActiveOverlayScheme failed with code {result}.");
        PowerMode actual = Get();
        if (actual != mode) throw new InvalidOperationException($"Power mode readback was {actual}; expected {mode}.");
    }
}
