namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>One place the page can show: an account and a folder in it; the empty account is the account list.</summary>
public sealed record Location(string Account, string Path);
