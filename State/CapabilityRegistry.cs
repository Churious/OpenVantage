using OpenVantage.Hardware;

namespace OpenVantage.State;

public enum FeatureSupportState { VerifiedWrite, ReadOnly, UnverifiedWrite, Unknown, Unsupported, TransientFailure }

public sealed record FeatureCapability(string Id, string DisplayName, FeatureSupportState State, string Backend, string Detail);

public static class FeatureIds
{
    public const string ConservationMode = "ConservationMode", RapidCharge = "RapidCharge", NightCharge = "NightCharge",
        AlwaysOnUsb = "AlwaysOnUsb", WindowsPowerMode = "WindowsPowerMode", LenovoThermalMode = "LenovoThermalMode",
        RefreshRate = "RefreshRate", Brightness = "Brightness", KeyboardBacklight = "KeyboardBacklight",
        KeyboardBacklightAutoDim = "KeyboardBacklightAutoDim", KeyboardBacklightReserve = "KeyboardBacklightReserve",
        FnLock = "FnLock", Touchpad = "Touchpad", Camera = "Camera", AdapterPower = "AdapterPower", BatteryDetails = "BatteryDetails";
}

public sealed record FeatureObservation(string Id, string DisplayName, string Backend, string Detail,
    bool CapabilityObserved, bool IsSupported, bool WritePossible, bool IsVerified, string VerificationFeature = "");

public sealed class CapabilityRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, FeatureCapability> _items = new(StringComparer.OrdinalIgnoreCase);

    public void Update(FeatureCapability capability)
    {
        ArgumentNullException.ThrowIfNull(capability);
        lock (_gate) _items[capability.Id] = capability;
    }
    public FeatureCapability? Get(string id) { lock (_gate) return _items.GetValueOrDefault(id); }
    public IReadOnlyDictionary<string, FeatureCapability> Snapshot() { lock (_gate) return new Dictionary<string, FeatureCapability>(_items, StringComparer.OrdinalIgnoreCase); }
    public bool CanWrite(string id) => Get(id)?.State == FeatureSupportState.VerifiedWrite;
    public bool IsVisibleReadOnly(string id) => Get(id)?.State is FeatureSupportState.ReadOnly or FeatureSupportState.VerifiedWrite;

    public static IReadOnlyList<FeatureCapability> EvaluateModelScoped(bool isTargetIdentity, IEnumerable<FeatureObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);
        return observations.Select(o =>
        {
            FeatureSupportState state = !o.CapabilityObserved ? FeatureSupportState.Unknown
                : !o.IsSupported ? FeatureSupportState.Unsupported
                : o.WritePossible && isTargetIdentity && o.IsVerified ? FeatureSupportState.VerifiedWrite
                : o.WritePossible ? FeatureSupportState.UnverifiedWrite : FeatureSupportState.ReadOnly;
            string detail = state == FeatureSupportState.VerifiedWrite ? o.Detail
                : o.WritePossible && !isTargetIdentity ? $"{o.Detail} Write support is not assumed for this model."
                : o.WritePossible && !o.IsVerified ? $"{o.Detail} A passing hardware verification record is required." : o.Detail;
            return new FeatureCapability(o.Id, o.DisplayName, state, o.Backend, detail);
        }).ToArray();
    }

    public static IReadOnlyList<FeatureCapability> EvaluateModelScoped(string manufacturer, string model, string bios, IEnumerable<FeatureObservation> observations) =>
        EvaluateModelScoped(HardwareVerificationService.IsTargetIdentity(manufacturer, model, bios), observations);
}
