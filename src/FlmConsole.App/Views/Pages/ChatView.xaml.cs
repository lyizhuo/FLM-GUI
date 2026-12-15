using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FlmConsole.App.ViewModels.Pages;

namespace FlmConsole.App.Views.Pages;

public partial class ChatView : UserControl
{
    private const double FollowBottomThreshold = 24;
    private bool _followOutput = true;

    public ChatView()
    {
        InitializeComponent();
        MessageScroll.ScrollChanged += OnMessageScrollChanged;
    }

    /// <summary>
    /// Follows new messages and streaming text only while the reader is already
    /// at the bottom; scrolling up to re-read must not be interrupted.
    /// </summary>
    private void OnMessageScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0)
        {
            if (MessageScroll.ScrollableHeight <= FollowBottomThreshold)
            {
                _followOutput = true;
            }

            if (_followOutput && MessageScroll.ScrollableHeight > 0)
            {
                MessageScroll.ScrollToEnd();
            }

            return;
        }

        _followOutput = MessageScroll.ScrollableHeight - MessageScroll.VerticalOffset <= FollowBottomThreshold;
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Enter sends; Shift+Enter inserts a newline.
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            if (DataContext is ChatViewModel { CanSend: true } vm)
            {
                vm.SendCommand.Execute(null);
            }
        }
    }

    private void OnScrimClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ChatViewModel vm)
        {
            vm.CloseParametersCommand.Execute(null);
        }

        e.Handled = true;
    }
}
