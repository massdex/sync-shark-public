#if SYNC_SHARK_DIAGNOSTICS
using Android.App;
using Android.Content;
using AndroidX.Core.Content;

namespace SyncShark.Android.Screens;

[ContentProvider(new[]{"${applicationId}.diagnostics"}, Exported=false, GrantUriPermissions=true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource="@xml/diagnostics_paths")]
public sealed class DiagnosticsProvider : FileProvider { }
#endif
