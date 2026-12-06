using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using Wpf.Ui.Controls;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MediaColor = System.Windows.Media.Color;

namespace ProxiGUI;

/// <summary>Оболочка: шапка TitleBar, навигация по вкладкам, системный трей.</summary>
public partial class MainWindow : FluentWindow
{
    // Вкладки создаются лениво: неоткрытые не парсят свой BAML и не держат
    // визуальное дерево в памяти (минус десятки МБ, особенно в трее).
    private Views.OverviewView? _overviewView;
    private Views.MainView? _mainView;
    private Views.SettingsView? _settingsView;
    private Views.HelpView? _helpView;
    private Views.ZapretMainView? _zpMainView;
    private Views.ZapretSettingsView? _zpSettingsView;
    private Views.AppSettingsView? _appSettingsView;

    private Views.OverviewView OverviewView => _overviewView ??= new();
    private Views.MainView AppsView => _mainView ??= new();
    private Views.SettingsView PfSettingsView => _settingsView ??= new();
    private Views.HelpView HelpViewControl => _helpView ??= new();
    private Views.ZapretMainView ZpStrategiesView => _zpMainView ??= new();
    private Views.ZapretSettingsView ZpSettingsView => _zpSettingsView ??= new();
    private Views.AppSettingsView AppSettingsViewControl => _appSettingsView ??= new();

    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _trayOpenItem;
    private Forms.ToolStripMenuItem? _trayToggleItem;
    private Forms.ToolStripMenuItem? _trayExitItem;
    private Drawing.Icon? _trayIconRunning;
    private Drawing.Icon? _trayIconStopped;

    private bool _exitRequested;

    // Для статического MainWindow.Toast — текущее (единственное) окно.
    private static MainWindow? _current;

    public MainWindow()
    {
        InitializeComponent();
        _current = this;

        ViewHost.Content = OverviewView;

        ProxifierService.Instance.StateChanged += (_, _) => OnStateChangedSafe();
        ZapretService.Instance.StateChanged += (_, _) => OnStateChangedSafe();
        ProxyMonitorService.Instance.StateChanged += (_, _) => OnStateChangedSafe();
        GuiState.Instance.Entries.CollectionChanged += (_, _) => OnStateChangedSafe();
        Loc.Changed += ApplyLocalization;

        Closing += OnClosing;
        Closed += OnClosed;

        InitTray();
        ApplyLocalization();
        UpdateTray();
        UpdateStatusBar();
    }

    /// <summary>События сервисов приходят из фоновых потоков — маршалим в UI.</summary>
    private void OnStateChangedSafe()
    {
        // При завершении приложения Dispatcher уже может быть недоступен.
        try { Dispatcher.Invoke(() => { UpdateTray(); UpdateStatusBar(); }); } catch { }
    }

    // ---------------- Навигация ----------------

    /// <summary>Хост для модальных диалогов (ContentDialog).</summary>
    public Wpf.Ui.Controls.ContentDialogHost DialogHostControl => DialogHost;

