using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ProxiGUI.Helpers;
using ProxiGUI.Localization;

namespace ProxiGUI.Models;

public enum MatchMode
{
    /// <summary>Правило по имени процесса ("Discord") — не ломается при обновлении программы.</summary>
    ByName,
    /// <summary>Правило по полному пути к .exe.</summary>
    ExactPath
}

/// <summary>
/// Одна карточка правила: имя процесса / точный путь / папка с маской \**.
/// Match — то, что реально пишется в appNames правила в app-config.json.
/// </summary>
public sealed class AppEntry : INotifyPropertyChanged
{
    private bool _enabled = true;
    private MatchMode _mode = MatchMode.ByName;
    private ImageSource? _icon;

    /// <summary>Имя процесса без .exe ("Discord") или имя папки для folder-правил.</summary>
    public string ProcessName { get; }

    /// <summary>Полный путь к exe, если известен (для иконки и режима "Точный путь").</summary>
    public string? ExePath { get; }

    /// <summary>Папка для folder-правил (без маски).</summary>
    public string? FolderPath { get; }

    public bool IsFolder => FolderPath is not null;

    public MatchMode Mode
    {
        get => _mode;
        set
        {
            if (!CanToggleMode) value = MatchMode.ByName;
            if (_mode == value) return;
            _mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Match));
            OnPropertyChanged(nameof(ModeText));
        }
    }

    /// <summary>Можно ли переключаться между "По имени" и "Точный путь".</summary>
    public bool CanToggleMode => !IsFolder && ExePath is not null;

    /// <summary>Строка, которая попадает в массив appNames правила.</summary>
    public string Match
    {
        get
        {
            if (IsFolder)
                return FolderPath!.TrimEnd('\\', '/') + "\\**";
            return _mode == MatchMode.ExactPath && ExePath is not null ? ExePath : ProcessName;
        }
    }

    public string DisplayName => ProcessName;

    public string ModeText => _mode == MatchMode.ExactPath ? Loc.T("ModeExactPath") : Loc.T("ModeByName");

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            OnPropertyChanged();
        }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            OnPropertyChanged();
        }
    }

    private AppEntry(string processName, string? exePath, string? folderPath, bool enabled)
    {
        ProcessName = processName;
        ExePath = exePath;
        FolderPath = folderPath;
        _enabled = enabled;
    }

    // ---------------- Фабрики ----------------

    /// <summary>Новое правило из запущенного процесса или выбранного exe: по умолчанию "По имени".</summary>
    public static AppEntry FromExePath(string exePath, bool enabled = true)
    {
        var name = Path.GetFileNameWithoutExtension(exePath);
        var entry = new AppEntry(name, exePath, null, enabled) { Icon = IconHelper.GetAppIcon(exePath) };
        return entry;
    }

    /// <summary>Ручной ввод имени процесса (без пути).</summary>
    public static AppEntry FromProcessName(string processName, string? exePath, bool enabled = true)
    {
        if (exePath is not null)
            return FromExePath(exePath, enabled);
        return new AppEntry(NormalizeProcessName(processName), null, null, enabled);
    }

    /// <summary>Правило на папку с маской \**.</summary>
    public static AppEntry FromFolder(string folderPath, bool enabled = true)
    {
        var trimmed = folderPath.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name)) name = trimmed;
        return new AppEntry(name, null, trimmed, enabled) { Icon = IconHelper.GetFolderIcon() };
    }

    /// <summary>Разбор существующей строки appNames из app-config.json.</summary>
    public static AppEntry FromMatch(string match, bool enabled, Func<string, string?> iconPathLookup)
    {
        // Папка с маской \**
        if (match.EndsWith("\\**", StringComparison.Ordinal) || match.EndsWith("/**", StringComparison.Ordinal))
            return FromFolder(match[..^3], enabled);

        // Полный путь к exe — считаем режим "Точный путь", т.к. так записано в конфиге.
        if ((match.Contains('\\') || match.Contains('/')) &&
            match.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var entry = FromExePath(match, enabled);
            entry.Mode = MatchMode.ExactPath;
            return entry;
        }

        // Имя процесса — пробуем найти путь в кэше, чтобы восстановить иконку.
        var name = NormalizeProcessName(match);
        var cachedPath = iconPathLookup(name);
        var e = new AppEntry(name, cachedPath is not null && File.Exists(cachedPath) ? cachedPath : null, null, enabled);
        if (e.ExePath is not null)
            e.Icon = IconHelper.GetAppIcon(e.ExePath);
        return e;
    }

    public static string NormalizeProcessName(string name)
        => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>Ключ для дедупликации и кэша иконок.</summary>
    public string IdentityKey => IsFolder
        ? "folder:" + FolderPath!.ToLowerInvariant()
        : "proc:" + ProcessName.ToLowerInvariant();

    public void RefreshLocalized() => OnPropertyChanged(nameof(ModeText));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
