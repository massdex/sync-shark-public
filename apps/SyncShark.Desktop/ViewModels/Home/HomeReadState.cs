namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>How complete Home's counts are: nothing read or all read, a read running, or part of the history missing.</summary>
internal enum HomeReadState { Settled, Reading, Partial }
