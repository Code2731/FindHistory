using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using FindHistory.Localization;
using FindHistory.ViewModels;

namespace FindHistory;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        SourceInitialized += OnSourceInitialized;
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not System.Windows.Controls.DataGridRow &&
               !ReferenceEquals(source, ResultsGrid))
        {
            source = source is FrameworkContentElement content
                ? content.Parent
                : System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        if (source is not System.Windows.Controls.DataGridRow) return;
        if (_viewModel.OpenCommand.CanExecute(null))
        {
            _viewModel.OpenCommand.Execute(null);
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

    private async void OnItemDetailsClick(object sender, RoutedEventArgs e)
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

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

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

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var enabled = 1;
        var darkModeAttribute = Environment.OSVersion.Version.Build >= 18985 ? 20 : 19;
        DwmSetWindowAttribute(handle, darkModeAttribute, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr windowHandle, int attribute,
        ref int attributeValue, int attributeSize);
}
