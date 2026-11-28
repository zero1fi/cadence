using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;

namespace Cadence.Core;

/// <summary>
/// UI language (English / French). XAML uses <c>{DynamicResource S.*}</c> keys, so swapping the
/// merged string dictionary re-labels every open window instantly; code reads <c>C.*</c> keys through
/// <see cref="T"/>, which works from any thread (it reads an immutable snapshot, not WPF resources).
/// </summary>
public static class Loc
{
    private static ResourceDictionary? _merged;
    private static IReadOnlyDictionary<string, string> _strings = new Dictionary<string, string>();

    /// <summary>Effective language: "en" or "fr".</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>Raised on the UI thread after the language changed, so code-built text can refresh.</summary>
    public static event Action? Changed;

    /// <summary>"auto" follows the Windows display language: French for any fr-* culture, English otherwise.</summary>
    public static string Resolve(string? setting) => setting switch
    {
        "en" or "fr" => setting,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr" ? "fr" : "en",
    };

    public static void Apply(string? setting)
    {
        string lang = Resolve(setting);
        if (_merged != null && lang == Current) return;

        var dictionary = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Cadence;component/Strings/Strings.{lang}.xaml") };
        var snapshot = new Dictionary<string, string>();
        foreach (object key in dictionary.Keys)
            if (key is string k && dictionary[k] is string v) snapshot[k] = v;
        _strings = new ReadOnlyDictionary<string, string>(snapshot);

        Collection<ResourceDictionary>? merged = Application.Current?.Resources.MergedDictionaries;
        if (merged != null)
        {
            if (_merged != null) merged.Remove(_merged);
            merged.Add(dictionary);
        }
        _merged = dictionary;
        Current = lang;
        Changed?.Invoke();
    }

    public static string T(string key) => _strings.TryGetValue(key, out var value) ? value : key;

    public static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
