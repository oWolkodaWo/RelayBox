using System.IO;
using System.Windows;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using Wpf.Ui.Appearance;
using MessageBox = System.Windows.MessageBox;

namespace ProxiGUI;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Глобальные обработчики: вместо молчаливого вылета показываем ошибку.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            ShowFatal(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ShowFatal(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            Dispatcher.Invoke(() => ShowFatal(args.Exception));
        };

        // Настройки и локализация — до любых окон и сообщений.
        _ = SettingsService.Current;
        Loc.Init();

        // Только один экземпляр GUI (иначе два окна будут драться за движки и конфиг).
        _mutex = new Mutex(true, "RelayBox.SingleInstance", out bool created);
        if (!created)
        {
            MessageBox.Show(Loc.T("AlreadyRunning"),
                "RelayBox", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        ApplicationThemeManager.Apply(ApplicationTheme.Dark);

        GuiState.Instance.Initialize();
        ProxifierService.Instance.TryAdoptRunning();
        ProxyMonitorService.Instance.SetEndpoint(GuiState.Instance.Endpoint);

        // Папка Zapret — рядом с core/ (родитель core).
        ZapretService.Instance.ZapretDirectory = Path.Combine(
            Path.GetDirectoryName(GuiState.Instance.Config.CoreDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            ?? GuiState.Instance.Config.CoreDirectory, "zapret");

        // Чистый старт: создаём пустые папки core/ и zapret/, если их нет,
        // чтобы карточки могли предложить скачать движки кнопкой.
        try
        {
            Directory.CreateDirectory(GuiState.Instance.Config.CoreDirectory);
            Directory.CreateDirectory(ZapretService.Instance.ZapretDirectory);
        }
        catch { }

        // Умный старт Zapret: тихо поднимаем последнюю выбранную стратегию.
        if (SettingsService.Current.ZapretAutoStart)
            Task.Run(() => ZapretService.Instance.RestartActive());

        // Жёсткие лимиты логов: NLog.config (1 МБ / 5 архивов) + удаление раздутого logfile.txt.
        NLogConfigService.EnsureConfig(GuiState.Instance.Config.CoreDirectory);
        NLogConfigService.CleanupOversizedLog(GuiState.Instance.Config.CoreDirectory);

        // Самолечение автозапуска: если программу перенесли в другую папку,
        // пересоздаём задачу Планировщика с актуальным путём.
        AutorunService.EnsureUpToDate();

        // Умный старт: тихо поднимаем движок, если включено в настройках
        // и есть что проксировать (иначе движок завершится сразу).
        if (SettingsService.Current.AutoStartProxy
            && !ProxifierService.Instance.IsRunning
            && GuiState.Instance.HasEnabledEntries)
        {
            GuiState.Instance.ApplyNow();
            Task.Run(() => ProxifierService.Instance.Start(out _));
        }

        // --minimized: тихий старт сразу в трей (используется задачей автозапуска).
        var minimized = e.Args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        var window = new MainWindow();
        MainWindow = window;
        if (!minimized)
        {
            window.Show();
            // Фоновая проверка обновлений движков (тихая, без блокировки окна).
            StartupUpdateChecker.Start(window);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Гарантированно завершаем дочерние движки вместе с GUI.
        try { ZapretService.Instance.ShutdownChild(); } catch { }
        try { ProxifierService.Instance.ShutdownChild(); } catch { }
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static void ShowFatal(Exception ex)
    {
        try
        {
            MessageBox.Show($"{ex.GetType().Name}: {ex.Message}\n\n{ex.StackTrace}",
                "RelayBox — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
    }
}
