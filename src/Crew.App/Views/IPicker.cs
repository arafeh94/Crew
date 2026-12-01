using Microsoft.UI.Xaml;

namespace Crew.App.Views;

/// <summary>
/// Crew's dropdown pickers (<see cref="PeoplePicker"/> for people, <see cref="GridPicker"/> for statuses and types).
/// Every people or status choice in the app goes through one of these, so they look and behave the same.
/// </summary>
public interface IPicker
{
    UIElement Root { get; }

    /// <summary>The chosen tag; "" while nothing is chosen (a picker with a placeholder).</summary>
    string Selected { get; }

    event System.Action<string>? Changed;

    /// <summary>Opens the dropdown.</summary>
    void Open();
}
