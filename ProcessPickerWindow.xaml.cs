using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ProxiGUI.Helpers;
using Wpf.Ui.Controls;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ProxiGUI;

public partial class ProcessPickerWindow : FluentWindow
{
    public sealed record RunningApp(string ProcessName, string Title, string? ExePath, ImageSource? Icon);

    public List<RunningApp> SelectedApps { get; private set; } = new();

    private List<RunningApp> _all = new();

    public ProcessPickerWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;

        Title = Localization.Loc.T("PickerTitle");
        SearchBox.PlaceholderText = Localization.Loc.T("PickerSearch");
        HintText.Text = Localization.Loc.T("PickerHint");
        CancelBtn.Content = Localization.Loc.T("Cancel");
        AddBtn.Content = Localization.Loc.T("PickerAdd");
        LoadingText.Text = Localization.Loc.T("PickerLoading");
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _all = await Task.Run(CollectRunningApps);
        LoadingText.Visibility = Visibility.Collapsed;
        RefreshList();
    }

    private static List<RunningApp> CollectRunningApps()
    {
        var list = new List<RunningApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle))
                    continue;
                // Один процесс на приложение — не засоряем список дубликатами окон.
                if (!seen.Add(p.ProcessName))
                    continue;

                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* 32/64-бит или защищённый процесс */ }

                list.Add(new RunningApp(
                    p.ProcessName,
                    p.MainWindowTitle,
                    path,
                    path is not null ? IconHelper.GetAppIcon(path) : null));
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }

        return list.OrderBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void RefreshList()
    {
        var filter = SearchBox?.Text?.Trim();
        var items = string.IsNullOrEmpty(filter)
            ? _all
            : _all.Where(a =>
                a.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                a.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        ProcessList.ItemsSource = items;
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => RefreshList();

    // Быстрый ручной ввод: Enter добавляет введённое имя процесса,
    // даже если программы сейчас нет в списке запущенных.
    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var name = SearchBox.Text.Trim();
        if (name.Length == 0) return;

        SelectedApps = new List<RunningApp> { new(NormalizeName(name), name, null, null) };
        DialogResult = true;
    }

    private static string NormalizeName(string name)
        => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private void AddSelected_Click(object sender, RoutedEventArgs e)
    {
        SelectedApps = ProcessList.SelectedItems.Cast<RunningApp>().ToList();
        if (SelectedApps.Count == 0) return;
        DialogResult = true;
    }

    private void ProcessList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProcessList.SelectedItem is not RunningApp app) return;
        SelectedApps = new List<RunningApp> { app };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
        => DialogResult = false;
}
