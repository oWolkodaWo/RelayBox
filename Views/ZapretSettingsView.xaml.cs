using System.Windows;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Zapret — Настройки»: автозапуск, Game Filter, IPSet, обновление сборки.</summary>
public partial class ZapretSettingsView : UserControl
{
    private bool _loading;
    private bool _busy;

    public ZapretSettingsView()
    {
        InitializeComponent();
        Loc.Changed += ApplyLocalization;

        Loaded += (_, _) =>
        {
            ApplyLocalization();
            RefreshState();
        };
    }

    private void RefreshState()
    {
        _loading = true;
        try
        {
            var engine = ZapretService.Instance;
            var installed = engine.IsInstalled;

            FiltersCard.IsEnabled = installed;
            GameFilterToggle.IsChecked = installed && engine.IsGameFilterEnabled;

            IPSetBox.SelectedIndex = installed
                ? engine.GetIPSetMode() switch
                {
                    IPSetMode.Loaded => 0,
                    IPSetMode.Any => 1,
                    _ => 2
                }
                : 0;

            VersionText.Text = Loc.T("CurrentVersion") + ": " +
                (string.IsNullOrEmpty(SettingsService.Current.ZapretVersion)
                    ? "—"
                    : SettingsService.Current.ZapretVersion);
        }
        finally
        {
            _loading = false;
        }
    }

    // ---------------- Game Filter / IPSet ----------------

    private void GameFilterToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ZapretService.Instance.SetGameFilter(GameFilterToggle.IsChecked == true);
        // Фильтр читается при старте стратегии — перезапускаем активную.
        if (ZapretService.Instance.IsRunning)
            Task.Run(() => ZapretService.Instance.RestartActive());
    }

    private void IPSetBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var mode = IPSetBox.SelectedIndex switch
        {
            0 => IPSetMode.Loaded,
            1 => IPSetMode.Any,
            _ => IPSetMode.None
        };
        ZapretService.Instance.SetIPSetMode(mode);
        if (ZapretService.Instance.IsRunning)
            Task.Run(() => ZapretService.Instance.RestartActive());
    }

    // ---------------- Обновление сборки ----------------

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        UpdateBtn.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;
        UpdateStatusText.Text = Loc.T("ZpDownloading");

        try
        {
            var release = await ZapretUpdateService.Instance.CheckAsync();
            if (release is null)
            {
                UpdateStatusText.Text = Loc.T("ZpDownloadFailed");
                return;
            }
            var progress = new Progress<int>(p => UpdateProgress.Value = p);
            var zip = await ZapretUpdateService.Instance.DownloadAsync(release, progress);
            await ZapretUpdateService.Instance.ApplyAsync(zip, release.Tag);

            UpdateStatusText.Text = Loc.T("ZpDownloadDone");
            RefreshState();
        }
        catch
        {
            UpdateStatusText.Text = Loc.T("ZpDownloadFailed");
        }
        finally
        {
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateBtn.IsEnabled = true;
            _busy = false;
        }
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        GameFilterToggle.Content = Loc.T("ZpGameFilter");
        GameFilterDesc.Text = Loc.T("ZpGameFilterDesc");
        IPSetLabel.Text = Loc.T("ZpIPSet");
        IPSetLoadedItem.Content = Loc.T("ZpIPSetLoaded");
        IPSetAnyItem.Content = Loc.T("ZpIPSetAny");
        IPSetNoneItem.Content = Loc.T("ZpIPSetNone");
        IPSetDesc.Text = Loc.T("ZpIPSetDesc");

        UpdateHeader.Text = Loc.T("ZpUpdateCard");
        UpdateText.Text = Loc.T("ZpUpdate");
    }
}
