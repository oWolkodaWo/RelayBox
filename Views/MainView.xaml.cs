using System.Collections.Specialized;
using System.Windows;
using ProxiGUI.Localization;
using ProxiGUI.Models;
using ProxiGUI.Services;
using Forms = System.Windows.Forms;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Приложения»: список правил проксирования и кнопки добавления.</summary>
public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();

        EntriesList.ItemsSource = GuiState.Instance.Entries;
        GuiState.Instance.Entries.CollectionChanged += (_, _) => UpdateEmptyState();
        Loc.Changed += ApplyLocalization;

        Loaded += (_, _) =>
        {
            ApplyLocalization();
            UpdateEmptyState();
        };
    }

    private void UpdateEmptyState()
        => EmptyText.Visibility = GuiState.Instance.Entries.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    // ---------------- Добавление ----------------

    private void AddFromRunning_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ProcessPickerWindow { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        foreach (var app in dialog.SelectedApps)
        {
            GuiState.Instance.AddEntry(app.ExePath is not null
                ? AppEntry.FromExePath(app.ExePath)
                : AppEntry.FromProcessName(app.ProcessName, null));
        }
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.OpenFileDialog
        {
            Title = "RelayBox",
            Filter = "*.exe|*.exe|*.*|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;

        foreach (var file in dialog.FileNames)
            GuiState.Instance.AddEntry(AppEntry.FromExePath(file));
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog();
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrEmpty(dialog.SelectedPath))
            return;

        GuiState.Instance.AddEntry(AppEntry.FromFolder(dialog.SelectedPath));
    }

    // ---------------- Карточки ----------------

    private void ModeBadge_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppEntry entry) return;
        entry.Mode = entry.Mode == MatchMode.ByName ? MatchMode.ExactPath : MatchMode.ByName;
    }

    private void DeleteEntry_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppEntry entry) return;
        GuiState.Instance.RemoveEntry(entry);
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        AppsHeader.Text = Loc.T("AppsHeader");
        AddRunningText.Text = Loc.T("AddRunning");
        AddExeText.Text = Loc.T("AddExe");
        AddFolderText.Text = Loc.T("AddFolder");
        EmptyText.Text = Loc.T("EmptyList");
        foreach (var entry in GuiState.Instance.Entries)
            entry.RefreshLocalized();
    }
}
