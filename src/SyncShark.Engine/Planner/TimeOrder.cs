namespace Massdex.SyncShark.Engine.Planner;

/// <summary>The outcome of comparing two modified times against the run's start.</summary>
public enum TimeOrder { Unreliable, Equal, LeftNewer, RightNewer }
