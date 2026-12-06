using System.Windows;
using System.Windows.Controls;
using FlmConsole.App.ViewModels.Pages;

namespace FlmConsole.App.Views.Pages;

public partial class TranscriptionView : UserControl
{
    public TranscriptionView()
    {
        InitializeComponent();
    }

    private void OnBrowseAudio(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is TranscriptionViewModel vm)
        {
            vm.BrowseAudioCommand.Execute(null);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        // Only accept the drag when it carries files so the cursor shows the
        // right affordance.
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not TranscriptionViewModel vm)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            vm.SetAudioFile(files[0]);
        }

        e.Handled = true;
    }
}
