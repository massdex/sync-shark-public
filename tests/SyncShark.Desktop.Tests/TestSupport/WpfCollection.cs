namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Keeps the shared WPF application alive until every UI test has finished.</summary>
[CollectionDefinition(nameof(WpfCollection))]
public sealed class WpfCollection : ICollectionFixture<WpfTestApp> { }
