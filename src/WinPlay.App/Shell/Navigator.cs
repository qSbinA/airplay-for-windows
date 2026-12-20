// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinPlay.App.Pages;
using WinPlay.App.ViewModels;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Shell;

/// <summary>The pages that live inside the panel.</summary>
public enum PanelPage { Home, Settings, Logs, About }

/// <summary>
/// Page stack of the panel. Pages are UserControls with a <c>(MainViewModel, Navigator)</c>
/// constructor, created on first visit. Home is kept for the life of the app; every other
/// page is dropped when the panel hides (and disposed if it implements IDisposable) so its
/// visuals can be collected. Pages that subscribe to live data should do so while
/// <c>IsVisible</c> is true (IsVisibleChanged fires when the panel hides, too).
/// </summary>
public sealed class Navigator
{
    /// <summary>Routed "back" command; the panel window binds it to <see cref="Back"/>. Used by the BackButton / BackHeader styles.</summary>
    public static RoutedUICommand GoBackCommand { get; } = new("Back", "GoBack", typeof(Navigator));

    private static readonly Duration TransitionDuration = new(TimeSpan.FromMilliseconds(160));

    private readonly MainViewModel _vm;
    private readonly ContentControl _host;
    private readonly List<PanelPage> _stack = [PanelPage.Home];
    private readonly Dictionary<PanelPage, FrameworkElement> _pages = [];

    internal Navigator(MainViewModel vm, ContentControl host)
    {
        _vm = vm;
        _host = host;
    }

    /// <summary>The page on screen.</summary>
    public PanelPage Current => _stack[^1];

    public bool CanGoBack => _stack.Count > 1;

    /// <summary>The page element on screen (null before the first navigation).</summary>
    public FrameworkElement? CurrentElement => _host.Content as FrameworkElement;

    /// <summary>Raised after the visible page changed.</summary>
    public event Action<PanelPage>? Navigated;

    /// <summary>Shows <paramref name="page"/> with a short slide. Going to a page already in the stack pops back to it.</summary>
    public void Navigate(PanelPage page) => Navigate(page, animate: true);

    /// <summary>One step back; on Home it does nothing (Esc on Home hides the panel instead).</summary>
    public void Back()
    {
        if (!CanGoBack) return;
        _stack.RemoveAt(_stack.Count - 1);
        Show(Current, direction: -1, animate: true);
    }

    internal void Navigate(PanelPage page, bool animate)
    {
        int existing = _stack.IndexOf(page);
        int direction;
        if (existing >= 0)
        {
            if (existing == _stack.Count - 1 && _host.Content is not null) return;
            _stack.RemoveRange(existing + 1, _stack.Count - existing - 1);
            direction = -1;
        }
        else
        {
            _stack.Add(page);
            direction = 1;
        }
        Show(page, direction, animate);
    }

    /// <summary>Back to Home without animation (before the panel is shown again).</summary>
    internal void ResetToHome()
    {
        _stack.RemoveRange(1, _stack.Count - 1);
        Show(PanelPage.Home, direction: 0, animate: false);
    }

    /// <summary>Called when the panel hides: show Home and release the other pages.</summary>
    internal void OnPanelHidden()
    {
        ResetToHome();
        foreach (var page in _pages.Keys.Where(p => p != PanelPage.Home).ToList())
        {
            if (_pages.Remove(page, out var element) && element is IDisposable disposable)
            {
                try { disposable.Dispose(); }
                catch (Exception ex) { Log.Warn("ui", $"{page} page dispose failed", ex); }
            }
        }
    }

    private void Show(PanelPage page, int direction, bool animate)
    {
        var element = GetOrCreate(page);
        if (ReferenceEquals(_host.Content, element)) return;
        _host.Content = element;
        Log.Debug("ui", $"page {page}");

        if (animate && direction != 0)
        {
            var slide = new TranslateTransform();
            element.RenderTransform = slide;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(24 * direction, 0, TransitionDuration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            element.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TransitionDuration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
        else
        {
            element.RenderTransform = Transform.Identity;
        }
        element.Opacity = 1;

        // Keyboard users land on the first control of the new page.
        element.Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(_host.Content, element) && element.IsVisible)
                element.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }, System.Windows.Threading.DispatcherPriority.Input);

        Navigated?.Invoke(page);
    }

    private FrameworkElement GetOrCreate(PanelPage page)
    {
        if (_pages.TryGetValue(page, out var existing)) return existing;
        FrameworkElement created = page switch
        {
            PanelPage.Settings => new SettingsPage(_vm, this),
            PanelPage.Logs => new LogsPage(_vm, this),
            PanelPage.About => new AboutPage(_vm, this),
            _ => new HomePage(_vm, this),
        };
        _pages[page] = created;
        return created;
    }
}
