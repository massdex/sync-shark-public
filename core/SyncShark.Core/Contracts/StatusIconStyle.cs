namespace SyncShark.Core.Contracts;

/// <summary>How activity marks distinguish states: tint, corner symbol, or both.</summary>
public enum StatusIconStyle
{
    /// <summary>Distinguish activity states by tint.</summary>
    Colour,
    /// <summary>Use a corner symbol without a state tint.</summary>
    Symbol,
    /// <summary>Show both the tint and symbol.</summary>
    Combined
}
