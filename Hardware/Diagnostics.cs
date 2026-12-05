using System.Management;
using System.IO;
using System.Media;
using System.Text;

namespace OpenVantage.Hardware;

public sealed record PhysicalDiskDiagnostic(string Model, string MediaType, string Capacity, string Health, string OperationalStatus, string? Temperature, string? Wear);
public sealed record PnpErrorDiagnostic(string Name, string ErrorCode);
public sealed record DiagnosticsResult(IReadOnlyList<PhysicalDiskDiagnostic> Disks, IReadOnlyList<PnpErrorDiagnostic> DeviceErrors, string? ReliabilityNote);

public static class Diagnostics
{
    public static Task<DiagnosticsResult> RunAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Run(cancellationToken), cancellationToken);

    public static Task PlayStereoTestAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = CreateStereoWave();
        using var player = new SoundPlayer(stream);
        player.Load();
        cancellationToken.ThrowIfCancellationRequested();
        player.PlaySync();
    }, cancellationToken);

    private static MemoryStream CreateStereoWave()
    {
        const int sampleRate = 22050;
        const int segmentMilliseconds = 450;
        int frames = sampleRate * segmentMilliseconds / 1000;
        const int bytesPerSample = 2;
        int dataBytes = frames * 2 * bytesPerSample * 2;
        var stream = new MemoryStream(44 + dataBytes);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2 * bytesPerSample);
        writer.Write((short)(2 * bytesPerSample));
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytes);
        WriteTone(writer, frames, sampleRate, left: true);
        WriteTone(writer, frames, sampleRate, left: false);
        writer.Flush();
        stream.Position = 0;
        return stream;
    }

    private static void WriteTone(BinaryWriter writer, int frames, int sampleRate, bool left)
    {
        const double frequency = 440;
        const double amplitude = 0.075;
        for (int i = 0; i < frames; i++)
        {
            double edge = Math.Min(1d, Math.Min(i / 300d, (frames - i - 1) / 300d));
            short sample = (short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * amplitude * Math.Max(0, edge) * short.MaxValue);
            writer.Write(left ? sample : (short)0);
            writer.Write(left ? (short)0 : sample);
        }
    }

    private static DiagnosticsResult Run(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var disks = new List<PhysicalDiskDiagnostic>();
        var diskIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using (var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName, MediaType, HealthStatus, OperationalStatus, Size FROM MSFT_PhysicalDisk"))
        using (var rows = searcher.Get())
        {
            foreach (ManagementObject row in rows)
            {
                token.ThrowIfCancellationRequested();
                string id = Convert.ToString(row["DeviceId"]) ?? "";
                ulong size = TryUInt64(row["Size"]);
                diskIds[id] = disks.Count;
                disks.Add(new PhysicalDiskDiagnostic(
                    Convert.ToString(row["FriendlyName"]) ?? "Unknown",
                    MediaTypeLabel(row["MediaType"]),
                    size > 0 ? $"{size / 1_073_741_824d:F1} GB" : "용량 조회 불가",
                    HealthLabel(row["HealthStatus"]),
                    OperationalLabel(row["OperationalStatus"]), null, null));
            }
        }

        string? reliabilityNote = null;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, Temperature, Wear FROM MSFT_StorageReliabilityCounter");
            using var rows = searcher.Get();
            foreach (ManagementObject row in rows)
            {
                token.ThrowIfCancellationRequested();
                string id = Convert.ToString(row["DeviceId"]) ?? "";
                if (!diskIds.TryGetValue(id, out int index)) continue;
                string? temperature = TryUInt64(row["Temperature"]) is ulong temp && temp > 0 ? $"{temp} °C" : null;
                string? wear = TryUInt64(row["Wear"]) is ulong percent && percent <= 100 ? $"{percent}%" : null;
                disks[index] = disks[index] with { Temperature = temperature, Wear = wear };
            }
        }
        catch (ManagementException ex)
        {
            reliabilityNote = $"OS SMART temperature/wear unavailable: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            reliabilityNote = $"OS SMART temperature/wear unavailable: {ex.Message}";
        }

        token.ThrowIfCancellationRequested();
        var errors = new List<PnpErrorDiagnostic>();
        using (var searcher = new ManagementObjectSearcher("root\\CIMV2", "SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
        using (var rows = searcher.Get())
        {
            foreach (ManagementObject row in rows)
            {
                token.ThrowIfCancellationRequested();
                errors.Add(new PnpErrorDiagnostic(Convert.ToString(row["Name"]) ?? "Unknown device", Convert.ToString(row["ConfigManagerErrorCode"]) ?? "Unknown"));
            }
        }

        return new DiagnosticsResult(disks, errors, reliabilityNote);
    }

    private static ulong TryUInt64(object? value)
    {
        try { return value is null ? 0 : Convert.ToUInt64(value); }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { return 0; }
    }

    private static string MediaTypeLabel(object? value) => TryUInt64(value) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", 0 => "Unknown", var n => $"Unknown ({n})" };
    private static string HealthLabel(object? value) => TryUInt64(value) switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", var n => $"Unknown ({n})" };
    private static string OperationalLabel(object? value)
    {
        var codes = value as Array ?? (value is null ? Array.Empty<object>() : new[] { value });
        if (codes.Length == 0) return "Unknown";
        return string.Join(", ", codes.Cast<object>().Select(v => TryUInt64(v) switch { 2 => "OK", 3 => "Degraded", 4 => "Stressed", 5 => "Predictive failure", 6 => "Error", 7 => "Non-recoverable error", 8 => "Starting", 9 => "Stopping", 10 => "Stopped", 11 => "In service", 12 => "No contact", 13 => "Lost communication", 14 => "Aborted", 15 => "Dormant", 17 => "Completed", var n => $"Unknown ({n})" }));
    }
}
