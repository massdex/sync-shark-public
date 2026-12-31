using System.ComponentModel;
using System.Text.RegularExpressions;

namespace SyncShark.Core.Contracts;

/// <summary>Every user- or log-visible sentence, from engine-strings.json. Keys and templates must match exactly.</summary>
public static class Text
{
    private static readonly Lazy<IReadOnlyDictionary<TextKey, string>> Templates = new(Load);

    /// <summary>Wire reason for an item muted across issues, distinct from its translated caption.</summary>
    public static readonly string MutedItemCode = nameof(TextKey.MutedItem);

    /// <summary>Fills the template for key with the supplied named values.</summary>
    public static string Get(TextKey key, params (TextArg Name, string Value)[] values) =>
        TextTemplate.Fill(Templates.Value[key], values.Select(v => (v.Name.ToString(), v.Value)).ToArray());

    /// <summary>All templates; loading throws if a key and a template don't match one to one.</summary>
    public static IReadOnlyDictionary<TextKey, string> All => Templates.Value;

    /// <summary>What the user reads of a failure: our own sentence, or the general one in the place of a technical text, which only the log keeps.</summary>
    public static string Of(Exception error) => Worded(error) ? error.Message : Get(TextKey.RequestFailed);

    // Only a whole catalogue sentence, with or without its filled places, is safe to show: no bare word, no answer of a provider and no sentence that holds the technical text of its cause. An empty place at its end goes with the space before it.
    private static bool Worded(Exception error) => All.Values.Contains(error.Message) || Ours(error) && error is not HttpRequestException
        && (error.InnerException is not { Message.Length: > 0 } cause || !error.Message.Contains(cause.Message, StringComparison.Ordinal) || Worded(cause))
        && All.Values.Any(template => Regex.IsMatch(error.Message,
            "^" + string.Join(".*", Regex.Split(template, @" ?\{[^{}]+\}").Select(Regex.Escape)) + "$", RegexOptions.Singleline));

    // .NET and Windows word their failures for programmers; ours is a text that our code wrote.
    // The thrower tells .NET apart: its assemblies are strong-named and ours are not. An exception that nothing threw, as WPF hands over for a video, has none.
    // Our code can also throw a failure with the text Windows gives its code, or with none, which .NET then fills in.
    /// <summary>Whether our own code wrote the text of the failure.</summary>
    public static bool Ours(Exception error) => error.TargetSite?.Module.Assembly.GetName().GetPublicKeyToken() is { Length: 0 }
        && error.Message != new Win32Exception(error is Win32Exception native ? native.NativeErrorCode : error.HResult & ushort.MaxValue).Message
        && error.Message != (error.GetType().GetConstructor(Type.EmptyTypes)?.Invoke(null) as Exception)?.Message;

    private static IReadOnlyDictionary<TextKey, string> Load()
    {
        using var doc = EmbeddedJson.Load(typeof(Text).Assembly, ResourceNames.Strings);
        var map = new Dictionary<TextKey, string>();
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            // Exact declared names only (no numeric spellings, no case folding); a repeated key is an error.
            if (!EnumNames.TryExact<TextKey>(property.Name, out var key)) throw new InvalidDataException(property.Name);
            var template = property.Value.GetString() ?? throw new InvalidDataException(property.Name);
            template = Regex.Replace(template, @"\{([^{}]+)\}", match =>
                match.Groups[1].Value switch
                {
                    "0" => DeviceWords.Device,
                    "1" => DeviceWords.Bin,
                    "2" => DeviceWords.Os,
                    var name when EnumNames.TryExact<TextArg>(name, out _) => match.Value,
                    _ => throw new InvalidDataException(match.Value),
                });
            if (!map.TryAdd(key, template)) throw new InvalidDataException(property.Name);
        }
        foreach (var key in Enum.GetValues<TextKey>())
            if (!map.ContainsKey(key)) throw new InvalidDataException(key.ToString());
        return map;
    }
}
