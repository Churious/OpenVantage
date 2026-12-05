using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenVantage.Hardware;

public sealed class LenovoUpdateItem : INotifyPropertyChanged
{
    private string _comparison = "버전 비교 불가";
    private string _detail = "";
    private double _progress;
    private bool _busy;
    private string? _localPath;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";
    public string Version { get; init; } = "";
    public string ReleaseDate { get; init; } = "";
    public string FileUrl { get; init; } = "";
    public long FileSize { get; init; }
    public string InstallerSha256 { get; init; } = "";
    public string? HardwareId { get; init; }
    public bool IsBios { get; init; }
    public string Comparison { get => _comparison; set => Set(ref _comparison, value); }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) PropertyChanged?.Invoke(this, new(nameof(CanStartDownload))); } }
    public string? LocalPath { get => _localPath; set { if (Set(ref _localPath, value)) PropertyChanged?.Invoke(this, new(nameof(IsDownloaded))); } }
    public bool IsDownloaded => LocalPath is not null;
    public bool CanDownload => FileUrl.Length > 0 && InstallerSha256.Length == 64 && InstallerSha256.All(Uri.IsHexDigit);
    public bool CanStartDownload => CanDownload && !IsBusy;
    public string FileSizeText => FileSize > 0 ? $"{FileSize / 1_048_576d:F1} MB" : "크기 정보 없음";
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
        return true;
    }
}

