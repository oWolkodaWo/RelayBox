using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using ProxiGUI.Models;

namespace ProxiGUI.Services;

/// <summary>
/// Общее состояние GUI: конфиг, список карточек, дебаунс горячего применения.
/// Одно на все вкладки (Главная / Настройки / Справка) и на трей.
/// </summary>
public sealed class GuiState
{
    public static GuiState Instance { get; } = new();

    public ConfigService Config { get; } = new();
    public ObservableCollection<AppEntry> Entries { get; } = new();
    public string Endpoint { get; set; } = ConfigService.DefaultEndpoint;

    /// <summary>Есть ли хотя бы одно включённое приложение для проксирования.</summary>
    public bool HasEnabledEntries => Entries.Any(e => e.Enabled);

    /// <summary>Всплывашка: запуск ProxiFyre без единого включённого приложения бессмысленнен.</summary>
    public static void NotifyNoEnabledApps()
        => MainWindow.Toast(
            Localization.Loc.T("PfNoAppsTitle"),
            Localization.Loc.T("PfNoAppsText"),
            Wpf.Ui.Controls.ControlAppearance.Caution);

    private readonly DispatcherTimer _applyTimer;

    /// <summary>Любое изменение, которое надо сохранить в app-config.json.</summary>
    public event Action? Applied;

    private GuiState()
    {
        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _applyTimer.Tick += (_, _) =>
        {
            _applyTimer.Stop();
            ApplyNow();
        };
    }

    public void Initialize()
    {
        ProxifierService.Instance.CoreDirectory = Config.CoreDirectory;

        var (endpoint, entries) = Config.Load();
        Endpoint = endpoint;
        foreach (var entry in entries)
        {
            HookEntry(entry);
            Entries.Add(entry);
        }
    }

    // ---------------- Работа со списком ----------------

    public void HookEntry(AppEntry entry)
        => entry.PropertyChanged += OnEntryPropertyChanged;

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppEntry.Enabled) or nameof(AppEntry.Mode))
            RequestApply();
    }

    public bool AddEntry(AppEntry entry)
    {
        if (Entries.Any(e => e.IdentityKey == entry.IdentityKey))
            return false;

        if (entry.ExePath is not null)
            SettingsService.RememberIconPath(entry.ProcessName, entry.ExePath);

        HookEntry(entry);
        Entries.Add(entry);
        RequestApply();
        return true;
    }

    public void RemoveEntry(AppEntry entry)
    {
        entry.PropertyChanged -= OnEntryPropertyChanged;
        Entries.Remove(entry);
        RequestApply();
    }

    // ---------------- Горячее применение ----------------

    public void RequestApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    /// <summary>Сохранить конфиг и мгновенно перезапустить движок, если он запущен.</summary>
    public void ApplyNow()
    {
        try
        {
            Config.SetEndpoint(Endpoint);
            Config.SyncEntries(Entries);
            Config.Save();
        }
        catch
        {
            return;
        }

        Applied?.Invoke();

        if (ProxifierService.Instance.IsRunning)
            Task.Run(() => ProxifierService.Instance.Restart(out _));
    }
}
