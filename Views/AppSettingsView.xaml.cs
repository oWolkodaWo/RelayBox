using System.Windows;
using System.Windows.Controls;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Общий раздел «Настройки»: язык, проверка обновлений, автозапуски.</summary>
public partial class AppSettingsView : UserControl
{
    private bool _loading;

    public AppSettingsView()
    {
        InitializeComponent();
        Loc.Changed += ApplyLocalization;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        try
        {
            if (LanguageBox.Items.Count == 0)
            {
                foreach (var lang in Loc.Available)
                    LanguageBox.Items.Add(lang);
            }
            LanguageBox.SelectedItem = Loc.Available.FirstOrDefault(l => l.Code == Loc.CurrentCode);

            CheckUpdatesToggle.IsChecked = SettingsService.Current.CheckUpdatesOnStartup;
            AutostartWinToggle.IsChecked = AutorunService.IsEnabled();
            AutoStartProxyToggle.IsChecked = SettingsService.Current.AutoStartProxy;
            AutoStartZapretToggle.IsChecked = SettingsService.Current.ZapretAutoStart;
        }
        finally
        {
            _loading = false;
        }

        ApplyLocalization();
    }

    // ---------------- Приложение ----------------

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (LanguageBox.SelectedItem is Loc.LangInfo lang && lang.Code != Loc.CurrentCode)
            Loc.SetLanguage(lang.Code);
    }

    private void CheckUpdatesToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsService.Current.CheckUpdatesOnStartup = CheckUpdatesToggle.IsChecked == true;
        SettingsService.Save();
    }

    // ---------------- Автозапуск ----------------

    private void AutostartWinToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var wantEnable = AutostartWinToggle.IsChecked == true;
        var ok = wantEnable
            ? AutorunService.Enable(out var error)
            : AutorunService.Disable(out error);

        if (!ok)
        {
            MessageBox.Show(Window.GetWindow(this),
                $"{Loc.T("AutostartFailed")}.\n{error}",
                "RelayBox", MessageBoxButton.OK, MessageBoxImage.Warning);
            _loading = true;
            AutostartWinToggle.IsChecked = !wantEnable;
            _loading = false;
        }
    }

    private void AutoStartProxyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsService.Current.AutoStartProxy = AutoStartProxyToggle.IsChecked == true;
        SettingsService.Save();
    }

    private void AutoStartZapretToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsService.Current.ZapretAutoStart = AutoStartZapretToggle.IsChecked == true;
        SettingsService.Save();
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        AppHeader.Text = Loc.T("AppCard");
        LanguageLabel.Text = Loc.T("LanguageLabel");
        CheckUpdatesToggle.Content = Loc.T("CheckUpdatesOnStartup");

        AutostartHeader.Text = Loc.T("AutostartHeader");
        AutostartWinToggle.Content = Loc.T("AutostartWin");
        AutoStartProxyToggle.Content = Loc.T("AutostartProxy");
        AutoStartZapretToggle.Content = Loc.T("AutostartZapret");
    }
}
