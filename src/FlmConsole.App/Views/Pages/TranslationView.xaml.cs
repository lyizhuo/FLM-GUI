using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FlmConsole.App.ViewModels.Pages;

namespace FlmConsole.App.Views.Pages;

public partial class TranslationView : UserControl
{
    /// <summary>
    /// Set while focus is moved back to the language field by code. Without
    /// this, GotKeyboardFocus would immediately reopen the panel we just closed.
    /// </summary>
    private bool _suppressOpenOnFocus;

    public TranslationView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Keeps the language list under its field. The toolbar is a responsive
    /// panel, so the field moves with the window width; a fixed margin only
    /// lined up at one size. Every layout pass re-anchors it while open.
    /// </summary>
    private void OnLanguageOverlayLayoutUpdated(object? sender, EventArgs e)
    {
        // Visibility, not IsVisible: the off-screen snapshot renderer lays the
        // page out without ever connecting it to a window, and IsVisible stays
        // false there even though the overlay is laid out and drawn.
        if (LanguageOverlay.Visibility != Visibility.Visible || LanguageBox.ActualHeight <= 0)
        {
            return;
        }

        if (LanguageOverlay.Parent is not FrameworkElement host)
        {
            return;
        }

        var origin = LanguageBox.TransformToAncestor(host).Transform(new Point(0, 0));
        var hostWidth = host.ActualWidth > 0 ? host.ActualWidth : LanguageOverlay.ActualWidth;

        // Prefer the field's left edge, but never let the panel run off the
        // right side of the page.
        var x = Math.Max(0, Math.Min(origin.X, hostWidth - LanguagePanel.Width - 16));
        var margin = new Thickness(x, origin.Y + LanguageBox.ActualHeight + 4, 0, 0);

        if (LanguagePanel.Margin != margin)
        {
            LanguagePanel.Margin = margin;
        }
    }

    private void OnLanguageInputGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_suppressOpenOnFocus)
        {
            return;
        }

        if (DataContext is TranslationViewModel vm)
        {
            vm.OpenLanguageListCommand.Execute(null);
            LanguageSearchBox.Focus();
        }
    }

    private void OnLanguageInputMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_suppressOpenOnFocus)
        {
            return;
        }

        // A read-only text snapshot opens the picker on the first click instead
        // of requiring the user to click twice (focus, then activation).
        if (DataContext is TranslationViewModel vm)
        {
            vm.OpenLanguageListCommand.Execute(null);
            LanguageSearchBox.Focus();
            e.Handled = true;
        }
    }

    private void OnLanguageOverlayClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is TranslationViewModel vm)
        {
            // The click landed on the scrim, not the picker card.
            vm.CloseLanguageListCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void OnLanguageInputKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not TranslationViewModel vm)
        {
            return;
        }

        if (e.Key is Key.Down or Key.Enter or Key.Space)
        {
            e.Handled = true;
            vm.OpenLanguageListCommand.Execute(null);
            LanguageSearchBox.Focus();
        }
    }

    private void OnLanguageSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not TranslationViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.CloseLanguageListCommand.Execute(null);
            FocusLanguageBox();
        }
        else if (e.Key == Key.Enter && vm.Languages.Count > 0)
        {
            e.Handled = true;
            vm.PickLanguageCommand.Execute(vm.Languages[0]);
            FocusLanguageBox();
        }
    }

    private void FocusLanguageBox()
    {
        _suppressOpenOnFocus = true;
        try
        {
            LanguageBox.Focus();
        }
        finally
        {
            _suppressOpenOnFocus = false;
        }
    }

    private void OnHistoryRowClick(object sender, MouseButtonEventArgs e)
    {
        // The delete button lives inside this row; its own command must win.
        if (e.OriginalSource is DependencyObject source && IsInsideButton(source))
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: TranslationHistoryRow row } &&
            DataContext is TranslationViewModel vm)
        {
            vm.LoadHistoryCommand.Execute(row);
        }
    }

    private void OnScrimClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is TranslationViewModel vm)
        {
            vm.CloseParametersCommand.Execute(null);
        }

        e.Handled = true;
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        for (var current = source; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase)
            {
                return true;
            }
        }

        return false;
    }
}
