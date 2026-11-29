namespace SyncShark.Core.Tests.TestDoubles;

public sealed class FakeTimeProvider : TimeProvider { public bool AdvanceToNextTimer() => throw new NotImplementedException(); }
