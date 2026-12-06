using System.IO;
using System.Text.Json;

namespace ProxiGUI.Services;

/// <summary>
/// Мелкие настройки самого GUI (не путать с app-config.json движка).
/// Хранятся рядом с ProxiGUI.exe в proxigui-settings.json.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Автоматически запускать ProxiFyre при старте GUI.</summary>
    public bool AutoStartProxy { get; set; }

    /// <summary>Код языка интерфейса (имя файла в lang/ без .json).</summary>
    public string Language { get; set; } = "ru";

    /// <summary>
    /// Кэш путей: имя процесса (lowercase) → полный путь к exe.
    /// Позволяет хранить правила "по имени" и при этом не терять иконки карточек.
    /// </summary>
    public Dictionary<string, string> IconPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Автозапуск Zapret (winws2) при старте программы.</summary>
    public bool ZapretAutoStart { get; set; }

    /// <summary>Выбранная стратегия Zapret (имя .bat без расширения).</summary>
    public string ZapretStrategy { get; set; } = "";

    /// <summary>Избранные стратегии Zapret (закрепляются наверху списка).</summary>
    public List<string> ZapretFavorites { get; set; } = new();

    /// <summary>Тест стратегий Zapret: считать YouTube обязательным адресом (влияет на вердикт).</summary>
    public bool ZapretTestYouTube { get; set; } = true;

    /// <summary>Тест стратегий Zapret: считать Discord обязательным адресом (влияет на вердикт).</summary>
    public bool ZapretTestDiscord { get; set; } = true;

    /// <summary>
    /// Тест стратегий Zapret: дополнительные (необязательные) адреса, по одному в строке.
    /// null — пользователь ещё не трогал список, используется набор по умолчанию;
    /// пустой список — пользователь стёр всё (дополнительные проверки не выполняются).
    /// </summary>
    public List<string>? ZapretTestExtraUrls { get; set; }

    /// <summary>Фоновая проверка обновлений движков при старте программы.</summary>
    public bool CheckUpdatesOnStartup { get; set; } = true;

    /// <summary>Известные версии движков (теги релизов) — для фоновой проверки обновлений.</summary>
    public string ProxiFyreVersion { get; set; } = "";
    public string ZapretVersion { get; set; } = "";

    /// <summary>
    /// Путь к exe, для которого создана задача автозапуска.
    /// Если программу перенесли в другую папку — задача пересоздаётся при старте.
    /// </summary>
    public string AutorunExePath { get; set; } = "";
}

public static class SettingsService
{
    private static readonly string SettingsPath =
        Path.Combine(AppContext.BaseDirectory, "proxigui-settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Current { get; private set; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath))
                       ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public static void Save()
    {
        try
        {
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(Current, JsonOptions) + Environment.NewLine);
        }
        catch { }
    }

    /// <summary>Запомнить путь к exe для имени процесса (для иконок и режима "Точный путь").</summary>
    public static void RememberIconPath(string processName, string exePath)
    {
        Current.IconPaths[processName.ToLowerInvariant()] = exePath;
        Save();
    }

    public static string? LookupIconPath(string processName)
        => Current.IconPaths.TryGetValue(processName.ToLowerInvariant(), out var p) ? p : null;
}
