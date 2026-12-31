// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WinPlay.App.Localization;
using WinPlay.App.ViewModels;

namespace WinPlay.App.Pages;

/// <summary>
/// "Pair with &lt;name&gt;": 4-digit PIN box with Pair / Cancel, bound to
/// <see cref="MainViewModel.IsPinPromptOpen"/> and answered through <see cref="MainViewModel.SubmitPin"/>.
/// The DataContext is the MainViewModel (inherited from HomePage).
/// </summary>
public partial class PinPromptView : UserControl
{
    private const int PinLength = 4;

    public PinPromptView()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(PinInput, OnPaste);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.PropertyChanged -= OnViewModelPropertyChanged;
            if (e.NewValue is MainViewModel vm) vm.PropertyChanged += OnViewModelPropertyChanged;
            ShowRequest();
        };
        // Re-showing the panel keeps a half-typed PIN; only a new request clears it (ShowRequest).
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
                Dispatcher.BeginInvoke(() => { PinInput.Focus(); Keyboard.Focus(PinInput); }, DispatcherPriority.Input);
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A new request (possibly from another receiver) replaces the one on the card.
        if (e.PropertyName == nameof(MainViewModel.PinDeviceName)) ShowRequest();
    }

    private void ShowRequest()
    {
        string name = Vm?.PinDeviceName ?? Loc.T("your device");
        TitleText.Text = Loc.F("Pair with {0}", name);
        BodyText.Text = Loc.F("Enter the {0}-digit PIN shown on {1}. You only need to do this once.", PinLength, name);
        PinInput.Text = "";
        if (IsVisible)
            Dispatcher.BeginInvoke(() => { PinInput.Focus(); Keyboard.Focus(PinInput); }, DispatcherPriority.Input);
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void PinInput_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsAsciiDigit);

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text
            || !text.Trim().All(char.IsAsciiDigit))
            e.CancelCommand();
    }

    private void PinInput_TextChanged(object sender, TextChangedEventArgs e) =>
        PairButton.IsEnabled = PinInput.Text.Length == PinLength;

    private void PinInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && PairButton.IsEnabled)
        {
            e.Handled = true;
            Submit();
        }
    }

    private void Pair_Click(object sender, RoutedEventArgs e) => Submit();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Vm?.SubmitPin(null);

    private void Submit()
    {
        string pin = PinInput.Text.Trim();
        PinInput.Text = "";
        Vm?.SubmitPin(pin);
    }
}
