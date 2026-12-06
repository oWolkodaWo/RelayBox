using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Главная» (обзор): пульт управления обоими движками.</summary>
public partial class OverviewView : UserControl
{
    private bool _loading;

    public OverviewView()
    {
        InitializeComponent();

        ProxifierService.Instance.StateChanged += (_, _) => Dispatcher.Invoke(UpdateUi);
        ZapretService.Instance.StateChanged += (_, _) => Dispatcher.Invoke(UpdateUi);
        ProxyMonitorService.Instance.StateChanged += (_, _) => Dispatcher.Invoke(UpdateUi);
        GuiState.Instance.Entries.CollectionChanged += EntriesChanged;
        Loc.Changed += ApplyLocalization;

        // Движок обновлён/скачан (из диалога обновления или другой вкладки) — перечитываем всё.
        StartupUpdateChecker.EnginesUpdated += (_, _) =>
            Dispatcher.Invoke(() => { RefreshStrategyCombo(); UpdateUi(); });

        // При возврате на вкладку всегда показываем актуальное состояние,
        // даже если движки качались/обновлялись в другом месте.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && IsLoaded) { RefreshStrategyCombo(); UpdateUi(); }
        };

        Loaded += (_, _) =>
        {
            ApplyLocalization();
            RefreshStrategyCombo();
            UpdateUi();
        };
    }

    private void EntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var entry in GuiState.Instance.Entries)
            entry.PropertyChanged -= EntryPropChanged;
        foreach (var entry in GuiState.Instance.Entries)
            entry.PropertyChanged += EntryPropChanged;
        Dispatcher.Invoke(UpdateUi);
    }

    private void EntryPropChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Models.AppEntry.Enabled))
            Dispatcher.Invoke(UpdateUi);
    }

    // ---------------- UI ----------------

    private void UpdateUi()
    {
        // ProxiFyre
        var pf = ProxifierService.Instance;
        PfEngineDot.Fill = Brush(pf.IsRunning);
        PfEngineText.Text = pf.IsRunning ? Loc.T("EngineRunning") : Loc.T("EngineStopped");
        PfToggleBtn.Content = pf.IsRunning ? Loc.T("Stop") : Loc.T("Start");

        var (color, key) = ProxyMonitorService.Instance.Current switch
        {
            ProxyMonitorService.ProxyState.Up => (Color.FromRgb(0x3F, 0xB9, 0x50), "ProxyUp"),
            ProxyMonitorService.ProxyState.Down => (Color.FromRgb(0xF0, 0x88, 0x3E), "ProxyDown"),
            ProxyMonitorService.ProxyState.Checking => (Color.FromRgb(0x8B, 0x94, 0x9E), "ProxyChecking"),
            _ => (Color.FromRgb(0x8B, 0x94, 0x9E), "ProxyEmpty")
        };
        PfProxyDot.Fill = new SolidColorBrush(color);
        PfProxyText.Text = $"{GuiState.Instance.Endpoint} — {Loc.T(key)}";
        PfAppsText.Text = string.Format(Loc.T("OvAppsEnabled"),
            GuiState.Instance.Entries.Count(en => en.Enabled), GuiState.Instance.Entries.Count);

        // Драйвер перехвата: без него ProxiFyre бесполезен — показываем предупреждение.
        var driverMissing = !DriverService.Instance.IsInstalled;
        PfDriverWarning.IsOpen = driverMissing;
        PfDriverFixBtn.Visibility = driverMissing ? Visibility.Visible : Visibility.Collapsed;

        // Ядро ProxiFyre не скачано (чистый старт) — предлагаем скачать.
        var engineExists = File.Exists(
            Path.Combine(GuiState.Instance.Config.CoreDirectory, "ProxiFyre.exe"));
        PfEngineWarning.IsOpen = !engineExists;
        PfEngineFixBtn.Visibility = engineExists ? Visibility.Collapsed : Visibility.Visible;
        PfToggleBtn.IsEnabled = engineExists;

        // Версии движков (если известны из проверки обновлений).
        PfVersionText.Text = VersionLabel(SettingsService.Current.ProxiFyreVersion);
        ZpVersionText.Text = VersionLabel(SettingsService.Current.ZapretVersion);

        // Zapret
        var zp = ZapretService.Instance;
        ZpEngineDot.Fill = Brush(zp.IsRunning);
        ZpEngineText.Text = zp.IsRunning ? Loc.T("ZpEngineRunning") : Loc.T("ZpEngineStopped");
        ZpToggleBtn.Content = zp.IsRunning ? Loc.T("Stop") : Loc.T("Start");

        var installed = zp.IsInstalled;
        ZpStrategyRow.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        ZpNotInstalledBar.IsOpen = !installed;
        ZpFixBtn.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        ZpToggleBtn.IsEnabled = installed;

        // Общая кнопка
        var anyRunning = pf.IsRunning || zp.IsRunning;
        ToggleAllButton.Content = anyRunning ? Loc.T("OvStopAll") : Loc.T("OvStartAll");
    }

    private static SolidColorBrush Brush(bool on) => new(on
        ? Color.FromRgb(0x3F, 0xB9, 0x50)
        : Color.FromRgb(0x8B, 0x94, 0x9E));

    /// <summary>«v1.2.3» из тега релиза; пусто, если версия неизвестна.</summary>
    private static string VersionLabel(string version)
        => string.IsNullOrWhiteSpace(version) ? "" : (version.StartsWith('v') ? version : "v" + version);

    private void RefreshStrategyCombo()
    {
        _loading = true;
        try
        {
            var zp = ZapretService.Instance;
            ZpStrategyBox.Items.Clear();
            if (!zp.IsInstalled) return;

            var favorites = SettingsService.Current.ZapretFavorites;
            var strategies = zp.ScanStrategies()
                .OrderByDescending(s => favorites.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                .ToList();

            foreach (var s in strategies)
                ZpStrategyBox.Items.Add(s.Name);

            var active = zp.ActiveStrategy ?? SettingsService.Current.ZapretStrategy;
            ZpStrategyBox.SelectedItem = strategies
                .FirstOrDefault(s => string.Equals(s.Name, active, StringComparison.OrdinalIgnoreCase))?.Name;
        }
        finally
        {
            _loading = false;
        }
    }

    // ---------------- Управление ----------------

    private void PfToggle_Click(object sender, RoutedEventArgs e)
    {
        var service = ProxifierService.Instance;
        if (service.IsRunning)
        {
            Task.Run(() => service.Stop());
            return;
        }
        // Без включённых приложений движок запустится и тут же завершится —
        // честно объясняем это до старта.
        if (!GuiState.Instance.HasEnabledEntries)
        {
            GuiState.NotifyNoEnabledApps();
            return;
        }

        GuiState.Instance.ApplyNow();
        Task.Run(() =>
        {
            if (!service.Start(out var error) && error is not null)
                Dispatcher.Invoke(() => MessageBox.Show(Window.GetWindow(this), error, "RelayBox",
                    MessageBoxButton.OK, MessageBoxImage.Warning));
        });
    }

    private void PfDriverFix_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("pf-settings");

    private void PfEngineFix_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("pf-settings");

    private void PfLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(GuiState.Instance.Config.CoreDirectory, "logs");
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir)
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void ZpFix_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("zp-strategies");

    private void ZpToggle_Click(object sender, RoutedEventArgs e)
    {
        var engine = ZapretService.Instance;
        if (engine.IsRunning)
        {
            Task.Run(() => engine.Stop());
            return;
        }

        var name = (ZpStrategyBox.SelectedItem as string)
                   ?? SettingsService.Current.ZapretStrategy;
        var strategies = engine.ScanStrategies();
        var strategy = strategies.FirstOrDefault(s =>
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? strategies.FirstOrDefault();
        if (strategy is null) return;
        var autoPicked = !string.Equals(strategy.Name, name, StringComparison.OrdinalIgnoreCase);

        Task.Run(() =>
        {
            if (!engine.Start(strategy, out var error))
            {
                if (error is not null)
                    Dispatcher.Invoke(() => MessageBox.Show(Window.GetWindow(this), error, "RelayBox",
                        MessageBoxButton.OK, MessageBoxImage.Warning));
                return;
            }
            // Запоминаем выбор и сразу отражаем его в выпадающем списке.
            SettingsService.Current.ZapretStrategy = strategy.Name;
            SettingsService.Save();
            Dispatcher.Invoke(RefreshStrategyCombo);
            if (autoPicked) NotifyAutoPicked(strategy.Name);
        });
    }

    private void ToggleAll_Click(object sender, RoutedEventArgs e)
    {
        var pf = ProxifierService.Instance;
        var zp = ZapretService.Instance;

        if (pf.IsRunning || zp.IsRunning)
        {
            Task.Run(() =>
            {
                pf.Stop();
                zp.Stop();
            });
            return;
        }

        GuiState.Instance.ApplyNow();
        // Без включённых приложений ProxiFyre не стартует — предупреждаем,
        // но Zapret всё равно запускаем.
        var startPf = GuiState.Instance.HasEnabledEntries;
        if (!startPf) GuiState.NotifyNoEnabledApps();

        // ВАЖНО: выбранную стратегию читаем в UI-потоке — обращение к
        // ZpStrategyBox из фоновой задачи бросает InvalidOperationException
        // («владельцем объекта является другой поток») и Zapret не стартует.
        var selectedName = (ZpStrategyBox.SelectedItem as string)
                           ?? SettingsService.Current.ZapretStrategy;
        var strategies = zp.ScanStrategies();
        var strategy = strategies.FirstOrDefault(s =>
            string.Equals(s.Name, selectedName, StringComparison.OrdinalIgnoreCase))
            ?? strategies.FirstOrDefault();
        var autoPicked = strategy is not null &&
            !string.Equals(strategy.Name, selectedName, StringComparison.OrdinalIgnoreCase);

        Task.Run(() =>
        {
            if (startPf) pf.Start(out _);
            if (strategy is null) return;
            if (!zp.Start(strategy, out _)) return;

            // Запоминаем выбор и сразу отражаем его в выпадающем списке.
            SettingsService.Current.ZapretStrategy = strategy.Name;
            SettingsService.Save();
            Dispatcher.Invoke(RefreshStrategyCombo);
            if (autoPicked) NotifyAutoPicked(strategy.Name);
        });
    }

    /// <summary>Уведомление, что стратегия не была выбрана и взята первая из списка.</summary>
    private static void NotifyAutoPicked(string strategyName)
        => MainWindow.Toast(Loc.T("ZpAutoPickedTitle"),
            string.Format(Loc.T("ZpAutoPickedText"), strategyName),
            Wpf.Ui.Controls.ControlAppearance.Info);

    private void ZpStrategyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ZpStrategyBox.SelectedItem is not string name) return;

        SettingsService.Current.ZapretStrategy = name;
        SettingsService.Save();

        // Если движок работает — перезапускаем на новой стратегии.
        var zp = ZapretService.Instance;
        if (zp.IsRunning && !string.Equals(zp.ActiveStrategy, name, StringComparison.OrdinalIgnoreCase))
            Task.Run(() => zp.RestartActive());
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        ZpStrategyLabel.Text = Loc.T("OvStrategyLabel");
        ZpNotInstalledBar.Message = Loc.T("ZpNotInstalled") + ". " + Loc.T("ZpNotInstalledDesc");
        ZpFixBtn.Content = Loc.T("OvDrvFix");
        PfDriverWarning.Message = Loc.T("OvDrvWarning");
        PfDriverFixBtn.Content = Loc.T("OvDrvFix");
        PfEngineWarning.Message = Loc.T("OvEngineMissing");
        PfEngineFixBtn.Content = Loc.T("OvDrvFix");
        PfLogsText.Text = Loc.T("OvOpenLogs");
        UpdateUi();
    }
}
