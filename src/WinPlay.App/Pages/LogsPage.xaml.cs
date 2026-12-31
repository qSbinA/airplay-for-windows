// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WinPlay.App.Localization;
using WinPlay.App.Services;
using WinPlay.App.Settings;
using WinPlay.App.Shell;
using WinPlay.App.ViewModels;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Pages;

/// <summary>
/// The log viewer. Follows new entries only while visible; keeps the newest line in view
/// unless the user scrolled up. Dropped (and disposed) by the navigator when the panel hides.
/// </summary>
public partial class LogsPage : UserControl, IDisposable
{
    private const double MinListHeight = 140;
    private const double MaxListHeight = 460;

    private readonly MainViewModel _main;
    private readonly LogsViewModel _vm;
    private readonly DispatcherTimer _noticeTimer;
    private ScrollViewer? _scroller;
    private bool _follow = true;
    private bool _scrollQueued;
    private bool _sizeQueued;
    private bool _exporting;
    private bool _disposed;

    public LogsPage(MainViewModel vm, Navigator nav)
    {
        _main = vm;
        _vm = new LogsViewModel(vm, Dispatcher);
        InitializeComponent();
        DataContext = _vm;

        _noticeTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => ClearNotice(), Dispatcher);
        _noticeTimer.Stop();

