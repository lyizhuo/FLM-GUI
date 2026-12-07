using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FlmConsole.Core.Models;

namespace FlmConsole.App.ViewModels.Pages;

/// <summary>
/// Describes one of FLM's model types: how to list its models, which
/// <c>flm serve</c> argument selects it, and how to label it.
/// </summary>
/// <param name="Key">Stable identifier, e.g. <c>asr</c>.</param>
/// <param name="Label">Chinese label shown above the picker.</param>
/// <param name="Flag">
/// The <c>flm serve</c> argument for this type, or <c>model</c> for the
/// positional chat model.
/// </param>
/// <param name="Hint">Short description under the picker.</param>
/// <param name="Select">Filters the installed catalogue down to this type.</param>
public sealed record LaunchSlotDefinition(
    string Key,
    string Label,
    string Flag,
    string Hint,
    Func<IEnumerable<FlmModel>, IEnumerable<FlmModel>> Filter)
{
    /// <summary>Applies the filter to an installed model list.</summary>
    public IReadOnlyList<FlmModel> Select(IReadOnlyList<FlmModel> installed) =>
        Filter(installed).ToList();
}

/// <summary>
/// One launcher picker: the models of a single type plus the current choice.
/// </summary>
public sealed partial class LaunchSlot : ObservableObject
{
    public LaunchSlot(string key, string label, string flag, string hint)
    {
        Key = key;
        Label = label;
        Flag = flag;
        Hint = hint;
    }

    public string Key { get; }

    public string Label { get; }

    /// <summary>The <c>flm serve</c> argument, or <c>model</c> for positional.</summary>
    public string Flag { get; }

    public string Hint { get; }

    public ObservableCollection<FlmModel> Models { get; } = [];

    [ObservableProperty]
    private FlmModel? _selectedModel;

    /// <summary>
    /// Fills the picker. A slot only exists when its type has an installed
    /// model, so the first one is preselected; an empty picker would make the
    /// start button look broken and force a pointless extra click.
    /// </summary>
    public void SetModels(IReadOnlyList<FlmModel> models, bool preferFirst)
    {
        Models.Clear();
        foreach (var model in models)
        {
            Models.Add(model);
        }

        if (preferFirst && models.Count > 0)
        {
            SelectedModel = models[0];
        }
    }

    /// <summary>Label for a model in this picker.</summary>
    public static string DescribeModel(FlmModel model) =>
        $"{model.Tag}  ·  {model.Parameters}";
}
