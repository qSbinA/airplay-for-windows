// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinPlay.App.Localization;
using WinPlay.App.Settings;
using WinPlay.App.Shell;
using WinPlay.App.ViewModels;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Pages;

/// <summary>About: version, live memory (sampled every 2 s only while visible), data folder and Quit.</summary>
public partial class AboutPage : UserControl, IDisposable
{
    private readonly Navigator _nav;
    private readonly DispatcherTimer _memoryTimer;
    private Process? _process;
    private bool _disposed;

    public AboutPage(MainViewModel vm, Navigator nav)
    {
        _nav = nav;
        InitializeComponent();
        DataContext = vm;
        DataFolderText.Text = SettingsStore.DataDirectory;
        LoadIcon();

        _memoryTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => UpdateMemory(), Dispatcher);
        _memoryTimer.Stop();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (IsVisible)
        {
            VersionText.Text = Loc.F("Version {0}", App.Version);
            UpdateMemory();
            _memoryTimer.Start();
        }
        else
        {
            _memoryTimer.Stop();
            _process?.Dispose();
            _process = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsVisibleChanged -= OnIsVisibleChanged;
        _memoryTimer.Stop();
        _process?.Dispose();
        _process = null;
    }

    private void UpdateMemory()
    {
        try
        {
            _process ??= Process.GetCurrentProcess();
            _process.Refresh();
            PrivateText.Text = FormatMb(_process.PrivateMemorySize64);
            WorkingSetText.Text = FormatMb(_process.WorkingSet64);
        }
        catch (Exception ex)
        {
            Log.Debug("ui", $"memory read failed: {ex.Message}");
        }
    }

    private static string FormatMb(long bytes) => (bytes / 1_048_576.0).ToString("0.0", CultureInfo.CurrentCulture) + " MB";

    private void LoadIcon()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "winplay.ico");
            var decoder = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            // Largest frame: the icon is shown at 64 DIPs, up to 128+ px on high-DPI screens.
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            if (frame is null) return;
            if (frame.CanFreeze) frame.Freeze();
            AppIcon.Source = frame;
        }
        catch (Exception ex)
        {
            Log.Warn("ui", "app icon could not be loaded", ex);
        }
    }

    private void DataFolder_Click(object sender, RoutedEventArgs e)
    {
        string dir = SettingsStore.DataDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { Log.Warn("ui", "could not open the data folder", ex); }
    }

    private void Logs_Click(object sender, RoutedEventArgs e) => _nav.Navigate(PanelPage.Logs);

    private void Quit_Click(object sender, RoutedEventArgs e)
    {
        Log.Info("ui", "Quit from the About page");
        App.Instance.Quit();
    }
}
