#nullable enable
using Android.App;
using Android.Content;
using AndroidX.Core.Content;

namespace SyncShark.Android.Screens;

/// <summary>Grants read access to individual diagnostics exports.</summary>
[ContentProvider(new[] { "${applicationId}" + DiagnosticsProvider.AuthoritySuffix }, Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/diagnostics_paths")]
public sealed class DiagnosticsProvider : FileProvider
{
    internal const string AuthoritySuffix = ".diagnostics";
    internal static string ExportDirectory(Context context, string cache)
    {
        using var paths = context.Resources!.GetXml(Resource.Xml.diagnostics_paths)!;
        // Android's resource reader does not atomize names, so ReadToFollowing's reference match never succeeds,
        // and the resource parser finds an attribute without a namespace only under a null namespace.
        while (!paths.IsStartElement("cache-path"))
        {
            if (!paths.Read()) throw new System.IO.InvalidDataException(nameof(Resource.Xml.diagnostics_paths));
        }
        return System.IO.Path.Combine(cache, paths.GetAttribute("path", null)!);
    }
}
