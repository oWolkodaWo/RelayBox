using System.Windows;
using ProxiGUI.Localization;
using Wpf.Ui.Controls;
using MessageBoxButton = System.Windows.MessageBoxButton;

namespace ProxiGUI.Services;

/// <summary>
/// Фоновая проверка обновлений обоих движков при старте (не блокируя окно).
/// Сравнивает теги GitHub-релизов с сохранёнными в proxigui-settings.json.
/// Если есть новее — показывает диалог «Обновить сейчас / Позже».
/// </summary>
public static class StartupUpdateChecker
{
    /// <summary>Движок успешно обновлён/скачан — вкладки должны перечитать состояние.</summary>
    public static event EventHandler? EnginesUpdated;

    /// <summary>Запустить проверку в фоне. Вызывать после показа главного окна.</summary>
    public static void Start(MainWindow window)
    {
        if (!SettingsService.Current.CheckUpdatesOnStartup) return;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500); // даём окну спокойно открыться
                await CheckProxiFyre(window);
                await CheckZapret(window);
            }
            catch
            {
                // Нет сети / GitHub недоступен — молча пропускаем.
            }
        });
    }

    private static async Task CheckProxiFyre(MainWindow window)
    {
        var svc = new UpdateService { CoreDirectory = GuiState.Instance.Config.CoreDirectory };
        var release = await svc.CheckAsync();
        if (release is null) return;

        var saved = SettingsService.Current.ProxiFyreVersion;
        if (string.IsNullOrEmpty(saved))
        {
            // Первый запуск после появления фичи — запоминаем текущее, не донимаем диалогом.
            SettingsService.Current.ProxiFyreVersion = svc.GetCurrentVersion();
            SettingsService.Save();
            saved = SettingsService.Current.ProxiFyreVersion;
        }

        if (IsSameOrNewer(saved, release.Tag)) return;
        if (!await ConfirmAsync(window, "ProxiFyre", release.Tag)) return;

        var error = await RunWithProgressAsync(window, async status =>
        {
            var progress = new Progress<int>(p =>
                status.Report($"{Loc.T("UpdateDownloading")} {p}%"));
            var zip = await svc.DownloadAsync(release, progress);
            status.Report(Loc.T("UpdateApplying"));
            await svc.ApplyAsync(zip);
            SettingsService.Current.ProxiFyreVersion = release.Tag;
            SettingsService.Save();
        });
        NotifyUpdateResult(Loc.T("UpdateDone"), release.Tag, error);
        if (error is null)
            EnginesUpdated?.Invoke(null, EventArgs.Empty);
    }

    private static async Task CheckZapret(MainWindow window)
    {
        if (!ZapretService.Instance.IsInstalled) return;

        var release = await ZapretUpdateService.Instance.CheckAsync();
        if (release is null) return;

        var saved = SettingsService.Current.ZapretVersion;
        if (string.IsNullOrEmpty(saved))
        {
            // Сборка ставилась без нас — версию не знаем, предлагаем обновиться.
            if (!await ConfirmAsync(window, "Zapret", release.Tag)) return;
        }
        else if (IsSameOrNewer(saved, release.Tag))
        {
            return;
        }
        else if (!await ConfirmAsync(window, "Zapret", release.Tag))
        {
            return;
        }

        var error = await RunWithProgressAsync(window, async status =>
        {
            var progress = new Progress<int>(p =>
                status.Report($"{Loc.T("UpdateDownloading")} {p}%"));
            var zip = await ZapretUpdateService.Instance.DownloadAsync(release, progress);
            status.Report(Loc.T("UpdateApplying"));
            await ZapretUpdateService.Instance.ApplyAsync(zip, release.Tag);
        });
        NotifyUpdateResult(Loc.T("ZpUpdateDone"), release.Tag, error);
        if (error is null)
            EnginesUpdated?.Invoke(null, EventArgs.Empty);
    }

    // ---------------- UI ----------------

    /// <summary>Диалог подтверждения на UI-потоке. true — «Обновить сейчас».</summary>
    private static async Task<bool> ConfirmAsync(MainWindow window, string component, string tag)
    {
        var inner = await window.Dispatcher.InvokeAsync(async () =>
        {
            var dialog = new ContentDialog(window.DialogHostControl)
            {
                Title = Loc.T("UpdateAvailableTitle"),
                Content = string.Format(Loc.T("UpdateAvailableText"), component, tag),
                PrimaryButtonText = Loc.T("UpdateNow"),
                CloseButtonText = Loc.T("Later"),
                DefaultButton = ContentDialogButton.Primary
            };
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        });
        return await inner;
    }

    /// <summary>Диалог с индикатором прогресса. Возвращает null при успехе, иначе текст ошибки.</summary>
    private static async Task<string?> RunWithProgressAsync(MainWindow window, Func<IProgress<string>, Task> work)
    {
        string? error = null;
        // ВАЖНО: InvokeAsync(async-лямбда) завершает операцию на первом await внутри,
        // вернув незавершённый Task. Ждём именно его (двойной await, как в ConfirmAsync),
        // иначе результат читается до конца загрузки и EnginesUpdated не срабатывает.
        var inner = await window.Dispatcher.InvokeAsync(async () =>
        {
            var statusText = new System.Windows.Controls.TextBlock
            {
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            var panel = new System.Windows.Controls.StackPanel();
            panel.Children.Add(new ProgressRing { IsIndeterminate = true, Width = 40, Height = 40 });
            panel.Children.Add(statusText);

            var dialog = new ContentDialog(window.DialogHostControl)
            {
                Title = Loc.T("UpdateAvailableTitle"),
                Content = panel,
                IsPrimaryButtonEnabled = false,
                CloseButtonText = ""
            };

            var progress = new Progress<string>(s => statusText.Text = s);
            var showTask = dialog.ShowAsync();

            try
            {
                await work(progress);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            dialog.Hide();
            await showTask;
        });
        await inner;
        return error;
    }

    /// <summary>Итоговое уведомление об обновлении: заголовок + версия шрифтом поменьше.</summary>
    private static void NotifyUpdateResult(string title, string tag, string? error)
    {
        if (error is null)
        {
            MainWindow.Toast(
                title,
                string.Format(Loc.T("UpdateDoneVersion"), tag),
                ControlAppearance.Success);
        }
        else
        {
            MainWindow.Toast(
                Loc.T("UpdateFailed"),
                error,
                ControlAppearance.Caution);
        }
    }

    private static bool IsSameOrNewer(string current, string tag)
    {
        // Теги zapret выглядят как «1.9.0b» — сначала сравниваем строки.
        var c = current.Trim().TrimStart('v', 'V');
        var t = tag.Trim().TrimStart('v', 'V');
        if (string.Equals(c, t, StringComparison.OrdinalIgnoreCase)) return true;
        if (Version.TryParse(c, out var vc) && Version.TryParse(t, out var vt)) return vc >= vt;
        return false;
    }
}
