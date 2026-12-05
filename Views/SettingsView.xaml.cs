using System.Windows;
using System.Windows.Controls;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Настройки»: подключение, приложение/обновления, сеть/TLS.</summary>
public partial class SettingsView : UserControl
{
    private bool _loading;

    public SettingsView()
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
            var state = GuiState.Instance;

            EndpointBox.Text = state.Endpoint;
            var (user, pass) = state.Config.GetAuth();
            UsernameBox.Text = user;
            PasswordBox.Password = pass;

            // Сеть
            var net = state.Config.GetNetworkOptions();
            TcpToggle.IsChecked = net.Tcp;
            UdpToggle.IsChecked = net.Udp;
            IPv4Toggle.IsChecked = net.IPv4;
            IPv6Toggle.IsChecked = net.IPv6;
            BypassLanToggle.IsChecked = net.BypassLan;
            TransportBox.SelectedIndex = net.Transport == "TLS" ? 1 : 0;
            TlsServerNameBox.Text = net.TlsServerName;
            TlsPinnedBox.Text = net.TlsPinnedSha256;
            TlsAllowInvalidToggle.IsChecked = net.TlsAllowInvalidCertificate;

            RefreshCurrentVersion();
            RefreshDriverStatus();
        }
        finally
        {
            _loading = false;
        }

        ApplyLocalization();
    }

    // ---------------- Драйвер перехвата (ndisrd) ----------------

    private void RefreshDriverStatus()
    {
        var driver = DriverService.Instance;
        var version = driver.GetInstalledVersion();
        var installed = version is not null && driver.IsServicePresent();

        DrvDot.Fill = new System.Windows.Media.SolidColorBrush(installed
            ? System.Windows.Media.Color.FromRgb(0x3F, 0xB9, 0x50)
            : System.Windows.Media.Color.FromRgb(0xF0, 0x88, 0x3E));
        DrvStatusText.Text = installed
            ? string.Format(Loc.T("DrvInstalled"), version)
            : Loc.T("DrvNotInstalled");
    }

    private async void DrvCheck_Click(object sender, RoutedEventArgs e)
    {
        DrvCheckBtn.IsEnabled = false;
        var driver = DriverService.Instance;
        try
        {
            DrvUpdateStatusText.Text = Loc.T("UpdateChecking");
            var release = await driver.CheckAsync();
            if (release is null)
            {
                DrvUpdateStatusText.Text = Loc.T("UpdateFailed");
                return;
            }

            var current = driver.GetInstalledVersion();
            var installed = current is not null && driver.IsServicePresent();
            if (installed && IsSameVersion(current!, release.Tag))
            {
                DrvUpdateStatusText.Text = $"{Loc.T("UpdateUpToDate")} ({release.Tag})";
                return;
            }

            DrvUpdateStatusText.Text = Loc.T("UpdateDownloading");
            var progress = new Progress<int>(p =>
                DrvUpdateStatusText.Text = $"{Loc.T("UpdateDownloading")} {p}%");
            await driver.DownloadAndInstallAsync(release, progress);

            RefreshDriverStatus();
            DrvUpdateStatusText.Text = driver.IsInstalled
                ? $"{Loc.T("DrvDone")}: {release.Tag}"
                : Loc.T("DrvNotInstalled");
        }
        catch (Exception ex)
        {
            DrvUpdateStatusText.Text = $"{Loc.T("UpdateFailed")}: {ex.Message}";
        }
        finally
        {
            DrvCheckBtn.IsEnabled = true;
        }
    }

    // ---------------- Подключение ----------------

    private void Endpoint_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        GuiState.Instance.Endpoint = EndpointBox.Text;
        ProxyMonitorService.Instance.SetEndpoint(EndpointBox.Text);
        GuiState.Instance.RequestApply();
    }

    private void Auth_TextChanged(object sender, TextChangedEventArgs e) => ApplyAuth();

    private void Auth_PasswordChanged(object sender, RoutedEventArgs e) => ApplyAuth();

    private void ApplyAuth()
    {
        if (_loading) return;
        GuiState.Instance.Config.SetAuth(UsernameBox.Text, PasswordBox.Password);
        GuiState.Instance.RequestApply();
    }

    // ---------------- Папка логов ----------------

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = System.IO.Path.Combine(GuiState.Instance.Config.CoreDirectory, "logs");
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start("explorer.exe", $"\"{dir}\"");
        }
        catch { }
    }

    // ---------------- Обновления ядра ----------------

    private void RefreshCurrentVersion()
    {
        var svc = new UpdateService { CoreDirectory = GuiState.Instance.Config.CoreDirectory };
        CurrentVersionText.Text = $"{Loc.T("CurrentVersion")}: {svc.GetCurrentVersion()}";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesBtn.IsEnabled = false;
        var svc = new UpdateService { CoreDirectory = GuiState.Instance.Config.CoreDirectory };
        try
        {
            UpdateStatusText.Text = Loc.T("UpdateChecking");
            var release = await svc.CheckAsync();
            var current = svc.GetCurrentVersion();

            if (release is null)
            {
                UpdateStatusText.Text = Loc.T("UpdateFailed");
                return;
            }

            if (IsSameVersion(current, release.Tag))
            {
                UpdateStatusText.Text = $"{Loc.T("UpdateUpToDate")} ({release.Tag})";
                return;
            }

            var answer = MessageBox.Show(Window.GetWindow(this),
                $"{Loc.T("CurrentVersion")}: {current}\nGitHub: {release.Tag}\n\n{release.AssetName}",
                "ProxiFyre", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                UpdateStatusText.Text = release.Tag;
                return;
            }

            var progress = new Progress<int>(p =>
                UpdateStatusText.Text = $"{Loc.T("UpdateDownloading")} {p}%");
            var zip = await svc.DownloadAsync(release, progress);

            UpdateStatusText.Text = Loc.T("UpdateApplying");
            await svc.ApplyAsync(zip);

            UpdateStatusText.Text = $"{Loc.T("UpdateDone")}: {release.Tag}";
            RefreshCurrentVersion();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"{Loc.T("UpdateFailed")}: {ex.Message}";
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private static bool IsSameVersion(string current, string tag)
    {
        var norm = static (string s) =>
            Version.TryParse(s.Trim().TrimStart('v', 'V'), out var v) ? v : new Version(0, 0);
        return norm(current) >= norm(tag);
    }

    // ---------------- Сеть и протоколы ----------------

    private void Network_Changed(object sender, RoutedEventArgs e) => ApplyNetwork();

    private void Network_TextChanged(object sender, TextChangedEventArgs e) => ApplyNetwork();

    private void ApplyNetwork()
    {
        if (_loading) return;
        GuiState.Instance.Config.SetNetworkOptions(new NetworkOptions
        {
            Tcp = TcpToggle.IsChecked == true,
            Udp = UdpToggle.IsChecked == true,
            IPv4 = IPv4Toggle.IsChecked == true,
            IPv6 = IPv6Toggle.IsChecked == true,
            BypassLan = BypassLanToggle.IsChecked == true,
            Transport = TransportBox.SelectedIndex == 1 ? "TLS" : "TCP",
            TlsServerName = TlsServerNameBox.Text,
            TlsPinnedSha256 = TlsPinnedBox.Text,
            TlsAllowInvalidCertificate = TlsAllowInvalidToggle.IsChecked == true
        });
        GuiState.Instance.RequestApply();
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        ConnHeader.Text = Loc.T("ConnCard");
        EndpointLabel.Text = Loc.T("EndpointLabel");
        UsernameLabel.Text = Loc.T("UsernameLabel");
        PasswordLabel.Text = Loc.T("PasswordLabel");

        AppHeader.Text = Loc.T("AppCard");
        CheckUpdatesText.Text = Loc.T("CheckUpdates");
        RefreshCurrentVersion();
        DrvHeader.Text = Loc.T("DrvHeader");
        DrvCheckText.Text = Loc.T("DrvCheckInstall");
        RefreshDriverStatus();
        LogsFolderLabel.Text = Loc.T("LogsFolderLabel");
        OpenLogsFolderText.Text = Loc.T("OpenLogsFolder");

        NetHeader.Text = Loc.T("NetCard");
        BypassLanToggle.Content = Loc.T("BypassLan");
        TlsExpander.Header = Loc.T("TlsHeader");
        TransportLabel.Text = Loc.T("TransportLabel");
        TlsAllowInvalidToggle.Content = Loc.T("TlsAllowInvalid");
    }
}
