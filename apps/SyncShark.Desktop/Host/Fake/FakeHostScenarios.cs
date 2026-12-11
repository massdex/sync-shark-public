namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Reads a fake-host scenario from the command line without touching settings or source.</summary>
public static class FakeHostScenarios
{
    // The scenario switch is an option name, owned by the fake host's data file; the parser here is its one owner.
    private static string ScenarioSwitch => FakeStrings.Get("ScenarioSwitch");

    /// <summary>
    /// Reads <c>--scenario=Name</c> or <c>--scenario Name</c> in one pass: null when no argument is the switch, otherwise
    /// the first scenario it names, or Default when none is known.
    /// </summary>
    public static FakeHostScenario? FromCommandLine(IReadOnlyList<string> arguments)
    {
        FakeHostScenario? found = null;
        for (var index = 0; index < arguments.Count; index++)
        {
            // Both forms are the one switch name, optionally followed by '=' and the value.
            var parts = arguments[index].Split('=', 2);
            if (!string.Equals(parts[0], ScenarioSwitch, StringComparison.OrdinalIgnoreCase)) continue;
            found = FakeHostScenario.Default;
            var value = parts.Length == 2 ? parts[1] : index + 1 < arguments.Count ? arguments[index + 1] : null;
            if (Enum.TryParse<FakeHostScenario>(value, ignoreCase: true, out var scenario)) return scenario;
        }

        return found;
    }
}
