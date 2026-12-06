using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ProxiGUI.Localization;
using ProxiGUI.Services;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using UserControl = System.Windows.Controls.UserControl;
using UiButton = Wpf.Ui.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Orientation = System.Windows.Controls.Orientation;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Zapret — Стратегии»: статус, компактный список, поиск, избранное, тесты.</summary>
public partial class ZapretMainView : UserControl
{
    private bool _busy;
    private CancellationTokenSource? _testCts;
    private string _search = "";

    private static readonly SolidColorBrush GreenBrush = new(Color.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly SolidColorBrush GrayBrush = new(Color.FromRgb(0x8B, 0x94, 0x9E));
    private static readonly SolidColorBrush OrangeBrush = new(Color.FromRgb(0xF0, 0x88, 0x3E));
    private static readonly SolidColorBrush RedBrush = new(Color.FromRgb(0xE5, 0x53, 0x53));
    private static readonly SolidColorBrush RowBackground = new(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush StarGray = new(Color.FromRgb(0x6E, 0x76, 0x81));

    public ZapretMainView()
    {
        InitializeComponent();

        ZapretService.Instance.StateChanged += (_, _) => Dispatcher.Invoke(UpdateStatusUi);
        Loc.Changed += ApplyLocalization;

        Loaded += (_, _) =>
        {
            ApplyLocalization();
            RefreshAll();
        };
    }

    private void RefreshAll()
    {
        var installed = ZapretService.Instance.IsInstalled;
        NotInstalledCard.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        StatusCard.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        StrategiesCard.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;

        UpdateStatusUi();
        if (installed) RebuildStrategyList();
    }

    // ---------------- Статус ----------------

    private void UpdateStatusUi()
    {
        var engine = ZapretService.Instance;
        var running = engine.IsRunning;
        EngineDot.Fill = running ? GreenBrush : GrayBrush;
        EngineText.Text = running ? Loc.T("ZpEngineRunning") : Loc.T("ZpEngineStopped");
        ToggleButton.Content = running ? Loc.T("Stop") : Loc.T("Start");
        ActiveStrategyText.Text = running && engine.ActiveStrategy is not null
            ? engine.ActiveStrategy
            : "";

        var external = !running && engine.IsExternalWinws2Running();
        ExternalNote.Visibility = external ? Visibility.Visible : Visibility.Collapsed;

        HighlightActiveRow();
    }

    private void HighlightActiveRow()
    {
        var engine = ZapretService.Instance;
        foreach (var child in StrategyList.Children)
        {
            if (child is not Border { Tag: ZapretStrategy s } row) continue;
            var active = string.Equals(
                engine.ActiveStrategy ?? SettingsService.Current.ZapretStrategy,
                s.Name, StringComparison.OrdinalIgnoreCase);
            row.BorderBrush = active ? GreenBrush : System.Windows.Media.Brushes.Transparent;
            row.BorderThickness = new Thickness(active ? 1 : 0);
        }
    }

    // ---------------- Запуск / остановка ----------------

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var engine = ZapretService.Instance;
        if (engine.IsRunning)
        {
            Task.Run(() => engine.Stop());
            return;
        }

        var saved = SettingsService.Current.ZapretStrategy;
        var strategies = engine.ScanStrategies();
        var strategy = strategies.FirstOrDefault(s =>
            string.Equals(s.Name, saved, StringComparison.OrdinalIgnoreCase))
            ?? strategies.FirstOrDefault();
        if (strategy is null) return;

        // Ничего не было выбрано — предупреждаем, что взяли первую из списка.
        if (!string.Equals(strategy.Name, saved, StringComparison.OrdinalIgnoreCase))
            MainWindow.Toast(Loc.T("ZpAutoPickedTitle"),
                string.Format(Loc.T("ZpAutoPickedText"), strategy.Name),
                Wpf.Ui.Controls.ControlAppearance.Info);

        LaunchStrategy(strategy);
    }

    private void LaunchStrategy(ZapretStrategy strategy)
    {
        Task.Run(() =>
        {
            var engine = ZapretService.Instance;
            if (!engine.Start(strategy, out var error))
            {
                if (error is not null)
                    Dispatcher.Invoke(() => MessageBox.Show(Window.GetWindow(this), error, "RelayBox",
                        MessageBoxButton.OK, MessageBoxImage.Warning));
                return;
            }
            SettingsService.Current.ZapretStrategy = strategy.Name;
            SettingsService.Save();
            Dispatcher.Invoke(HighlightActiveRow);
        });
    }

    // ---------------- Список стратегий ----------------

    private void RebuildStrategyList()
    {
        StrategyList.Children.Clear();
        var engine = ZapretService.Instance;
        var favorites = SettingsService.Current.ZapretFavorites;

        var strategies = engine.ScanStrategies()
            .Where(s => _search.Length == 0 ||
                        s.Name.Contains(_search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => favorites.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();

        // Натуральная сортировка уже в ScanStrategies; OrderByDescending стабилен —
        // избранные окажутся наверху, порядок внутри групп сохранится.
        foreach (var strategy in strategies)
            StrategyList.Children.Add(BuildStrategyRow(strategy, favorites));

        HighlightActiveRow();
    }

    private Border BuildStrategyRow(ZapretStrategy strategy, List<string> favorites)
    {
        var isFav = favorites.Contains(strategy.Name, StringComparer.OrdinalIgnoreCase);

        // Звёздочка избранного
        var star = new TextBlock
        {
            Text = isFav ? "★" : "☆",
            FontSize = 13,
            Foreground = isFav ? OrangeBrush : StarGray,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Margin = new Thickness(2, 0, 6, 0),
            Tag = strategy,
            ToolTip = Loc.T("ZpFavorite")
        };
        star.MouseLeftButtonUp += Star_Click;

        var nameText = new TextBlock
        {
            Text = strategy.Name,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var resultText = new TextBlock
        {
            FontSize = 11.5,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, // чтобы вся область ловила клик
            Cursor = Cursors.Hand
        };
        // Клик по результату — подробный разбор (не проваливается в выбор строки).
        resultText.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowDetails(strategy);
        };
        ApplyTestResult(strategy, resultText);

        var testBtn = new UiButton
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
            Padding = new Thickness(8, 1, 8, 1),
            FontSize = 11.5,
            Content = Loc.T("ZpTest"),
            Tag = strategy
        };
        testBtn.Click += TestOne_Click;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(nameText);
        left.Children.Add(resultText);

        Grid.SetColumn(star, 0);
        Grid.SetColumn(left, 1);
        Grid.SetColumn(testBtn, 2);
        grid.Children.Add(star);
        grid.Children.Add(left);
        grid.Children.Add(testBtn);

        // Клик по строке выбирает активную стратегию (подсветка рамкой).
        var row = new Border
        {
            Tag = strategy,
            Background = RowBackground,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 4, 3),
            Margin = new Thickness(0, 0, 0, 3),
            Cursor = Cursors.Hand,
            Child = grid
        };
        row.MouseLeftButtonUp += Row_Click;
        return row;
    }

    private void Row_Click(object sender, MouseButtonEventArgs e)
    {
        // Игнорируем клики, пришедшие с кнопки «Тест» внутри строки.
        if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;
        if (sender is not Border { Tag: ZapretStrategy strategy }) return;

        SettingsService.Current.ZapretStrategy = strategy.Name;
        SettingsService.Save();

        var engine = ZapretService.Instance;
        if (engine.IsRunning &&
            !string.Equals(engine.ActiveStrategy, strategy.Name, StringComparison.OrdinalIgnoreCase))
        {
            Task.Run(() =>
            {
                engine.Start(strategy, out _);
                Dispatcher.Invoke(HighlightActiveRow);
            });
        }
        else
        {
            HighlightActiveRow();
        }
    }

    /// <summary>Поднимаемся по визуальному дереву: если источник клика внутри Button — это не клик по строке.</summary>
    private static bool IsInsideButton(DependencyObject d)
    {
        while (d is not null)
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
            if (d is Border { Tag: ZapretStrategy }) return false; // дошли до строки
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void Star_Click(object sender, MouseButtonEventArgs e)
    {        e.Handled = true; // не проваливаемся в клик по строке
        if (sender is not FrameworkElement { Tag: ZapretStrategy strategy }) return;

        var favorites = SettingsService.Current.ZapretFavorites;
        var existing = favorites.FirstOrDefault(f =>
            string.Equals(f, strategy.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) favorites.Remove(existing);
        else favorites.Add(strategy.Name);
        SettingsService.Save();

        RebuildStrategyList();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _search = SearchBox.Text.Trim();
        if (ZapretService.Instance.IsInstalled)
            RebuildStrategyList();
    }

    private void ApplyTestResult(ZapretStrategy strategy, TextBlock target)
    {
        if (!ZapretTestService.Instance.Results.TryGetValue(strategy.Name, out var result))
            return;

        if (result.HasError)
        {
            target.Text = Loc.T("ZpTestError");
            target.Foreground = RedBrush;
            target.ToolTip = string.Join("\n", result.Errors);
            return;
        }

        // Вердикт — по обязательным группам (YouTube/Discord). Если тумблеры выключены,
        // показываем просто число открывшихся адресов.
        target.Text = RequiredSummary(result);
        target.Foreground = result.Passed ? GreenBrush : OrangeBrush;
        target.ToolTip = Loc.T("ZpTestDetailsHint");
    }

    /// <summary>«YouTube ✓ · Discord ✗» — статус обязательных групп; иначе «N/M ОК».</summary>
    private static string RequiredSummary(ZapretTestResult result)
    {
        var groups = result.RequiredGroups;
        if (groups.Count == 0)
            return string.Format(Loc.T("ZpTestResult"), result.Ok, result.Total);
        return string.Join("   ", groups.Select(g => g.Group + (g.Ok ? " ✓" : " ✗")));
    }

    /// <summary>Подробный разбор результатов стратегии: список целей со статусами.</summary>
    private async void ShowDetails(ZapretStrategy strategy)
    {
        if (Window.GetWindow(this) is not MainWindow window) return;
        if (!ZapretTestService.Instance.Results.TryGetValue(strategy.Name, out var result)) return;

        var dialog = new Wpf.Ui.Controls.ContentDialog(window.DialogHostControl)
        {
            Title = strategy.Name,
            Content = BuildDetailsPanel(result),
            CloseButtonText = Loc.T("ZpTestClose")
        };
        await dialog.ShowAsync();
    }

    private static UIElement BuildDetailsPanel(ZapretTestResult result)
    {
        // Отступ справа под оверлейный скроллбар ContentDialog — иначе он перекрывает статус.
        var root = new StackPanel { MinWidth = 420, MaxWidth = 560, Margin = new Thickness(0, 0, 14, 0) };

        if (result.HasError)
        {
            root.Children.Add(new TextBlock
            {
                Text = string.Join("\n", result.Errors),
                TextWrapping = TextWrapping.Wrap,
                Foreground = OrangeBrush,
                FontSize = 13
            });
            return root;
        }

        if (result.RequiredGroups.Count > 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = RequiredSummary(result),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 2)
            });
            root.Children.Add(new TextBlock
            {
                Text = string.Format(Loc.T("ZpTestDetailsExtra"), result.OptionalOk, result.OptionalTotal),
                Opacity = 0.75,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
        else
        {
            root.Children.Add(new TextBlock
            {
                Text = string.Format(Loc.T("ZpTestDetailsAll"), result.Ok, result.Total),
                Opacity = 0.75,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        var list = new StackPanel();
        // Обязательные цели сверху, дальше — по порядку файла.
        foreach (var t in result.Targets.OrderByDescending(t => t.Required))
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = t.Name,
                FontSize = 13,
                FontWeight = t.Required ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            left.Children.Add(new TextBlock
            {
                Text = !t.IsOk && !string.IsNullOrEmpty(t.Note)
                    ? $"{t.Address}  ({t.Note})"
                    : t.Address,
                FontSize = 11.5,
                Opacity = 0.6,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(left, 0);

            var status = new TextBlock
            {
                Text = StatusText(t),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Margin = new Thickness(12, 0, 0, 0),
                Foreground = t.IsOk ? GreenBrush : (t.IsPing ? OrangeBrush : RedBrush)
            };
            Grid.SetColumn(status, 1);

            row.Children.Add(left);
            row.Children.Add(status);
            list.Children.Add(row);
        }

        // Скролл обеспечивает сам ContentDialog — свой ScrollViewer не добавляем,
        // иначе получается два ползунка.
        root.Children.Add(list);
        return root;
    }

    private static string StatusText(ZapretTargetResult t)
    {
        if (t.IsPing)
            return t.IsOk ? $"{t.PingMs} ms" : Loc.T("ZpTestStatusTimeout");
        return t.IsOk ? Loc.T("ZpTestStatusOk") : Loc.T("ZpTestStatusError");
    }

    // ---------------- Тесты ----------------

    private async void TestOne_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as FrameworkElement)?.Tag is not ZapretStrategy strategy) return;
        await RunTestsAsync(new List<ZapretStrategy> { strategy });
    }

    private async void TestAll_Click(object sender, RoutedEventArgs e)
    {
        // Во время прогона эта же кнопка работает как «Остановить».
        if (_busy)
        {
            _testCts?.Cancel();
            return;
        }
        var strategies = ZapretService.Instance.ScanStrategies();
        if (strategies.Count == 0) return;
        await RunTestsAsync(strategies);
    }

    private async Task RunTestsAsync(List<ZapretStrategy> strategies)
    {
        _busy = true;
        _testCts = new CancellationTokenSource();
        var token = _testCts.Token;
        TestAllBtn.IsEnabled = true; // кнопка активна: во время прогона она «Остановить»
        ToggleButton.IsEnabled = false;
        TestProgress.Visibility = Visibility.Visible;
        TestProgress.Value = 0;
        TestSummary.Visibility = Visibility.Collapsed;
        TestAllText.Text = Loc.T("ZpTestStop");

        var passed = 0;
        var stopped = false;
        string? firstError = null;
        try
        {
            for (var i = 0; i < strategies.Count; i++)
            {
                if (token.IsCancellationRequested) { stopped = true; break; }

                // Весь тест — строго в фоновом потоке, UI не блокируется.
                var strategy = strategies[i];
                var result = await Task.Run(async () =>
                {
                    try { return await ZapretTestService.Instance.TestStrategyAsync(strategy, token); }
                    catch (OperationCanceledException) { return ZapretTestResult.Error("тест остановлен"); }
                    catch (Exception ex)
                    {
                        return ZapretTestResult.Error(ex.Message);
                    }
                });

                // Прервали — не учитываем текущую стратегию и выходим.
                if (token.IsCancellationRequested) { stopped = true; break; }

                if (result.Passed) passed++;
                if (result.HasError && firstError is null)
                    firstError = result.Errors.FirstOrDefault();
                TestProgress.Value = (i + 1) * 100.0 / strategies.Count;
                RebuildStrategyList();
            }

            if (stopped)
            {
                TestSummary.Text = Loc.T("ZpTestStopped");
            }
            else
            {
                var summary = string.Format(Loc.T("ZpTestSummary"), passed, strategies.Count);
                // Если ничего не прошло и была ошибка запуска — покажем её причину, а не только счёт.
                if (passed == 0 && firstError is not null)
                    summary += "  ·  " + firstError;
                TestSummary.Text = summary;
            }
            TestSummary.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            TestSummary.Text = ex.Message;
            TestSummary.Visibility = Visibility.Visible;
        }
        finally
        {
            _testCts?.Dispose();
            _testCts = null;
            TestProgress.Visibility = Visibility.Collapsed;
            TestAllText.Text = Loc.T("ZpTestAll");
            TestAllBtn.IsEnabled = true;
            ToggleButton.IsEnabled = true;
            _busy = false;
        }
    }

    // ---------------- Скачивание сборки ----------------

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        DownloadBtn.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        DownloadStatus.Text = Loc.T("ZpDownloading");

        try
        {
            var release = await ZapretUpdateService.Instance.CheckAsync();
            if (release is null)
            {
                DownloadStatus.Text = Loc.T("ZpDownloadFailed");
                return;
            }
            var progress = new Progress<int>(p => DownloadProgress.Value = p);
            var zip = await ZapretUpdateService.Instance.DownloadAsync(release, progress);
            await ZapretUpdateService.Instance.ApplyAsync(zip, release.Tag);

            DownloadStatus.Text = Loc.T("ZpDownloadDone");
            RefreshAll();
        }
        catch
        {
            DownloadStatus.Text = Loc.T("ZpDownloadFailed");
        }
        finally
        {
            DownloadBtn.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }
    }

    // ---------------- Локализация ----------------

    private void ApplyLocalization()
    {
        NotInstalledTitle.Text = Loc.T("ZpNotInstalled");
        NotInstalledDesc.Text = Loc.T("ZpNotInstalledDesc");
        DownloadText.Text = Loc.T("ZpDownload");
        StrategiesHeader.Text = Loc.T("ZpStrategies");
        TestAllText.Text = Loc.T("ZpTestAll");
        ExternalNote.Text = Loc.T("ZpEngineExternal");
        SearchBox.PlaceholderText = Loc.T("ZpSearchPlaceholder");
        UpdateStatusUi();
    }
}
