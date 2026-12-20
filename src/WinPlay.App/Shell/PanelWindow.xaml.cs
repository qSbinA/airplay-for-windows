// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinPlay.App.Theme;
using WinPlay.App.ViewModels;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Shell;

/// <summary>
/// The whole app UI: one quick-settings–style panel above the tray. Built once and reused;
/// sized to its content (up to 85% of the work area), hidden when it loses focus.
/// </summary>
public partial class PanelWindow : Window
{
    /// <summary>Panel width in DIPs.</summary>
    public const double PanelWidth = 360;

    private const int ToggleGuardMs = 400;
    private const int WmDpiChanged = 0x02E0;
    private static readonly Duration ShowDuration = new(TimeSpan.FromMilliseconds(160));

    private readonly MainViewModel _vm;
    private readonly IntPtr _hwnd;
    private bool _hasBackdrop;
    private bool _allowClose;
    private bool _resizeQueued;
    private bool _placing;
    private long _lastHiddenTicks;

    public PanelWindow(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        Navigator = new Navigator(vm, PageHost);

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        Backdrop.SetRoundedCorners(_hwnd);
        ApplyTheme(ThemeManager.IsDark);
        ThemeManager.ThemeChanged += ApplyTheme;

        CommandBindings.Add(new CommandBinding(Navigator.GoBackCommand,
            (_, _) => Navigator.Back(), (_, e) => e.CanExecute = Navigator.CanGoBack));

        Reporter.NaturalHeightChanged += QueueResize;
        Navigator.Navigated += _ => QueueResize();
        Deactivated += OnDeactivated;
        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += (_, _) => { if (WindowState != WindowState.Normal) WindowState = WindowState.Normal; };
        _vm.PinPromptOpened += () => ShowPanel(PanelPage.Home);
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        Navigator.ResetToHome();
    }

    /// <summary>Page stack inside the panel.</summary>
    public Navigator Navigator { get; }

    /// <summary>True while the panel is on screen.</summary>
    public bool IsPanelVisible => IsVisible;

    /// <summary>Raised after the panel was shown (true) or hidden (false).</summary>
    public event Action<bool>? PanelVisibilityChanged;

    /// <summary>Shows the panel above the tray on <paramref name="page"/> (or switches to it when already open).</summary>
    public void ShowPanel(PanelPage page = PanelPage.Home)
    {
        MemoryTrimmer.Cancel();
        if (IsVisible)
        {
            if (page != Navigator.Current) Navigator.Navigate(page);
            ActivateSafely();
            return;
        }

        Navigator.ResetToHome();
        if (page != PanelPage.Home) Navigator.Navigate(page, animate: false);
        _vm.RefreshStartWithWindows();
        PlaceNow();
        Show();
        ActivateSafely();
        AnimateIn();
        _vm.PanelVisible = true;
        Log.Debug("ui", $"panel shown ({page})");
        PanelVisibilityChanged?.Invoke(true);
        // The first layout of new content happens after Show; size again once it has run.
        QueueResize();
    }

    /// <summary>Hides the panel and releases what it does not need while hidden.</summary>
    public void HidePanel()
    {
        if (!IsVisible) return;
        _lastHiddenTicks = Environment.TickCount64;
        Hide();
        _vm.PanelVisible = false;
        Navigator.OnPanelHidden();
        Log.Debug("ui", "panel hidden");
        PanelVisibilityChanged?.Invoke(false);
        // Not while casting: a full GC would pause the capture and audio threads, and the
        // streaming working set comes straight back. MainViewModel trims when casting stops.
        MemoryTrimmer.Schedule(() => !IsVisible && !_vm.IsStreaming);
    }

    /// <summary>Tray click / hotkey: open or close. Ignores a reopen right after the click that closed it.</summary>
    public void Toggle()
    {
        if (IsVisible) { HidePanel(); return; }
        if (Environment.TickCount64 - _lastHiddenTicks < ToggleGuardMs) return;
        ShowPanel();
    }

    /// <summary>Lets the window really close (app exit).</summary>
    public void AllowClose() => _allowClose = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true; // Alt+F4 just hides; the app lives in the tray
            HidePanel();
        }
        base.OnClosing(e);
    }

    /// <summary>True while a page shows a modal dialog (e.g. Save diagnostics): losing focus to it must not hide the panel.</summary>
    public bool AutoHideSuspended { get; set; }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        // A pending PIN keeps the panel up: the user is reading the code off the TV.
        if (IsVisible && !_vm.IsPinPromptOpen && !AutoHideSuspended) HidePanel();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The PIN card kept the panel up while the user looked away; once it closes without
        // the panel being active (timeout, pairing cancelled), do the hide that was skipped.
        if (e.PropertyName != nameof(MainViewModel.IsPinPromptOpen) || _vm.IsPinPromptOpen) return;
        if (IsVisible && !IsActive && !AutoHideSuspended) HidePanel();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_vm.IsPinPromptOpen) _vm.SubmitPin(null);
        else if (Navigator.CanGoBack) Navigator.Back();
        else HidePanel();
    }

    private void ActivateSafely()
    {
        Activate();
        if (!IsActive) SetForegroundWindow(_hwnd);
    }

    private void AnimateIn()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new TranslateTransform();
        Root.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, ShowDuration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        Root.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, ShowDuration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private void ApplyTheme(bool dark)
    {
        _hasBackdrop = Backdrop.TryApplyAcrylic(_hwnd, dark);
        Surface.SetResourceReference(BackgroundProperty, _hasBackdrop ? "PanelTintBrush" : "PanelSolidBrush");
        if (!_hasBackdrop && HwndSource.FromHwnd(_hwnd) is { CompositionTarget: { } target })
            target.BackgroundColor = dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3);
    }

    private void QueueResize()
    {
        if (_resizeQueued || !IsVisible) return;
        _resizeQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _resizeQueued = false;
            if (IsVisible) PlaceNow();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Sizes the window to its content and moves it to the tray corner, in one SetWindowPos.</summary>
    private void PlaceNow()
    {
        if (_placing) return;
        _placing = true;
        try
        {
            Surface.Measure(new Size(PanelWidth, double.PositiveInfinity));
            double natural = Math.Max(Surface.DesiredSize.Height, 80);
            var p = PanelPlacement.Compute(PanelWidth, natural);
            SetWindowPos(_hwnd, IntPtr.Zero, p.X, p.Y, p.Width, p.Height,
                SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
        }
        catch (Exception ex) { Log.Warn("ui", "panel placement failed", ex); }
        finally { _placing = false; }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // WPF applies the suggested rectangle on a DPI change; re-place with our own size afterwards.
        if (msg == WmDpiChanged)
            Dispatcher.BeginInvoke(() => { if (IsVisible) PlaceNow(); }, DispatcherPriority.Loaded);
        return IntPtr.Zero;
    }

    private const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010, SwpNoOwnerZOrder = 0x0200;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
