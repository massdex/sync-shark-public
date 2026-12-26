using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>Asks Windows for the icon of a file type.</summary>
internal static class FileTypeIcons
{
    // One answer for each file type shown, also when it has no icon, so a row that scrolls into view asks Windows nothing.
    // shortcut: a changed default app shows its icon after a restart; drop the entry when Windows announces the change.
    private static readonly Dictionary<string, ImageSource?> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon of an extension's default app, or null when Windows has none. <paramref name="ask"/> answers in place of Windows.</summary>
    internal static ImageSource? For(string extension, Func<string, ImageSource?>? ask = null) => Known.TryGetValue(extension, out var known) ? known : Known[extension] = (ask ?? Ask)(extension);

    private static ImageSource? Ask(string extension)
    {
        // By attributes only: resolve the association even for a remote or deleted file.
        if (!HasHandler(extension) || SHGetFileInfo("item" + extension, NormalFile, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), IconByAttributes) == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(info.Icon); }
    }

    // Ask for the default app, not the generic Unknown/Open With handler. No file path is queried.
    private static bool HasHandler(string extension)
    {
        const uint ignoreUnknown = 0x400, friendlyAppName = 4;
        uint length = 0;
        return extension.Length != 0 && AssocQueryString(ignoreUnknown, friendlyAppName, extension, null, IntPtr.Zero, ref length) == 1 && length > 1;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW", ExactSpelling = true)]
    private static extern int AssocQueryString(uint flags, uint query, string extension, string? verb, IntPtr value, ref uint length);

    // winnt.h FILE_ATTRIBUTE_NORMAL; shellapi.h SHGFI_ICON | SHGFI_USEFILEATTRIBUTES.
    private const uint NormalFile = 0x80, IconByAttributes = 0x100 | 0x10;

    // shellapi.h SHFILEINFO: szDisplayName is MAX_PATH (260) characters, szTypeName is 80.
    private const int DisplayNameChars = 260, TypeNameChars = 80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = DisplayNameChars)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TypeNameChars)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW", ExactSpelling = true)]
    private static extern IntPtr SHGetFileInfo(string name, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
