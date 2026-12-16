namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The theme the Desktop is following now.</summary>
public enum ThemeMode
{
    /// <summary>Follow the applicable Windows light or dark theme.</summary>
    System,
    /// <summary>Use the dark palette with black primary surfaces.</summary>
    Amoled,

    /// <summary>The Windows light setting.</summary>
    Light,

    /// <summary>The Windows dark setting, using the AMOLED palette.</summary>
    Dark,

    /// <summary>Windows high contrast; system colours win.</summary>
    HighContrast,
}