        _vm.Visible.CollectionChanged += OnVisibleChanged;
        // Anything that changes the height of the rest of the page re-fits the list, so the
        // action row below it never ends up past the bottom of the panel.
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LogsViewModel.HasStats) or nameof(LogsViewModel.ShowCategories)
                or nameof(LogsViewModel.HasCategoryFilter))
                QueueSizeList();
        };
        _vm.Categories.CollectionChanged += (_, _) => { if (_vm.ShowCategories) QueueSizeList(); };
        IsVisibleChanged += OnIsVisibleChanged;
        Loaded += (_, _) =>
        {
            List.ApplyTemplate();
            _scroller = List.Template.FindName("Scroller", List) as ScrollViewer;
            QueueSizeList();
            ScrollToEndSoon();
        };
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (IsVisible)
        {
            _vm.Activate();
            _follow = true;
            UpdateEmptyText();
            QueueSizeList();
            ScrollToEndSoon();
        }
        else
        {
            _vm.Deactivate();
            _noticeTimer.Stop();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsVisibleChanged -= OnIsVisibleChanged;
        _vm.Visible.CollectionChanged -= OnVisibleChanged;
        _noticeTimer.Stop();
        _vm.Dispose();
    }

    // ------------------------------------------------------------ list behaviour

    private void OnVisibleChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateEmptyText();
        if (_follow && e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset) ScrollToEndSoon();
    }

    private void UpdateEmptyText() =>
        EmptyText.Visibility = _vm.Visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void List_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_scroller is null || e.OriginalSource != _scroller) return;
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
        {
            // The user scrolled: follow again only once they are back at the bottom.
            _follow = _scroller.VerticalOffset >= _scroller.ScrollableHeight - 0.5;
        }
        else if (_follow)
        {
            ScrollToEndSoon();
        }
        JumpButton.Visibility = _follow || _scroller.ScrollableHeight <= 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ScrollToEndSoon()
    {
        if (_scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _scrollQueued = false;
            if (_follow && IsVisible) _scroller?.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private void Jump_Click(object sender, RoutedEventArgs e)
    {
        _follow = true;
        JumpButton.Visibility = Visibility.Collapsed;
        _scroller?.ScrollToEnd();
    }

    private void Row_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Plain click expands; Ctrl/Shift clicks only change the selection.
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (sender is ListBoxItem { DataContext: LogRow row }) row.IsExpanded = !row.IsExpanded;
    }

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space) return;
        foreach (var row in List.SelectedItems.OfType<LogRow>()) row.IsExpanded = !row.IsExpanded;
        e.Handled = true;
    }

    /// <summary>
    /// Fits the list into what the panel may use (85% of the work area) next to the rest of
    /// the page. The panel measures its content at unlimited height, so the list must not
    /// stretch: a virtualized list given infinite room would realize every row.
    /// </summary>
    private void QueueSizeList()
    {
        if (_sizeQueued) return;
        _sizeQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _sizeQueued = false;
            if (!IsLoaded) return;
            try
            {
                double max = PanelPlacement.Compute(PanelWindow.PanelWidth, 10_000).MaxHeightDip;
                PageRoot.Measure(new Size(PanelWindow.PanelWidth, double.PositiveInfinity));
                double others = PageRoot.DesiredSize.Height - ListHost.Height;
                double height = Math.Clamp(max - others - 4, MinListHeight, MaxListHeight);
                if (Math.Abs(height - ListHost.Height) > 1) ListHost.Height = height;
            }
            catch (Exception ex) { Log.Debug("ui", $"log list sizing failed: {ex.Message}"); }
        }, DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------ actions

    private void AllCategories_Click(object sender, RoutedEventArgs e) => _vm.ClearCategoryFilter();

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsPaused = !_vm.IsPaused;
        if (!_vm.IsPaused) { _follow = true; ScrollToEndSoon(); }
    }

    private void CopyCommand_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        CopyRows(selectedOnly: true);
        e.Handled = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyRows(selectedOnly: false);

    /// <summary>Copies the selection, or every visible line when nothing is selected.</summary>
    private void CopyRows(bool selectedOnly)
    {
        var rows = List.SelectedItems.OfType<LogRow>().ToList();
        if (rows.Count == 0 && selectedOnly) return;
        bool all = rows.Count == 0;
        if (all) rows = _vm.Visible.ToList();
        if (rows.Count == 0) { ShowNotice(Loc.T("Nothing to copy")); return; }
        string text = LogsViewModel.FormatRows(rows);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                break;
            }
            catch (Exception ex) when (attempt < 2)
            {
                // Another app may hold the clipboard for a moment.
                Log.Debug("ui", $"clipboard busy: {ex.Message}");
                Thread.Sleep(60);
            }
            catch (Exception ex)
            {
                Log.Warn("ui", "could not copy log lines", ex);
                ShowNotice(Loc.T("Couldn't copy: the clipboard is busy"));
                return;
            }
        }
        ShowNotice((rows.Count == 1 ? Loc.T("Copied 1 line") : Loc.F("Copied {0} lines", rows.Count))
            + (all ? "" : " " + Loc.T("(selected)")));
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _vm.Clear();
        _follow = true;
        ShowNotice(Loc.T("Cleared (log files are kept)"));
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        string? path = Log.CurrentFilePath;
        // With saving off, an old airplay.log may still exist; do not pass it off as the live log.
        if (!Log.FileEnabled || path is null || !File.Exists(path))
        {
            ShowNotice(Log.FileEnabled ? Loc.T("No log file yet") : Loc.T("Saving to file is off (Settings › Advanced)"));
            return;
        }
        Log.Flush();
        Launch(new ProcessStartInfo(path) { UseShellExecute = true }, Loc.Key("log file"));
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string dir = Log.Directory ?? SettingsStore.DataDirectory;
        try { Directory.CreateDirectory(dir); } catch (Exception) { }
        Launch(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }, Loc.Key("log folder"));
    }

    private void Launch(ProcessStartInfo info, string what)
    {
        try { Process.Start(info)?.Dispose(); }
        catch (Exception ex)
        {
            Log.Warn("ui", $"could not open the {what}", ex);
            ShowNotice(Loc.F("Couldn't open the {0}", Loc.T(what)));
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_exporting) return;
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("Export diagnostics"),
            FileName = DiagnosticsExport.DefaultFileName(DateTime.Now),
            InitialDirectory = DiagnosticsExport.DefaultDirectory,
            DefaultExt = ".zip",
            AddExtension = true,
            Filter = Loc.T("Zip archive") + " (*.zip)|*.zip",
            OverwritePrompt = true,
        };

        // The dialog takes focus; the panel must not hide (and drop this page) under it.
        var panel = App.Instance.Panel;
        bool? ok;
        if (panel is not null) panel.AutoHideSuspended = true;
        try { ok = dialog.ShowDialog(Window.GetWindow(this)); }
        finally { if (panel is not null) panel.AutoHideSuspended = false; }
        if (ok != true) return;

        _exporting = true;
        ExportButton.IsEnabled = false;
        ShowNotice(Loc.T("Exporting…"), sticky: true);
        try
        {
            await DiagnosticsExport.ExportAsync(dialog.FileName, _main);
            DiagnosticsExport.Reveal(dialog.FileName);
            if (!_disposed) ShowNotice(Loc.T("Diagnostics saved"));
            // Explorer comes to the front with the file selected; the panel steps aside.
            panel?.HidePanel();
        }
        catch (Exception ex)
        {
            Log.Error("app", "diagnostics export failed", ex);
            if (!_disposed) ShowNotice(Loc.F("Export failed: {0}", ex.Message));
        }
        finally
        {
            _exporting = false;
            if (!_disposed) ExportButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------ footer notice

    private void ShowNotice(string text, bool sticky = false)
    {
        BindingOperationsClear();
        FooterText.Text = text;
        _noticeTimer.Stop();
        if (!sticky) _noticeTimer.Start();
    }

    private void ClearNotice()
    {
        _noticeTimer.Stop();
        FooterText.SetBinding(TextBlock.TextProperty, nameof(LogsViewModel.RecordingText));
    }

    private void BindingOperationsClear() =>
        System.Windows.Data.BindingOperations.ClearBinding(FooterText, TextBlock.TextProperty);
}
