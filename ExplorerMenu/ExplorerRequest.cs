using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;
using System.Text.Json;

namespace Massdex.SyncShark.Desktop;

internal sealed record ExplorerRequest(string Operation, string Path)
{
    internal static ExplorerRequest? Parse(string[] arguments)
    {
        if (!arguments.Contains(ExplorerHandlers.Argument, StringComparer.Ordinal)) return null;
        if (arguments.Length != 3 || arguments[0] != ExplorerHandlers.Argument)
            throw new InvalidDataException(DesktopText.Get("ExplorerInvalid"));
        return Validate(new ExplorerRequest(arguments[1], arguments[2]));
    }

    internal static ExplorerRequest Validate(ExplorerRequest request)
    {
        if (string.IsNullOrEmpty(request.Operation) || !ExplorerHandlers.Commands.ContainsKey(request.Operation) ||
            string.IsNullOrWhiteSpace(request.Path) ||
            request.Path.IndexOfAny(['\0', '"', '\r', '\n']) >= 0 ||
            !System.IO.Path.IsPathFullyQualified(request.Path) || request.Path.StartsWith("\\\\", StringComparison.Ordinal) ||
            request.Path.Length < 3 || request.Path[1] != ':' || request.Path[2] != '\\' ||
            request.Path.Any(char.IsControl) || request.Path.Contains('/') || request.Path[2..].Contains(':'))
            throw new InvalidDataException(DesktopText.Get("ExplorerInvalid"));
        return request with { Path = PathNames.NormalizeLocalPath(request.Path) };
    }

    internal string Label => ExplorerHandlers.Commands[Operation].Label;
    internal string Serialize() => JsonSerializer.Serialize(this);
    internal static ExplorerRequest Deserialize(string input) => Validate(JsonSerializer.Deserialize<ExplorerRequest>(input)
        ?? throw new InvalidDataException(DesktopText.Get("ExplorerInvalid")));
}
