using CommunityToolkit.Mvvm.ComponentModel;

namespace FlmConsole.App.ViewModels;

/// <summary>
/// Base for page view models that load their data when shown.
/// </summary>
public abstract partial class PageViewModel : ObservableObject
{
    /// <summary>True while the page is fetching data.</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>True once the page has completed its first load.</summary>
    [ObservableProperty]
    private bool _isInitialized;

    /// <summary>Called each time the page becomes visible.</summary>
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (!IsInitialized)
        {
            await OnFirstActivateAsync(cancellationToken).ConfigureAwait(true);
            IsInitialized = true;
            return;
        }

        await OnReactivateAsync(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>First-time load: fetch everything the page needs.</summary>
    protected virtual Task OnFirstActivateAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Subsequent visits: refresh only what may have changed.</summary>
    protected virtual Task OnReactivateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
