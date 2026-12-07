using OpenVantage.Localization;

namespace OpenVantage.State;

public enum BatteryEtaStatus { InsufficientData, Discharging, Charging, ConservationActive, Idle, InvalidData }
public sealed record BatteryPowerEstimate(double? SmoothedChargeWatts, double? SmoothedDischargeWatts,
    TimeSpan? EstimatedRemaining, TimeSpan? EstimatedTimeToFull, int SampleCount, bool HasSufficientSamples, string ModeLabel)
{
    public BatteryEtaStatus Status { get; init; } = BatteryEtaStatus.InsufficientData;
    public string FormatEta() => Status switch
    {
        BatteryEtaStatus.ConservationActive => "",
        _ when EstimatedRemaining is TimeSpan remaining => LocalizationManager.Format("Str_Battery_EtaRemaining", FormatDuration(remaining)),
        _ when EstimatedTimeToFull is TimeSpan full => LocalizationManager.Format("Str_Battery_EtaToFull", FormatDuration(full)),
        _ => ""
    };
    private static string FormatDuration(TimeSpan value) => value.TotalHours >= 1
        ? LocalizationManager.Format("Str_Duration_HoursMinutes", (int)value.TotalHours, value.Minutes)
        : LocalizationManager.Format("Str_Duration_Minutes", Math.Max(1, value.Minutes));
}

public sealed class BatteryPowerEstimator
{
    public const double MinValidWatts = 0.5;
    public const int MinSamples = 3;
    private readonly object _gate = new();
    private readonly Queue<(DateTimeOffset At, double Watts)> _charge = new(), _discharge = new();
    private readonly Func<DateTimeOffset> _clock;
    private (bool Online, bool Charging, bool Discharging, bool Conservation)? _state;

    public BatteryPowerEstimator(Func<DateTimeOffset>? clock = null) => _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public BatteryPowerEstimate AddSample(bool powerOnline, bool charging, bool discharging, bool conservationEnabled,
        double chargeWatts, double dischargeWatts, double remainingMWh, double fullCapacityMWh, DateTimeOffset? timestamp = null)
    {
        lock (_gate)
        {
            var state = (powerOnline, charging, discharging, conservationEnabled);
            if (_state is not null && _state.Value != state) { _charge.Clear(); _discharge.Clear(); }
            _state = state;
            DateTimeOffset now = timestamp ?? _clock();
            Prune(now);
            if (!double.IsFinite(remainingMWh) || !double.IsFinite(fullCapacityMWh) || remainingMWh < 0 || fullCapacityMWh <= 0 || remainingMWh > fullCapacityMWh)
                return Build(null, null, null, null, BatteryEtaStatus.InvalidData, "상태 확인 불가");

            if (!powerOnline && discharging && !charging && ValidPower(dischargeWatts)) Add(_discharge, now, dischargeWatts);
            if (powerOnline && charging && ValidPower(chargeWatts)) Add(_charge, now, chargeWatts);
            Prune(now);
            double? d = Average(_discharge), c = Average(_charge);
            if (powerOnline && charging && conservationEnabled)
                return Build(c, d, null, null, BatteryEtaStatus.ConservationActive, "보존 모드");
            if (!powerOnline && discharging)
            {
                TimeSpan? eta = _discharge.Count >= MinSamples && d is double dischargeAverage && dischargeAverage > 0 ? Cap(TimeSpan.FromHours((remainingMWh / 1000d) / dischargeAverage)) : null;
                return Build(c, d, eta, null, eta is null ? BatteryEtaStatus.InsufficientData : BatteryEtaStatus.Discharging, eta is null ? "방전 시간 계산 중" : "방전 중");
            }
            if (powerOnline && charging)
            {
                TimeSpan? eta = _charge.Count >= MinSamples && c is double chargeAverage && chargeAverage > 0 && fullCapacityMWh > remainingMWh ? Cap(TimeSpan.FromHours(((fullCapacityMWh - remainingMWh) / 1000d) / chargeAverage)) : null;
                return Build(c, d, null, eta, eta is null ? BatteryEtaStatus.InsufficientData : BatteryEtaStatus.Charging, eta is null ? "충전 시간 계산 중" : "충전 중");
            }
            return Build(c, d, null, null, BatteryEtaStatus.Idle, "대기 중");
        }
    }

    public BatteryPowerEstimate Update(bool powerOnline, bool charging, bool discharging, bool conservationEnabled,
        double chargeWatts, double dischargeWatts, double remainingMWh, double fullCapacityMWh) =>
        AddSample(powerOnline, charging, discharging, conservationEnabled, chargeWatts, dischargeWatts, remainingMWh, fullCapacityMWh);

    private static bool ValidPower(double watts) => double.IsFinite(watts) && watts >= MinValidWatts && watts <= 1000;
    private void Add(Queue<(DateTimeOffset At, double Watts)> q, DateTimeOffset at, double watts)
    {
        if (q.Count > 0 && Math.Abs(watts - q.Last().Watts) > Math.Max(10, q.Last().Watts * 4)) return;
        q.Enqueue((at, watts)); while (q.Count > 12) q.Dequeue();
    }
    private void Prune(DateTimeOffset now) { while (_charge.Count > 0 && now - _charge.Peek().At > TimeSpan.FromSeconds(90)) _charge.Dequeue(); while (_discharge.Count > 0 && now - _discharge.Peek().At > TimeSpan.FromSeconds(90)) _discharge.Dequeue(); }
    private static double? Average(Queue<(DateTimeOffset At, double Watts)> q) => q.Count == 0 ? null : q.Average(s => s.Watts);
    private static TimeSpan? Cap(TimeSpan eta) => eta > TimeSpan.FromHours(48) || eta < TimeSpan.Zero ? null : eta;
    private BatteryPowerEstimate Build(double? c, double? d, TimeSpan? remaining, TimeSpan? full, BatteryEtaStatus status, string label) =>
        new(c, d, remaining, full, Math.Max(_charge.Count, _discharge.Count), _charge.Count >= MinSamples || _discharge.Count >= MinSamples, label) { Status = status };
}
