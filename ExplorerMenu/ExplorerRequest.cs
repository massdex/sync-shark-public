using SyncShark.Core.Contracts;
using System.Text.Json;

namespace Massdex.SyncShark.Desktop;

internal sealed record ExplorerRequest(string Operation, string Path)
{
    internal static ExplorerRequest? Parse(string[] arguments)
    {
        if (!arguments.Contains(ExplorerHandlers.Argument, StringComparer.Ordinal)) return null;
        if (arguments.Length != 3 || arguments[0] != ExplorerHandlers.Argument)
            throw new InvalidDataException(ClientText.Get(ClientKey.ExplorerInvalid));
        return Validate(new ExplorerRequest(arguments[1], arguments[2]));
    }

    internal static ExplorerRequest Validate(ExplorerRequest request)
    {
        if (string.IsNullOrEmpty(request.Operation) || !ExplorerHandlers.Commands.ContainsKey(request.Operation) ||
            request.Path is not [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':', '\\', .. var rest] ||
            rest.IndexOfAny(['"', '/', ':']) >= 0 || rest.Any(char.IsControl))
            throw new InvalidDataException(ClientText.Get(ClientKey.ExplorerInvalid));
        return request with { Path = PathNames.NormalizeLocalPath(request.Path) };
    }

    internal string Label => ExplorerHandlers.Commands[Operation].Label;
    internal string Serialize() => JsonSerializer.Serialize(this);
    internal static ExplorerRequest Deserialize(string input) => Validate(JsonSerializer.Deserialize<ExplorerRequest>(input)
        ?? throw new InvalidDataException(ClientText.Get(ClientKey.ExplorerInvalid)));
}
