// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using WinPlay.App.Shell;
using WinPlay.App.Theme;
using WinPlay.App.ViewModels;

namespace WinPlay.App.Pages;

/// <summary>The panel's main page: the AirPlay header, device cards and footer.</summary>
public partial class HomePage : UserControl
{
    private readonly MainViewModel _vm;
    private readonly Navigator _nav;
    private string? _badgeName;

    public HomePage(MainViewModel vm, Navigator nav)
    {
        _vm = vm;
        _nav = nav;
        InitializeComponent();
        DataContext = vm;
        UpdateHeaderBadge();
        vm.StreamingChanged += _ => UpdateHeaderBadge();
        ThemeManager.ThemeChanged += _ => UpdateHeaderBadge();
        vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsPinPromptOpen)) return;
        // While the PIN card is up, the page behind the scrim must not take keyboard focus
        // (Tab/Space could otherwise leave for Settings with the pairing still pending).
        var mode = _vm.IsPinPromptOpen ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue;
        KeyboardNavigation.SetTabNavigation(HomeContent, mode);
        KeyboardNavigation.SetDirectionalNavigation(HomeContent, mode);
        KeyboardNavigation.SetControlTabNavigation(HomeContent, mode);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _vm.RefreshDevices();

    private void SwitchDisplay_Click(object sender, RoutedEventArgs e) => _vm.SwitchDisplay();

    private void Settings_Click(object sender, RoutedEventArgs e) => _nav.Navigate(PanelPage.Settings);

    private void Close_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as PanelWindow)?.HidePanel();

    private void StopAll_Click(object sender, RoutedEventArgs e) => _vm.StopAll();

    /// <summary>
    /// Matches the tray icon: a minimal line symbol when idle (dark on a light panel, white on
    /// a dark one), the same line symbol in Apple blue while casting.
    /// </summary>
    private void UpdateHeaderBadge()
    {
        bool casting = _vm.IsStreaming;
        string name = casting ? "airplay-badge-casting.png"
            : ThemeManager.IsDark ? "airplay-badge-dark.png" : "airplay-badge-light.png";
        HeaderBadge.Width = HeaderBadge.Height = 24;
        HeaderBadge.Margin = new Thickness(5, 0, 5, 0);
        if (name == _badgeName) return;
        _badgeName = name;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", name));
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 96;
            image.EndInit();
            image.Freeze();
            HeaderBadge.Source = image;
        }
        catch (Exception ex)
        {
            WinPlay.Core.Diagnostics.Log.Warn("ui", $"header badge {name} could not be loaded", ex);
        }
    }
}
