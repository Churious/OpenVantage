using System.Collections;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Xml.Linq;
using OpenVantage.State;

namespace OpenVantage.Localization;

public static class LocalizationManager
{
    private const string FallbackMarkerKey = "__OpenVantageStringsFallback";
    private const string ActiveMarkerKey = "__OpenVantageStringsActive";

    private static readonly object Gate = new();
    private static Dictionary<string, string> _englishFallback = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _activeStrings = new(StringComparer.Ordinal);
    private static AppLanguage _configuredLanguage = AppLanguage.System;
    private static string _activeCultureCode = "en";
    private static bool _initialized;

    public static event EventHandler? LanguageChanged;

    public static AppLanguage ConfiguredLanguage
    {
        get { lock (Gate) return _configuredLanguage; }
    }

    public static string ActiveCultureCode
    {
        get { lock (Gate) return _activeCultureCode; }
    }

    public static bool IsKorean => string.Equals(ActiveCultureCode, "ko", StringComparison.OrdinalIgnoreCase);

    public static string ResolveCultureCode(AppLanguage language, CultureInfo? uiCulture = null)
    {
        switch (language)
        {
            case AppLanguage.Korean: return "ko";
            case AppLanguage.English: return "en";
            case AppLanguage.Japanese: return "ja";
            case AppLanguage.ChineseSimplified: return "zh-Hans";
            case AppLanguage.ChineseTraditional: return "zh-Hant";
            case AppLanguage.German: return "de";
            case AppLanguage.Spanish: return "es";
            default:
            {
                CultureInfo culture = uiCulture ?? CultureInfo.CurrentUICulture;
                string iso = culture.TwoLetterISOLanguageName.ToLowerInvariant();
                return iso switch
                {
                    "ko" => "ko",
                    "ja" => "ja",
                    "de" => "de",
                    "es" => "es",
                    "zh" => IsTraditionalChinese(culture) ? "zh-Hant" : "zh-Hans",
                    _ => "en"
                };
            }
        }
    }

    private static bool IsTraditionalChinese(CultureInfo culture)
    {
        string name = culture.Name;
        return name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase);
    }

    public static void Apply(AppLanguage language)
    {
        string targetCode = ResolveCultureCode(language);
        ResourceDictionary? fallbackDict = TryLoadResourceDictionary("en");
        ResourceDictionary? activeDict = targetCode == "en" ? fallbackDict : TryLoadResourceDictionary(targetCode);

        Dictionary<string, string> enMap = ExtractStringMap(fallbackDict, "en");
        Dictionary<string, string> activeMap = targetCode == "en"
            ? enMap
            : ExtractStringMap(activeDict, targetCode);

        bool changed;
        lock (Gate)
        {
            changed = !_initialized
                || _configuredLanguage != language
                || !string.Equals(_activeCultureCode, targetCode, StringComparison.OrdinalIgnoreCase);
            _englishFallback = enMap;
            _activeStrings = activeMap;
            _configuredLanguage = language;
            _activeCultureCode = targetCode;
            _initialized = true;
        }

        ApplyToWpfApplication(fallbackDict, activeDict, targetCode);

        if (changed)
            LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
            return "";

        EnsureInitialized();
        lock (Gate)
        {
            if (_activeStrings.TryGetValue(key, out string? value) && value is not null)
                return value;
            if (_englishFallback.TryGetValue(key, out string? fallback) && fallback is not null)
                return fallback;
        }

        if (System.Windows.Application.Current?.TryFindResource(key) is string fromApp)
            return fromApp;

        return key;
    }

    public static string Format(string key, params object?[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    private static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (_initialized) return;
        }
        Apply(AppLanguage.System);
    }

    private static void ApplyToWpfApplication(ResourceDictionary? fallbackDict, ResourceDictionary? activeDict, string targetCode)
    {
        System.Windows.Application? app = System.Windows.Application.Current;
        if (app is null || fallbackDict is null)
            return;

        void Update()
        {
            var merged = app.Resources.MergedDictionaries;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                bool isStringDict = merged[i].Contains(FallbackMarkerKey)
                    || merged[i].Contains(ActiveMarkerKey)
                    || (merged[i].Source?.OriginalString.Contains("Resources/Strings.", StringComparison.OrdinalIgnoreCase) == true);
                if (isStringDict)
                    merged.RemoveAt(i);
            }

            var enCopy = CloneWithMarker(fallbackDict, FallbackMarkerKey);
            merged.Add(enCopy);

            if (activeDict is not null && !string.Equals(targetCode, "en", StringComparison.OrdinalIgnoreCase))
            {
                var activeCopy = CloneWithMarker(activeDict, ActiveMarkerKey);
                merged.Add(activeCopy);
            }
        }

        if (app.Dispatcher.CheckAccess())
            Update();
        else
            app.Dispatcher.Invoke(Update);
    }

    private static ResourceDictionary CloneWithMarker(ResourceDictionary source, string markerKey)
    {
        var copy = new ResourceDictionary();
        foreach (DictionaryEntry entry in source)
            copy[entry.Key] = entry.Value;
        copy[markerKey] = true;
        return copy;
    }

    private static ResourceDictionary? TryLoadResourceDictionary(string code)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/OpenVantage;component/Resources/Strings.{code}.xaml", UriKind.Absolute);
            return new ResourceDictionary { Source = uri };
        }
        catch
        {
            // Headless tests or CLI contexts without WPF Pack URI registration fall back to XML file loading.
            return null;
        }
    }

    private static Dictionary<string, string> ExtractStringMap(ResourceDictionary? dict, string code)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (dict is not null)
        {
            foreach (DictionaryEntry entry in dict)
            {
                if (entry.Key is string k && entry.Value is string v)
                    map[k] = v;
            }
            if (map.Count > 0)
                return map;
        }

        string? filePath = FindStringsFileOnDisk(code);
        if (filePath is not null)
        {
            try
            {
                XDocument doc = XDocument.Load(filePath);
                XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                foreach (XElement el in doc.Root?.Elements() ?? [])
                {
                    string? key = el.Attribute(xNs + "Key")?.Value;
                    if (!string.IsNullOrEmpty(key))
                        map[key] = el.Value;
                }
            }
            catch
            {
                // Keep empty map on unreadable disk resource.
            }
        }

        return map;
    }

    private static string? FindStringsFileOnDisk(string code)
    {
        string relative = Path.Combine("Resources", $"Strings.{code}.xaml");
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        string cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), relative);
        return File.Exists(cwdCandidate) ? cwdCandidate : null;
    }
}