    /// <summary>
    /// Всплывающее уведомление (Snackbar) внизу окна.
    /// Потокобезопасно: можно вызывать из фоновых задач.
    /// </summary>
    public static void Toast(string title, string message,
        ControlAppearance appearance = ControlAppearance.Success)
    {
        var w = _current;
        if (w is null) return;
        w.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var snackbar = new Snackbar(w.SnackbarHost)
                {
                    Title = title,
                    Content = message,
                    Appearance = appearance,
                    Icon = new SymbolIcon(appearance == ControlAppearance.Success
                        ? SymbolRegular.CheckmarkCircle24
                        : SymbolRegular.Info24),
                    Timeout = TimeSpan.FromSeconds(5)
                };
                snackbar.Show();
            }
            catch { }
        });
    }

    /// <summary>Программный переход на вкладку по тегу (для быстрых ссылок из карточек).</summary>
    public void NavigateTo(string tag)
    {
        var btn = tag switch
        {
            "apps" => NavAppsBtn,
            "pf-settings" => NavPfSettingsBtn,
            "zp-strategies" => NavZpStrategiesBtn,
            "zp-settings" => NavZpSettingsBtn,
            "app-settings" => NavAppSettingsBtn,
            "help" => NavHelpBtn,
            _ => NavOverviewBtn
        };
        NavItem_Click(btn, new RoutedEventArgs());
    }

    private void NavItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.Button btn) return;

        NavOverviewBtn.Appearance = ControlAppearance.Transparent;
        NavAppsBtn.Appearance = ControlAppearance.Transparent;
        NavPfSettingsBtn.Appearance = ControlAppearance.Transparent;
        NavZpStrategiesBtn.Appearance = ControlAppearance.Transparent;
        NavZpSettingsBtn.Appearance = ControlAppearance.Transparent;
        NavAppSettingsBtn.Appearance = ControlAppearance.Transparent;
        NavHelpBtn.Appearance = ControlAppearance.Transparent;
        btn.Appearance = ControlAppearance.Primary;

        ViewHost.Content = (btn.Tag as string) switch
        {
            "apps" => AppsView,
            "pf-settings" => PfSettingsView,
            "zp-strategies" => ZpStrategiesView,
            "zp-settings" => ZpSettingsView,
            "app-settings" => AppSettingsViewControl,
            "help" => HelpViewControl,
            _ => (object)OverviewView
        };
    }

    /// <summary>Родительский пункт: сворачивает/разворачивает вложенные.</summary>
    private void NavRoot_Click(object sender, RoutedEventArgs e)
    {
        var expand = NavChildren.Visibility != Visibility.Visible;
        NavChildren.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        NavRootChevron.Symbol = expand ? SymbolRegular.ChevronUp24 : SymbolRegular.ChevronDown24;
    }

    /// <summary>Раздел Zapret: сворачивает/разворачивает вложенные.</summary>
    private void NavZpRoot_Click(object sender, RoutedEventArgs e)
    {
        var expand = NavZpChildren.Visibility != Visibility.Visible;
        NavZpChildren.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        NavZpRootChevron.Symbol = expand ? SymbolRegular.ChevronUp24 : SymbolRegular.ChevronDown24;
    }

    // ---------------- Прокси из трея ----------------

    private void ToggleProxy()
    {
        var service = ProxifierService.Instance;
        if (service.IsRunning)
        {
            Task.Run(() => service.Stop());
        }
        else
        {
            // Без включённых приложений движок завершится сразу — объясняем.
            if (!GuiState.Instance.HasEnabledEntries)
            {
                GuiState.NotifyNoEnabledApps();
                return;
            }

            GuiState.Instance.ApplyNow();
            Task.Run(() =>
            {
                if (!service.Start(out var error) && error is not null)
                {
                    Dispatcher.Invoke(() => MessageBox.Show(
                        this, error, "RelayBox", MessageBoxButton.OK, MessageBoxImage.Warning));
                }
            });
        }
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        NavOverviewText.Text = Loc.T("NavOverview");
        NavAppsText.Text = Loc.T("NavApps");
        NavPfSettingsText.Text = Loc.T("NavParams");
        NavZpStrategiesText.Text = Loc.T("NavStrategies");
        NavZpSettingsText.Text = Loc.T("NavParams");
        NavAppSettingsText.Text = Loc.T("NavSettings");
        NavHelpText.Text = Loc.T("NavHelp");

        if (_trayOpenItem is not null) _trayOpenItem.Text = Loc.T("TrayOpen");
        if (_trayExitItem is not null) _trayExitItem.Text = Loc.T("TrayExit");
        UpdateTray();
        UpdateStatusBar();
    }

    // ---------------- Трей ----------------

    private void InitTray()
    {
        _trayIconStopped = LoadTrayIcon("tray-stopped.ico");
        _trayIconRunning = LoadTrayIcon("tray-running.ico");

        var menu = new Forms.ContextMenuStrip();
        _trayOpenItem = new Forms.ToolStripMenuItem(Loc.T("TrayOpen"), null, (_, _) => ShowFromTray());
        _trayToggleItem = new Forms.ToolStripMenuItem(Loc.T("TrayTurnOn"), null, (_, _) => ToggleProxy());
        _trayExitItem = new Forms.ToolStripMenuItem(Loc.T("TrayExit"), null, (_, _) => ExitApp());
        menu.Items.Add(_trayOpenItem);
        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_trayExitItem);

        _tray = new Forms.NotifyIcon
        {
            Icon = _trayIconStopped ?? Drawing.SystemIcons.Application,
            Text = "RelayBox",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private static Drawing.Icon? LoadTrayIcon(string resourceName)
    {
        try
        {
            var stream = System.Windows.Application
                .GetResourceStream(new Uri($"pack://application:,,,/{resourceName}"))?.Stream;
            return stream is null ? null : new Drawing.Icon(stream);
        }
        catch
        {
            return null;
        }
    }

    private void UpdateTray()
    {
        var running = ProxifierService.Instance.IsRunning;
        if (_trayToggleItem is not null)
            _trayToggleItem.Text = running ? Loc.T("TrayTurnOff") : Loc.T("TrayTurnOn");
        if (_tray is not null)
        {
            var next = running ? _trayIconRunning : _trayIconStopped;
            if (next is not null && _tray.Icon != next)
                _tray.Icon = next;
        }
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    // ---------------- Строка состояния ----------------

    // Единая палитра: зелёный — работает, серый — выключено, оранжевый — проблема.
    private static readonly SolidColorBrush BrushOn = new(MediaColor.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly SolidColorBrush BrushOff = new(MediaColor.FromRgb(0x8B, 0x94, 0x9E));
    private static readonly SolidColorBrush BrushWarn = new(MediaColor.FromRgb(0xF0, 0x88, 0x3E));

    private void UpdateStatusBar()
    {
        var pf = ProxifierService.Instance;
        SbPfDot.Fill = pf.IsRunning ? BrushOn : BrushOff;
        SbPfText.Text = "ProxiFyre — " + Loc.T(pf.IsRunning ? "StatusOn" : "StatusOff");

        var zp = ZapretService.Instance;
        SbZpDot.Fill = zp.IsRunning ? BrushOn : BrushOff;
        var zpState = Loc.T(zp.IsRunning ? "StatusOn" : "StatusOff");
        var strategy = zp.ActiveStrategy ?? SettingsService.Current.ZapretStrategy;
        SbZpText.Text = zp.IsRunning && !string.IsNullOrEmpty(strategy)
            ? $"Zapret — {zpState} · {strategy}"
            : $"Zapret — {zpState}";

        var (brush, key) = ProxyMonitorService.Instance.Current switch
        {
            ProxyMonitorService.ProxyState.Up => (BrushOn, "ProxyUp"),
            ProxyMonitorService.ProxyState.Down => (BrushWarn, "ProxyDown"),
            ProxyMonitorService.ProxyState.Checking => (BrushOff, "ProxyChecking"),
            _ => (BrushOff, "ProxyEmpty")
        };
        SbProxyDot.Fill = brush;
        SbProxyText.Text = Loc.T(key);
        SbProxyText.ToolTip = GuiState.Instance.Endpoint;

        SbAppsText.Text = string.Format(Loc.T("StatusApps"),
            GuiState.Instance.Entries.Count(en => en.Enabled), GuiState.Instance.Entries.Count);
    }

    private void ExitApp()
    {
        _exitRequested = true;
        Close();
    }

    // Крестик — сворачиваем в трей, а не выходим.
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested) return;
        e.Cancel = true;
        Hide();
        // В трее окно не рисуется: выгружаем рабочий набор, чтобы приложение
        // не держало десятки МБ, пока свёрнуто. Вернутся при разворачивании.
        TrimWorkingSet();
    }

    // ---------------- Рабочий набор ----------------

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    /// <summary>
    /// Прижать рабочий набор процесса к минимуму (страницы уходят в pagefile).
    /// Приемлемо для tray-режима; при показе окна ОС подгрузит их обратно.
    /// </summary>
    private static void TrimWorkingSet()
    {
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _current = null;
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            // Обнуляем ДО остановки движков: их StateChanged прилетит в UpdateTray,
            // а мёртвый NotifyIcon бросает NullReferenceException.
            _tray = null;
        }
        ProxifierService.Instance.ShutdownChild();
    }
}
