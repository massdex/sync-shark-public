namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Reads a fake-host scenario from the command line without touching settings or source.</summary>
public static class FakeHostScenarios
{
    /// <summary>The command-line prefix for a scenario.</summary>
    public const string ArgumentPrefix = "--scenario=";

    /// <summary>Reads <c>--scenario=Name</c> or <c>--scenario Name</c>; unknown or absent means Default.</summary>
    public static FakeHostScenario FromCommandLine(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            string? value = null;
            if (argument.StartsWith(ArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                value = argument[ArgumentPrefix.Length..];
            }
            else if (string.Equals(argument, "--scenario", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < arguments.Count)
            {
                value = arguments[index + 1];
            }

            if (value is not null &&
                Enum.TryParse<FakeHostScenario>(value, ignoreCase: true, out var scenario))
            {
                return scenario;
            }
        }

        return FakeHostScenario.Default;
    }
}
