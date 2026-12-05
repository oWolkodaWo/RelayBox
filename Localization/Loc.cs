using System.IO;
using System.Text.Json;
using ProxiGUI.Services;

namespace ProxiGUI.Localization;

/// <summary>
/// Внешняя локализация: lang/*.json рядом с exe.
/// Формат файла: { "language": "Русский", "strings": { "Ключ": "Текст" } }.
/// При старте папка сканируется, список языков попадает в комбобокс настроек,
/// смена языка применяется на лету через событие Changed.
/// ru.json служит базой: недостающие ключи в других языках берутся из него.
/// </summary>
public static class Loc
{
    public sealed record LangInfo(string Code, string Name, string Path);

    private static readonly Dictionary<string, string> _base = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _current = new(StringComparer.Ordinal);

    public static List<LangInfo> Available { get; } = new();
    public static string CurrentCode { get; private set; } = "ru";

    /// <summary>Вызывается после смены языка — окна должны перечитать строки.</summary>
    public static event Action? Changed;

    public static string LangDirectory => Path.Combine(AppContext.BaseDirectory, "lang");

    public static void Init()
    {
        Available.Clear();
        try
        {
            if (Directory.Exists(LangDirectory))
            {
                foreach (var file in Directory.GetFiles(LangDirectory, "*.json").OrderBy(f => f))
                {
                    var dict = ReadStrings(file);
                    if (dict is null) continue;
                    var name = dict.TryGetValue("__language", out var n) && !string.IsNullOrWhiteSpace(n)
                        ? n
                        : Path.GetFileNameWithoutExtension(file);
                    Available.Add(new LangInfo(Path.GetFileNameWithoutExtension(file), name, file));
                }
            }
        }
        catch { }

        if (Available.Count == 0)
            Available.Add(new LangInfo("ru", "Русский", string.Empty));

        // Базовый словарь — ru.json (или первый доступный).
        var baseLang = Available.FirstOrDefault(l => l.Code == "ru") ?? Available[0];
        if (baseLang.Path.Length > 0 && ReadStrings(baseLang.Path) is { } b)
            foreach (var kv in b) _base[kv.Key] = kv.Value;

        var wanted = SettingsService.Current.Language;
        SetLanguage(Available.Any(l => l.Code == wanted) ? wanted : baseLang.Code, save: false);
    }

    public static void SetLanguage(string code, bool save = true)
    {
        var lang = Available.FirstOrDefault(l => l.Code == code);
        if (lang is null) return;

        _current = new Dictionary<string, string>(_base, StringComparer.Ordinal);
        if (lang.Path.Length > 0 && ReadStrings(lang.Path) is { } dict)
            foreach (var kv in dict) _current[kv.Key] = kv.Value;

        CurrentCode = code;
        if (save)
        {
            SettingsService.Current.Language = code;
            SettingsService.Save();
        }
        Changed?.Invoke();
    }

    public static string T(string key)
        => _current.TryGetValue(key, out var v) ? v : key;

    private static Dictionary<string, string>? ReadStrings(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("language", out var langProp))
                result["__language"] = langProp.GetString() ?? "";
            if (root.TryGetProperty("strings", out var stringsProp))
                foreach (var prop in stringsProp.EnumerateObject())
                    result[prop.Name] = prop.Value.GetString() ?? "";
            return result;
        }
        catch
        {
            return null;
        }
    }
}
