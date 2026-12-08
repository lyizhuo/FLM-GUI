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
/// One picker entry: a model, or the explicit "do not load this type" choice.
/// </summary>
public sealed record LaunchSlotChoice(FlmModel? Model)
{
    public static LaunchSlotChoice None { get; } = new((FlmModel?)null);

    public bool IsNone => Model is null;

    public string Tag => Model?.Tag ?? "不加载";

    public string Parameters => Model?.Parameters ?? string.Empty;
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

    /// <summary>One entry per installed model, plus the "不加载" choice.</summary>
    public ObservableCollection<LaunchSlotChoice> Choices { get; } = [];

    [ObservableProperty]
    private LaunchSlotChoice? _selectedChoice;

    /// <summary>The selected model, or null when this type should not load.</summary>
    public FlmModel? SelectedModel => SelectedChoice?.Model;

    /// <summary>
    /// Fills the picker with an explicit "不加载" first entry. The prototype
    /// starts every slot on that choice; a type appearing in the launcher does
    /// not mean the user must load it.
    /// </summary>
    public void SetModels(IReadOnlyList<FlmModel> models)
    {
        Choices.Clear();
        Choices.Add(LaunchSlotChoice.None);
        foreach (var model in models)
        {
            Choices.Add(new LaunchSlotChoice(model));
        }

        SelectedChoice = LaunchSlotChoice.None;
    }

    partial void OnSelectedChoiceChanged(LaunchSlotChoice? value) =>
        OnPropertyChanged(nameof(SelectedModel));

    /// <summary>Label for a model in this picker.</summary>
    public static string DescribeModel(FlmModel model) =>
        $"{model.Tag}  ·  {model.Parameters}";
}
