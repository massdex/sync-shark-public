namespace SyncShark.Core.Contracts;

/// <summary>The local device and recovery-bin nouns shared by the engine and its client.</summary>
public static class DeviceWords
{
    /// <summary>The local side’s device noun.</summary>
    public static string Device { get; }
    /// <summary>The local destination for recoverable removals.</summary>
    public static string Bin { get; }

    static DeviceWords()
    {
        using var source = CliCatalogResource.Load(typeof(DeviceWords).Assembly, ResourceNames.DeviceWords);
        var words = source.RootElement.GetProperty(OperatingSystem.IsAndroid() ? "android" : "windows");
        Device = words.GetProperty("device").GetString() ?? throw new InvalidDataException(ResourceNames.DeviceWords);
        Bin = words.GetProperty("bin").GetString() ?? throw new InvalidDataException(ResourceNames.DeviceWords);
    }
}
