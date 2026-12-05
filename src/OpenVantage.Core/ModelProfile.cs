using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenVantage.Core;

public enum CoreCapabilityState
{
    VerifiedReadWrite,
    VerifiedReadOnly,
    RequiresElevation,
    UnverifiedWrite,
    UnsupportedOnHardware,
    UnavailableTransient
}

public sealed record ModelPlatformSupport(
    [property: JsonPropertyName("windows")] bool Windows,
    [property: JsonPropertyName("linux")] bool Linux);

public sealed record ModelFeatureEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("backend")] string Backend,
    [property: JsonPropertyName("verifiedEvidence")] string? VerifiedEvidence = null,
    [property: JsonPropertyName("notes")] string? Notes = null);

public sealed record ModelProfile(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("modelPrefixes")] List<string> ModelPrefixes,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("biosTested")] string? BiosTested,
    [property: JsonPropertyName("maintainerTier")] string MaintainerTier,
    [property: JsonPropertyName("platforms")] ModelPlatformSupport Platforms,
    [property: JsonPropertyName("features")] List<ModelFeatureEntry> Features,
    [property: JsonPropertyName("notes")] string? Notes = null);

public sealed record ModelProfileValidationResult(
    string FilePath,
    ModelProfile? Profile,
    IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0 && Profile is not null;
}

public static class ModelProfileLoader
{
    private static readonly Regex SlugPattern = new("^[a-z0-9-]+$", RegexOptions.Compiled);
    private static readonly HashSet<string> ValidTiers = new(StringComparer.Ordinal) { "primary", "community", "experimental" };
    private static readonly HashSet<string> ValidPlatforms = new(StringComparer.Ordinal) { "windows", "linux", "both" };
    private static readonly HashSet<string> ValidStates = new(Enum.GetNames<CoreCapabilityState>(), StringComparer.Ordinal);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    public static ModelProfileValidationResult LoadAndValidateFile(string path)
    {
        var errors = new List<string>();
        if (!File.Exists(path))
        {
            errors.Add($"Profile file not found: {path}");
            return new ModelProfileValidationResult(path, null, errors);
        }

        ModelProfile? profile;
        try
        {
            string json = File.ReadAllText(path);
            profile = JsonSerializer.Deserialize<ModelProfile>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            errors.Add($"Failed to parse JSON: {ex.Message}");
            return new ModelProfileValidationResult(path, null, errors);
        }

        if (profile is null)
        {
            errors.Add("Profile JSON deserialized to null.");
            return new ModelProfileValidationResult(path, null, errors);
        }

        Validate(profile, errors);
        return new ModelProfileValidationResult(path, profile, errors);
    }

    public static IReadOnlyList<ModelProfileValidationResult> ValidateDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return [new ModelProfileValidationResult(directoryPath, null, [$"Directory not found: {directoryPath}"])];
        }

        string[] files = Directory.GetFiles(directoryPath, "*.json", SearchOption.TopDirectoryOnly)
            .Where(f => !string.Equals(Path.GetFileName(f), "schema.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (files.Length == 0)
        {
            return [new ModelProfileValidationResult(directoryPath, null, ["No model profile JSON files found."])];
        }

        var results = new List<ModelProfileValidationResult>(files.Length);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            ModelProfileValidationResult item = LoadAndValidateFile(file);
            if (item.Profile is not null && !string.IsNullOrWhiteSpace(item.Profile.Id))
            {
                if (!seenIds.Add(item.Profile.Id))
                {
                    var dupErrors = item.Errors.Concat([$"Duplicate profile id '{item.Profile.Id}'."]).ToList();
                    item = item with { Errors = dupErrors };
                }
            }
            results.Add(item);
        }

        return results;
    }

    public static ModelProfile? FindByModel(IEnumerable<ModelProfile> profiles, string? machineModel)
    {
        if (string.IsNullOrWhiteSpace(machineModel))
            return null;

        string normalized = machineModel.Trim();
        return profiles.FirstOrDefault(p =>
            p.ModelPrefixes.Any(prefix =>
                !string.IsNullOrWhiteSpace(prefix)
                && normalized.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    private static void Validate(ModelProfile profile, List<string> errors)
    {
        if (profile.SchemaVersion != 1)
            errors.Add($"schemaVersion must be 1 (got {profile.SchemaVersion}).");

        if (string.IsNullOrWhiteSpace(profile.Id) || !SlugPattern.IsMatch(profile.Id))
            errors.Add("id must be a non-empty lowercase kebab-case slug (a-z, 0-9, -).");

        if (profile.ModelPrefixes is null || profile.ModelPrefixes.Count == 0
            || profile.ModelPrefixes.Any(p => string.IsNullOrWhiteSpace(p) || p.Trim().Length < 2))
            errors.Add("modelPrefixes must contain at least one non-empty model prefix (length >= 2).");

        if (string.IsNullOrWhiteSpace(profile.DisplayName) || profile.DisplayName.Trim().Length < 3)
            errors.Add("displayName must be at least 3 characters.");

        if (string.IsNullOrWhiteSpace(profile.MaintainerTier) || !ValidTiers.Contains(profile.MaintainerTier))
            errors.Add($"maintainerTier must be one of: {string.Join(", ", ValidTiers)}.");

        if (profile.Platforms is null || (!profile.Platforms.Windows && !profile.Platforms.Linux))
            errors.Add("platforms must enable at least one of windows or linux.");

        if (profile.Features is null || profile.Features.Count == 0)
        {
            errors.Add("features must contain at least one feature entry.");
            return;
        }

        var seenFeatureKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < profile.Features.Count; i++)
        {
            ModelFeatureEntry f = profile.Features[i];
            string prefix = $"features[{i}] ({f.Id ?? "unnamed"})";

            if (string.IsNullOrWhiteSpace(f.Id) || f.Id.Trim().Length < 2)
                errors.Add($"{prefix}: id is required.");

            if (string.IsNullOrWhiteSpace(f.Platform) || !ValidPlatforms.Contains(f.Platform))
                errors.Add($"{prefix}: platform must be windows, linux, or both.");

            if (string.IsNullOrWhiteSpace(f.State) || !ValidStates.Contains(f.State))
                errors.Add($"{prefix}: state '{f.State}' is not a valid capability state.");

            if (string.IsNullOrWhiteSpace(f.Backend) || f.Backend.Trim().Length < 2)
                errors.Add($"{prefix}: backend description is required.");

            if (string.Equals(f.State, nameof(CoreCapabilityState.VerifiedReadWrite), StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(f.VerifiedEvidence))
            {
                errors.Add($"{prefix}: VerifiedReadWrite requires non-empty verifiedEvidence documenting real readback verification.");
            }

            if (!string.IsNullOrWhiteSpace(f.Id) && !string.IsNullOrWhiteSpace(f.Platform))
            {
                string key = $"{f.Platform}:{f.Id}";
                if (!seenFeatureKeys.Add(key))
                    errors.Add($"{prefix}: duplicate feature id '{f.Id}' for platform '{f.Platform}'.");
            }
        }
    }
}
