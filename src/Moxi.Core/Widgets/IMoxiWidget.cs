namespace Moxi.Core.Widgets;

/// <summary>
/// Describes a modular widget that can be hosted inside the Moxi notch.
/// </summary>
public interface IMoxiWidget
{
    /// <summary>Gets the stable unique identifier for this widget.</summary>
    string Id { get; }

    /// <summary>Gets the human-readable display name.</summary>
    string DisplayName { get; }

    /// <summary>Gets a short description of what the widget provides.</summary>
    string Description { get; }

    /// <summary>Gets the default sort order in the notch.</summary>
    int DefaultOrder { get; }
}
