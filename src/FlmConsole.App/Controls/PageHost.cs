using System.Windows;
using System.Windows.Controls;
using FlmConsole.App.ViewModels;

namespace FlmConsole.App.Controls;

/// <summary>
/// Shows the current page and keeps its view alive between navigations.
/// </summary>
/// <remarks>
/// A plain ContentControl re-instantiates the page view every time it is
/// selected. The model library builds 78 card templates, and that layout costs
/// visible time on each switch. Keeping one view per page makes switching back
/// immediate and preserves the scroll position.
///
/// The current page arrives through the dedicated <see cref="Page"/> property
/// rather than Content: assigning the cached visual to Content directly would
/// replace the XAML binding and freeze navigation on the first page.
/// </remarks>
public sealed class PageHost : ContentControl
{
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page),
        typeof(PageViewModel),
        typeof(PageHost),
        new PropertyMetadata(null, OnPageChanged));

    private readonly Dictionary<PageViewModel, ContentControl> _hosts = [];

    public PageViewModel? Page
    {
        get => (PageViewModel?)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    private static void OnPageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((PageHost)d).ShowPage(e.NewValue as PageViewModel);
    }

    private void ShowPage(PageViewModel? viewModel)
    {
        if (viewModel is null)
        {
            Content = null;
            return;
        }

        if (!_hosts.TryGetValue(viewModel, out var host))
        {
            var template = Application.Current?.TryFindResource(
                new DataTemplateKey(viewModel.GetType())) as DataTemplate;

            if (template is null)
            {
                // No registered page template: let the normal ContentPresenter
                // path render the view model rather than showing a blank page.
                Content = viewModel;
                return;
            }

            // A ContentControl inflated with the registered template is safer
            // than DataTemplate.LoadContent: StaticResource lookups resolve
            // through the normal visual-tree path, exactly as on first show.
            host = new ContentControl
            {
                Content = viewModel,
                ContentTemplate = template,
                DataContext = viewModel,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };

            _hosts[viewModel] = host;
        }

        Content = host;
    }
}
