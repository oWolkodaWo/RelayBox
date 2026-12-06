using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ProxiGUI.Localization;
using ProxiGUI.Models;
using ProxiGUI.Services;
using Forms = System.Windows.Forms;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Приложения»: список правил проксирования и кнопки добавления.</summary>
public partial class MainView : UserControl
{
    private readonly ICollectionView _view;

    public MainView()
    {
        InitializeComponent();

        // Фильтр поиска живёт в представлении и не трогает саму коллекцию правил.
        _view = CollectionViewSource.GetDefaultView(GuiState.Instance.Entries);
        _view.Filter = FilterEntry;
        EntriesList.ItemsSource = _view;

        GuiState.Instance.Entries.CollectionChanged += (_, _) => UpdateEmptyState();
        Loc.Changed += ApplyLocalization;

        Loaded += (_, _) =>
        {
            ApplyLocalization();
            UpdateEmptyState();
        };
    }

    private bool FilterEntry(object item)
    {
        if (item is not AppEntry entry) return false;
        var query = SearchBox?.Text?.Trim();
        if (string.IsNullOrEmpty(query)) return true;
        return entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (entry.Match?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _view.Refresh();
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        if (GuiState.Instance.Entries.Count == 0)
        {
            EmptyText.Text = Loc.T("EmptyList");
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        var shown = _view.Cast<AppEntry>().Count();
        EmptyText.Text = Loc.T("AppsNoMatch");
        EmptyText.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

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

    // ---------------- Массовые действия ----------------

    private void EnableAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in GuiState.Instance.Entries) entry.Enabled = true;
    }

    private void DisableAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in GuiState.Instance.Entries) entry.Enabled = false;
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
        EnableAllText.Text = Loc.T("AppsEnableAll");
        DisableAllText.Text = Loc.T("AppsDisableAll");
        SearchBox.PlaceholderText = Loc.T("AppsSearchPlaceholder");
        EmptyText.Text = Loc.T("EmptyList");
        foreach (var entry in GuiState.Instance.Entries)
            entry.RefreshLocalized();
    }
}
