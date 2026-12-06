using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FlmConsole.App.ViewModels.Pages;

namespace FlmConsole.App.Views.Pages;

public partial class ChatView : UserControl
{
    public ChatView()
    {
        InitializeComponent();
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
