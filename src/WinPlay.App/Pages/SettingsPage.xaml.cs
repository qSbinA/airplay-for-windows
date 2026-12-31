// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using WinPlay.App.Shell;
using WinPlay.App.ViewModels;

namespace WinPlay.App.Pages;

/// <summary>
/// The Settings page: general, screen mirroring, audio, paired devices, logging and About.
/// Dropped and disposed by the navigator when the panel hides.
/// </summary>
public partial class SettingsPage : UserControl, IDisposable
{
    private readonly SettingsViewModel _vm;
    private readonly Navigator _nav;

    public SettingsPage(MainViewModel vm, Navigator nav)
    {
        _nav = nav;
        _vm = new SettingsViewModel(vm, Dispatcher);
        InitializeComponent();
        DataContext = _vm;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    // The Run key, the pairing store and the displays can change outside the app; re-read them on every visit.
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true) return;
        _vm.Main.RefreshStartWithWindows();
        _vm.RefreshPairedDevices(reload: true);
        _vm.RefreshDisplays();
    }

    private static PairedDeviceViewModel? DeviceOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as PairedDeviceViewModel;

    private void AskForget_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceOf(sender) is { } d) _vm.AskForget(d);
    }

    private void CancelForget_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceOf(sender) is { } d) d.IsConfirming = false;
    }

    private void ConfirmForget_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceOf(sender) is { } d) _vm.Forget(d);
    }

    private void AskForgetAll_Click(object sender, RoutedEventArgs e) => _vm.IsConfirmingForgetAll = true;

    private void CancelForgetAll_Click(object sender, RoutedEventArgs e) => _vm.IsConfirmingForgetAll = false;

    private void ConfirmForgetAll_Click(object sender, RoutedEventArgs e) => _vm.ForgetAll();

    private void ViewLogs_Click(object sender, RoutedEventArgs e) => _nav.Navigate(PanelPage.Logs);

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenLogFolder();

    private void AskReset_Click(object sender, RoutedEventArgs e) => _vm.IsConfirmingReset = true;

    private void CancelReset_Click(object sender, RoutedEventArgs e) => _vm.IsConfirmingReset = false;

    private void ConfirmReset_Click(object sender, RoutedEventArgs e) => _vm.ResetAll();

    private void RunHdrCheck_Click(object sender, RoutedEventArgs e) => _vm.RunHdrCheck();

    private void About_Click(object sender, RoutedEventArgs e) => _nav.Navigate(PanelPage.About);

    public void Dispose()
    {
        IsVisibleChanged -= OnIsVisibleChanged;
        _vm.Dispose();
    }
}