public static class LenovoUpdates
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(45) };
    private const int MaxXmlBytes = 8 * 1024 * 1024;
    private static readonly Regex Sha256Pattern = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    public static async Task<IReadOnlyList<LenovoUpdateItem>> CheckAsync(string model, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!Regex.IsMatch(model, "^[A-Za-z0-9_-]{1,20}$")) throw new ArgumentException("Invalid machine model identifier.", nameof(model));
        string catalogUrl = $"https://download.lenovo.com/catalog/{Uri.EscapeDataString(model)}_Win11.xml";
        progress?.Report("Lenovo catalog 다운로드 중...");
        using var catalogResponse = await Client.GetAsync(catalogUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        catalogResponse.EnsureSuccessStatusCode();
        await using var catalogStream = await catalogResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        XDocument catalog = await XDocument.LoadAsync(catalogStream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var entries = catalog.Descendants().Where(e => e.Name.LocalName.Equals("package", StringComparison.OrdinalIgnoreCase))
            .Select(e => new CatalogEntry(Value(e, "location"), Value(e, "category"), ValueSha256(e)))
            .Where(e => Uri.TryCreate(e.Location, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("download.lenovo.com", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        string installedBios = await Task.Run(ReadBiosVersion, cancellationToken).ConfigureAwait(false);
        var installedDrivers = await Task.Run(ReadInstalledDrivers, cancellationToken).ConfigureAwait(false);
        var items = new LenovoUpdateItem?[entries.Length];
        using var semaphore = new SemaphoreSlim(4, 4);
        int completed = 0;
        var tasks = entries.Select(async (entry, index) =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                progress?.Report($"업데이트 설명 확인 중... {Interlocked.Increment(ref completed)}/{entries.Length}");
                items[index] = await ReadDescriptorAsync(entry, installedBios, installedDrivers, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                items[index] = new LenovoUpdateItem { Title = entry.Category.Length > 0 ? entry.Category : "Lenovo package", Category = entry.Category, Comparison = "버전 비교 불가", Detail = $"메타데이터 확인 실패: {ex.Message}" };
            }
            finally { semaphore.Release(); }
        }).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return items.Where(x => x is not null).Select(x => x!).ToArray();
    }

    private static async Task<LenovoUpdateItem> ReadDescriptorAsync(CatalogEntry entry, string installedBios, IReadOnlyDictionary<string, string> installedDrivers, CancellationToken token)
    {
        if (!Sha256Pattern.IsMatch(entry.Checksum)) throw new InvalidDataException("Catalog descriptor SHA-256 is missing or invalid; descriptor was not fetched.");
        using var response = await Client.GetAsync(entry.Location, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[32 * 1024];
        while (true)
        {
            int read = await input.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaxXmlBytes) throw new InvalidDataException("Descriptor XML exceeds the size limit.");
            buffer.Write(chunk, 0, read);
        }
        byte[] bytes = buffer.ToArray();
        string checksum = Convert.ToHexString(SHA256.HashData(bytes));
        if (!checksum.Equals(entry.Checksum, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Descriptor SHA-256 does not match the catalog.");
        buffer.Position = 0;
        XDocument xml = await XDocument.LoadAsync(buffer, LoadOptions.None, token).ConfigureAwait(false);
        XElement? package = xml.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals("Package", StringComparison.OrdinalIgnoreCase));
        if (package is null) throw new InvalidDataException("Package element is missing.");

        string title = package.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals("Title", StringComparison.OrdinalIgnoreCase))?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("Desc", StringComparison.OrdinalIgnoreCase))?.Value
            ?? package.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals("Title", StringComparison.OrdinalIgnoreCase))?.Value
            ?? package.Attribute("id")?.Value ?? "Lenovo package";
        string version = package.Attribute("version")?.Value ?? FindValue(package, "Version") ?? "";
        string release = FindValue(package, "ReleaseDate") ?? "";
        string? hardwareId = package.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals("HardwareID", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
        XElement? installerFile = package.Descendants().FirstOrDefault(file =>
            file.Name.LocalName.Equals("File", StringComparison.OrdinalIgnoreCase)
            && file.Ancestors().Any(parent => parent.Name.LocalName.Equals("Installer", StringComparison.OrdinalIgnoreCase))
            && !string.IsNullOrWhiteSpace(FindValue(file, "Name")));
        string? fileName = installerFile is null ? null : FindValue(installerFile, "Name");
        string sha = installerFile is null ? "" : FindValue(installerFile, "CRC") ?? "";
        long size = installerFile is not null && long.TryParse(FindValue(installerFile, "Size"), out long parsedSize) ? parsedSize : 0;
        bool bios = entry.Category.Contains("BIOS", StringComparison.OrdinalIgnoreCase) || title.Contains("BIOS", StringComparison.OrdinalIgnoreCase);
        string comparison = "버전 비교 불가";
        string detail = "";
        if (!bios && !string.IsNullOrWhiteSpace(hardwareId) && installedDrivers.TryGetValue(hardwareId, out string? current) && Version.TryParse(NormalizeVersion(version), out var target) && Version.TryParse(NormalizeVersion(current), out var installed))
        {
            comparison = target > installed ? "업데이트 가능" : "최신";
            detail = $"설치된 드라이버 {installed}";
        }
        else if (bios && TryBiosVersion(version, out string targetFamily, out int targetBios) && TryBiosVersion(installedBios, out string currentFamily, out int currentBios) && targetFamily.Equals(currentFamily, StringComparison.OrdinalIgnoreCase))
        {
            comparison = targetBios > currentBios ? "업데이트 가능" : "최신";
            detail = $"현재 BIOS {installedBios}";
        }
        else if (bios) detail = $"현재 BIOS {installedBios} · 버전 비교 불가";
        Uri descriptorUri = new(entry.Location);
        string fileUrl = string.IsNullOrWhiteSpace(fileName) ? "" : new Uri(descriptorUri, Uri.EscapeDataString(fileName)).AbsoluteUri;
        if (string.IsNullOrWhiteSpace(fileUrl) || !Sha256Pattern.IsMatch(sha)) detail = string.Join(" · ", new[] { detail, "설치 파일 또는 SHA-256 정보가 없어 다운로드할 수 없습니다." }.Where(s => s.Length > 0));
        return new LenovoUpdateItem { Title = title.Trim(), Category = entry.Category, Version = version, ReleaseDate = release, FileUrl = fileUrl, FileSize = size, InstallerSha256 = sha, HardwareId = hardwareId, IsBios = bios, Comparison = comparison, Detail = detail };
    }

    public static async Task<string> DownloadAsync(LenovoUpdateItem item, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (item.FileUrl.Length == 0 || !Sha256Pattern.IsMatch(item.InstallerSha256)) throw new InvalidOperationException("This package has no verified installer URL and SHA-256.");
        var target = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            string folderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "Downloads");
            Directory.CreateDirectory(folderPath);
            string name = Path.GetFileName(new Uri(item.FileUrl).LocalPath);
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Invalid installer file name.");
            return Path.Combine(folderPath, name);
        }, cancellationToken).ConfigureAwait(false);
        string destination = target;
        string partial = destination + ".download";
        try
        {
            using var response = await Client.GetAsync(item.FileUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                while (true)
                {
                    int count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (count == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    received += count;
                    if (item.FileSize > 0 && received > item.FileSize) throw new InvalidDataException("Installer exceeded the size declared in its descriptor.");
                    if (total is > 0) progress?.Report(Math.Clamp(received * 100d / total.Value, 0, 100));
                }
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            if (item.FileSize > 0 && new FileInfo(partial).Length != item.FileSize) throw new InvalidDataException("Installer size does not match its descriptor.");
            await using var verifyStream = File.OpenRead(partial);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false));
            if (!actual.Equals(item.InstallerSha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Installer SHA-256 mismatch; downloaded file rejected.");
            File.Move(partial, destination, overwrite: true);
            item.LocalPath = destination;
            progress?.Report(100);
            return destination;
        }
        catch
        {
            if (File.Exists(partial)) File.Delete(partial);
            if (File.Exists(destination) && item.LocalPath != destination) File.Delete(destination);
            throw;
        }
    }

    public static void LaunchDriverInstaller(LenovoUpdateItem item)
    {
        if (item.IsBios) throw new InvalidOperationException("BIOS installers require explicit interactive confirmation.");
        if (!item.IsDownloaded || item.LocalPath is null) throw new InvalidOperationException("Download and verify the installer first.");
        Process.Start(new ProcessStartInfo(item.LocalPath) { UseShellExecute = true });
    }

    public static void OpenDownloadsFolder()
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "Downloads");
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private static string ReadBiosVersion()
    {
        using var searcher = new ManagementObjectSearcher("root\\CIMV2", "SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
        using var rows = searcher.Get();
        return rows.Cast<ManagementObject>().Select(o => Convert.ToString(o["SMBIOSBIOSVersion"])).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
    }

    private static Dictionary<string, string> ReadInstalledDrivers()
    {
        var versionsByHardwareId = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        using var searcher = new ManagementObjectSearcher("root\\CIMV2", "SELECT HardwareID, DriverVersion FROM Win32_PnPSignedDriver");
        using var rows = searcher.Get();
        foreach (ManagementObject row in rows)
        {
            string version = Convert.ToString(row["DriverVersion"]) ?? "";
            if (row["HardwareID"] is not Array ids) continue;
            foreach (object id in ids)
            {
                string hardwareId = Convert.ToString(id) ?? "";
                if (hardwareId.Length == 0 || version.Length == 0) continue;
                if (!versionsByHardwareId.TryGetValue(hardwareId, out var versions)) versionsByHardwareId.Add(hardwareId, versions = new(StringComparer.OrdinalIgnoreCase));
                versions.Add(version);
            }
        }
        return versionsByHardwareId.Where(pair => pair.Value.Count == 1).ToDictionary(pair => pair.Key, pair => pair.Value.Single(), StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryBiosVersion(string value, out string family, out int number)
    {
        var match = Regex.Match(value, "^([A-Za-z]{2,})(\\d+)", RegexOptions.CultureInvariant);
        family = match.Groups[1].Value;
        return int.TryParse(match.Groups[2].Value, out number);
    }

    private static string NormalizeVersion(string value) => value.Trim().TrimEnd('^', '*').Trim();
    private static string? FindValue(XElement parent, string localName) => parent.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
    private static string Value(XElement parent, string localName) => parent.DescendantsAndSelf().FirstOrDefault(x => x.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
    private static string ValueSha256(XElement package) => package.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals("checksum", StringComparison.OrdinalIgnoreCase) && string.Equals(x.Attribute("type")?.Value, "sha256", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
    private sealed record CatalogEntry(string Location, string Category, string Checksum);
}
