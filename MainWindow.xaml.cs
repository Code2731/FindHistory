using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

namespace FindHistory;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _dismissSuggestions;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        SourceInitialized += OnSourceInitialized;
        ThemeManager.ThemeChanged += OnThemeChanged;
        Closed += OnClosed;
        SearchBox.GotKeyboardFocus += OnSearchBoxGotKeyboardFocus;
        SearchBox.LostKeyboardFocus += OnSearchBoxLostKeyboardFocus;
        SearchBox.PreviewKeyDown += OnSearchBoxPreviewKeyDown;
        Loaded += OnWindowLoaded;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ThemeManager.ApplyWindowChrome(this);

    private void OnWindowLoaded(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
        }));

    private void OnClosed(object? sender, EventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SearchSuggestions) or nameof(MainViewModel.SearchText))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, UpdateSearchSuggestionsPopup);
        }
    }

    private void OnSearchBoxGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _dismissSuggestions = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, UpdateSearchSuggestionsPopup);
    }

    private void OnSearchBoxLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!SearchBox.IsKeyboardFocusWithin &&
                !SearchSuggestionsPopup.IsMouseOver &&
                !SearchSuggestionsList.IsKeyboardFocusWithin)
            {
                SearchSuggestionsPopup.IsOpen = false;
                SearchSuggestionsList.SelectedIndex = -1;
            }
        });
    }

    private void UpdateSearchSuggestionsPopup()
    {
        var shouldOpen = !_dismissSuggestions &&
                         SearchBox.IsKeyboardFocusWithin &&
                         _viewModel.SearchSuggestions.Count > 0;
        if (shouldOpen)
        {
            SearchSuggestionsBorder.Width = Math.Max(SearchBox.ActualWidth, 280);
            if (!SearchSuggestionsPopup.IsOpen)
            {
                SearchSuggestionsList.SelectedIndex = -1;
            }
            SearchSuggestionsPopup.IsOpen = true;
        }
        else
        {
            SearchSuggestionsPopup.IsOpen = false;
            SearchSuggestionsList.SelectedIndex = -1;
        }
    }

    private void OnSearchBoxPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.Up or Key.Enter or Key.Escape or Key.Delete))
        {
            _dismissSuggestions = false;
            return;
        }
        if (e.Key == Key.Escape && SearchSuggestionsPopup.IsOpen)
        {
            SearchSuggestionsPopup.IsOpen = false;
            SearchSuggestionsList.SelectedIndex = -1;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _viewModel.ClearSearchCommand.CanExecute(null))
        {
            ClearSearchText();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _viewModel.ClearFiltersCommand.CanExecute(null))
        {
            _dismissSuggestions = true;
            _viewModel.ClearFiltersCommand.Execute(null);
            SearchSuggestionsPopup.IsOpen = false;
            SearchSuggestionsList.SelectedIndex = -1;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete)
        {
            if (SearchSuggestionsPopup.IsOpen &&
                SearchSuggestionsList.SelectedItem is string suggestion)
            {
                RemoveRecentSearchSuggestion(suggestion);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Down && SearchSuggestionsPopup.IsOpen)
        {
            var count = SearchSuggestionsList.Items.Count;
            if (count > 0)
            {
                SearchSuggestionsList.SelectedIndex = Math.Min(count - 1,
                    SearchSuggestionsList.SelectedIndex + 1);
                SearchSuggestionsList.ScrollIntoView(SearchSuggestionsList.SelectedItem);
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up && SearchSuggestionsPopup.IsOpen)
        {
            var count = SearchSuggestionsList.Items.Count;
            if (count > 0)
            {
                SearchSuggestionsList.SelectedIndex = SearchSuggestionsList.SelectedIndex <= 0
                    ? -1
                    : SearchSuggestionsList.SelectedIndex - 1;
                if (SearchSuggestionsList.SelectedItem is not null)
                {
                    SearchSuggestionsList.ScrollIntoView(SearchSuggestionsList.SelectedItem);
                }
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            if (SearchSuggestionsPopup.IsOpen && SearchSuggestionsList.SelectedItem is string suggestion)
            {
                ApplySearchSuggestion(suggestion);
            }
            else
            {
                _dismissSuggestions = true;
                _viewModel.CommitCurrentSearch();
                SearchSuggestionsPopup.IsOpen = false;
                SearchSuggestionsList.SelectedIndex = -1;
            }
            e.Handled = true;
        }
    }

    private void OnSearchSuggestionMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin &&
            FindAncestor<System.Windows.Controls.Button>(origin) is not null)
        {
            return;
        }
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(SearchSuggestionsList, source) is not ListBoxItem
            {
                DataContext: string suggestion
            })
        {
            return;
        }
        ApplySearchSuggestion(suggestion);
        e.Handled = true;
    }

    private void OnRemoveRecentSearchClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { DataContext: string suggestion })
        {
            RemoveRecentSearchSuggestion(suggestion);
            e.Handled = true;
        }
    }

    private void RemoveRecentSearchSuggestion(string suggestion)
    {
        _dismissSuggestions = false;
        _viewModel.RemoveRecentSearch(suggestion);
        SearchSuggestionsList.SelectedIndex = -1;
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
        UpdateSearchSuggestionsPopup();
    }

    private void ApplySearchSuggestion(string suggestion)
    {
        _dismissSuggestions = true;
        _viewModel.ApplySearchSuggestion(suggestion);
        SearchSuggestionsPopup.IsOpen = false;
        SearchSuggestionsList.SelectedIndex = -1;
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    private void OnRemoveSavedSearchClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSavedSearch is not { } savedSearch)
        {
            return;
        }
        var answer = System.Windows.MessageBox.Show(
            this,
            LocalizationManager.Instance.Format(
                "'{0}' 저장 검색을 삭제할까요?",
                "Delete saved search '{0}'?",
                savedSearch.Name),
            LocalizationManager.Instance.Translate("저장 검색 삭제"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes &&
            _viewModel.RemoveSavedSearchCommand.CanExecute(null))
        {
            _viewModel.RemoveSavedSearchCommand.Execute(null);
        }
    }

    private void OnClearRecentSearchesClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SearchSuggestions.Count == 0)
        {
            return;
        }
        var answer = System.Windows.MessageBox.Show(
            this,
            LocalizationManager.Instance.Translate("최근 검색어를 모두 지울까요?"),
            LocalizationManager.Instance.Translate("최근 검색어"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            SearchBox.Focus();
            return;
        }
        _dismissSuggestions = true;
        _viewModel.ClearRecentSearches();
        SearchSuggestionsPopup.IsOpen = false;
        SearchSuggestionsList.SelectedIndex = -1;
        SearchBox.Focus();
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is null)
        {
            return;
        }
        ExecuteCommand(_viewModel.OpenCommand);
    }

    private void OnResultsGridPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row?.Item is not RecentItem item)
        {
            return;
        }
        ResultsGrid.SelectedItem = item;
        _viewModel.SelectedItem = item;
        row.IsSelected = true;
        row.Focus();
    }

    private void OnResultContextOpenClick(object sender, RoutedEventArgs e) =>
        ExecuteCommand(_viewModel.OpenCommand);

    private void OnResultContextRevealClick(object sender, RoutedEventArgs e) =>
        ExecuteCommand(_viewModel.RevealCommand);

    private void OnResultContextCopyPathClick(object sender, RoutedEventArgs e) =>
        ExecuteCommand(_viewModel.CopyPathCommand);

    private void OnResultContextCopyNameClick(object sender, RoutedEventArgs e) =>
        ExecuteCommand(_viewModel.CopyNameCommand);

    private void OnResultContextCheckExistenceClick(object sender, RoutedEventArgs e) =>
        ExecuteCommand(_viewModel.CheckExistenceCommand);

    private void OnResultContextDeleteClick(object sender, RoutedEventArgs e) =>
        ExecuteCommand(_viewModel.DeleteHistoryCommand);

    private async void OnResultContextDetailsClick(object sender, RoutedEventArgs e) =>
        await ShowSelectedItemDetailsAsync();

    private async void OnResultContextExcludeFolderClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedItem is not { } item)
        {
            return;
        }
        var folder = ExcludedFolderPathRules.GetExcludedFolderForTarget(item.TargetPath);
        if (folder is null)
        {
            System.Windows.MessageBox.Show(
                this,
                LocalizationManager.Instance.Translate("폴더가 있는 항목만 제외할 수 있습니다."),
                LocalizationManager.Instance.Translate("제외 폴더"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (ExcludedFolderPathRules.IsExcluded(folder, _viewModel.ExcludedFolders))
        {
            System.Windows.MessageBox.Show(
                this,
                LocalizationManager.Instance.Translate("이미 제외된 폴더입니다."),
                LocalizationManager.Instance.Translate("제외 폴더"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var answer = System.Windows.MessageBox.Show(
            this,
            LocalizationManager.Instance.Format(
                "이 폴더와 하위 폴더의 새 기록을 제외할까요?\n\n{0}",
                "Exclude new history from this folder and its subfolders?\n\n{0}",
                folder),
            LocalizationManager.Instance.Translate("제외 폴더"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }
        if (!await _viewModel.AddExcludedFolderAsync(folder))
        {
            System.Windows.MessageBox.Show(
                this, _viewModel.StatusText,
                LocalizationManager.Instance.Translate("제외 폴더"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }
            source = source is FrameworkContentElement content
                ? content.Parent
                : System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private static void ExecuteCommand(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private void OnDatabaseSettingsClick(object sender, RoutedEventArgs e)
    {
        var window = new StorageSettingsWindow(_viewModel) { Owner = this };
        window.ShowDialog();
    }

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        var window = new DiagnosticsWindow(_viewModel) { Owner = this };
        window.ShowDialog();
    }

    private void OnProjectsClick(object sender, RoutedEventArgs e) =>
        new ProjectSettingsWindow(_viewModel) { Owner = this }.ShowDialog();

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ClearSearchCommand.CanExecute(null))
        {
            ClearSearchText();
        }
        SearchBox.Focus();
    }

    private void ClearSearchText()
    {
        _dismissSuggestions = true;
        _viewModel.ClearSearchCommand.Execute(null);
        SearchSuggestionsPopup.IsOpen = false;
        SearchSuggestionsList.SelectedIndex = -1;
        SearchBox.CaretIndex = 0;
    }

    private async void OnItemDetailsClick(object sender, RoutedEventArgs e) =>
        await ShowSelectedItemDetailsAsync();

    private async Task ShowSelectedItemDetailsAsync()
    {
        if (_viewModel.SelectedItem is null)
        {
            return;
        }

        try
        {
            var report = await _viewModel.BuildSelectedItemDetailsReportAsync();
            new ItemDetailsWindow(
                LocalizationManager.Instance.Translate("항목 상세"), report)
            {
                Owner = this
            }.ShowDialog();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                LocalizationManager.Instance.Translate(
                    $"상세 정보를 불러오지 못했습니다.\n\n{ex.Message}"),
                LocalizationManager.Instance.Translate("항목 상세"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnResultsGridPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.OpenCommand.CanExecute(null))
        {
            _viewModel.OpenCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Apps or Key.F10) ||
            (e.Key == Key.F10 && Keyboard.Modifiers != ModifierKeys.Shift) ||
            ResultsGrid.SelectedItem is not { } selectedItem)
        {
            return;
        }

        ResultsGrid.ScrollIntoView(selectedItem);
        ResultsGrid.UpdateLayout();
        if (ResultsGrid.ItemContainerGenerator.ContainerFromItem(selectedItem) is DataGridRow row &&
            row.ContextMenu is { } contextMenu)
        {
            contextMenu.PlacementTarget = row;
            contextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            contextMenu.HorizontalOffset = 0;
            contextMenu.VerticalOffset = 0;
            contextMenu.IsOpen = true;
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F1)
        {
            ShowKeyboardShortcuts();
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.K || e.Key == Key.F) &&
            Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.S &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) ==
            (ModifierKeys.Control | ModifierKeys.Shift) &&
            _viewModel.SaveSearchCommand.CanExecute(null))
        {
            _viewModel.SaveSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F5 && _viewModel.RefreshCommand.CanExecute(null))
        {
            _viewModel.RefreshCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.PageUp || e.Key == Key.PageDown) &&
            Keyboard.Modifiers == ModifierKeys.Control &&
            !IsTextEntryFocused())
        {
            var pageCommand = e.Key == Key.PageUp
                ? (ICommand)_viewModel.PreviousPageCommand
                : _viewModel.NextPageCommand;
            if (pageCommand.CanExecute(null))
            {
                pageCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.C &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) ==
            (ModifierKeys.Control | ModifierKeys.Shift) &&
            !IsTextEntryFocused() &&
            _viewModel.CopyPathCommand.CanExecute(null))
        {
            _viewModel.CopyPathCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.N &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) ==
            (ModifierKeys.Control | ModifierKeys.Shift) &&
            !IsTextEntryFocused() &&
            _viewModel.CopyNameCommand.CanExecute(null))
        {
            _viewModel.CopyNameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ShowKeyboardShortcuts()
    {
        static string T(string key) => LocalizationManager.Instance.Translate(key);
        var text = string.Join(Environment.NewLine,
            $"Ctrl+K / Ctrl+F — {T("검색창 포커스")}",
            $"Ctrl+Shift+S — {T("현재 검색 조건 저장")}",
            $"Ctrl+Shift+C — {T("선택 항목 전체 경로 복사")}",
            $"Ctrl+Shift+N — {T("선택 항목 파일 이름 복사")}",
            $"F5 — {T("최근 항목 새로고침")}",
            $"Ctrl+PageUp / Ctrl+PageDown — {T("이전 / 다음 페이지")}",
            $"Esc — {T("검색어 지우기, 검색어가 없으면 필터 초기화")}",
            $"Enter — {T("결과표에서 선택 항목 열기")}",
            $"Shift+F10 / {T("메뉴 키")} — {T("선택 행 우클릭 메뉴 열기")}",
            $"F1 — {T("이 단축키 목록")}");
        System.Windows.MessageBox.Show(this, text, T("키보드 단축키"),
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static bool IsTextEntryFocused() =>
        Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox;

    internal bool PrepareInactiveSelectionScreenshot()
    {
        if (ResultsGrid.Items.Count == 0)
        {
            return false;
        }

        ResultsGrid.SelectedIndex = 0;
        ResultsGrid.ScrollIntoView(ResultsGrid.SelectedItem);
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        return true;
    }

    private void OnSourceInitialized(object? sender, EventArgs e) =>
        ThemeManager.ApplyWindowChrome(this);
}
