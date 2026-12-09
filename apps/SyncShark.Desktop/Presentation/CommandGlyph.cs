using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;
using System.Windows;
using System.Windows.Controls;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>A small command glyph that follows its host control's foreground, reused from v0.3.88.</summary>
public sealed class CommandGlyph : ContentControl
{
    /// <summary>The glyph name dependency property.</summary>
    public static readonly DependencyProperty IconNameProperty = DependencyProperty.Register(
        nameof(IconName), typeof(string), typeof(CommandGlyph),
        new PropertyMetadata("info", (owner, change) =>
            ((CommandGlyph)owner).SetIcon(change.NewValue?.ToString() ?? "info")));

    /// <summary>Glyph names other types pass in code: each spells a <see cref="GeometryFor"/> case.</summary>
    internal const string BrokenSync = "brokenSync", Paste = "Paste";

    /// <summary>Only file rows supply this name; Windows resolves its icon without opening the file.</summary>
    public static readonly DependencyProperty FileNameProperty = DependencyProperty.Register(
        nameof(FileName), typeof(string), typeof(CommandGlyph),
        new PropertyMetadata(null, (owner, _) => ((CommandGlyph)owner).SetIcon(((CommandGlyph)owner).IconName)));

    /// <summary>The file name for a Windows association icon.</summary>
    public string? FileName { get => (string?)GetValue(FileNameProperty); set => SetValue(FileNameProperty, value); }

    static CommandGlyph()
    {
        WidthProperty.OverrideMetadata(typeof(CommandGlyph), new FrameworkPropertyMetadata(18d));
        HeightProperty.OverrideMetadata(typeof(CommandGlyph), new FrameworkPropertyMetadata(18d));
    }

    /// <summary>Creates the glyph control.</summary>
    public CommandGlyph()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
        SetIcon("info");
    }

    /// <summary>The glyph's name from <see cref="GeometryFor"/>.</summary>
    public string IconName
    {
        get => (string)GetValue(IconNameProperty);
        set => SetValue(IconNameProperty, value);
    }

    /// <summary>The geometry for one command glyph name.</summary>
    private static Geometry GeometryFor(string name)
    {
        var data = name switch
        {
            "Documents" => "M5,2 H15 L20,7 V22 H5 Z M8,11 H17 M8,15 H17 M8,19 H14",
            "Spreadsheets" => "M3,4 H21 V20 H3 Z M3,9 H21 M3,14 H21 M9,9 V20 M15,9 V20",
            "Presentations" => "M2,3 H22 M4,4 V16 H20 V4 M12,16 V20 M8,22 L12,19 16,22",
            "Pdf" => "M5,2 H15 L20,7 V22 H5 Z M7,18 Q12,12 12,7 Q12,13 17,16 Q12,14 7,18",
            "Images" => "M3,4 H21 V20 H3 Z M4,17 L9,11 13,15 16,12 20,17 M15,8 H16",
            "Video" => "M2,5 H16 V19 H2 Z M16,10 L22,6 V18 L16,14",
            "Audio" => "M9,17 V5 L20,3 V15 M9,17 A3,3 0 1 1 6,14 H9 M20,15 A3,3 0 1 1 17,12 H20",
            "Archives" => "M5,2 H19 V22 H5 Z M11,2 V5 H13 V8 H11 V11 H13 V14 M10,15 H14 V19 H10 Z",
            "CodeText" => "M8,6 L2,12 8,18 M16,6 L22,12 16,18 M14,4 L10,20",
            "FilterUpload" => "M12,20 V4 M5,11 L12,4 19,11",
            "download" => "M12,4 V20 M5,13 L12,20 19,13",
            "Cut" => "M8,15 L20,3 M16,15 L4,3 M9,18 A3,3 0 1 1 3,18 A3,3 0 1 1 9,18 M21,18 A3,3 0 1 1 15,18 A3,3 0 1 1 21,18",
            "Paste" => "M8,5 H4 V22 H20 V5 H16 M8,3 H16 V7 H8 Z M8,12 H16 M8,16 H16",
            "SelectAll" => "M3,8 V3 H8 M16,3 H21 V8 M21,16 V21 H16 M8,21 H3 V16 M7,8 H17 M7,12 H17 M7,16 H17",
            "copy" => "M8,7 H20 V21 H8 Z M5,17 H3 V3 H15 V5",
            "edit" => "M4,16 L16,4 20,8 8,20 3,21 Z",
            "back" => "M15,5 L8,12 15,19",
            "sort" => "M3,5 H21 M3,12 H16 M3,19 H11",
            "grid" => "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z",
            "compactRows" => "M4,7 H20 M4,12 H20 M4,17 H20",
            "filter" => "M3,4 H21 L14,13 V20 L10,18 V13 Z",
            "bell" => "M4,17 H20 L18,14 V10 A6,6 0 0 0 6,10 V14 Z M10,20 Q12,23 14,20",
            nameof(FileGroup.Other) or "file" => "M5,2 H14 L20,8 V22 H5 Z M14,2 V8 H20",
            "settings" => "M9,3 H15 L16,6 19,6 22,11 20,14 21,17 16,21 12,20 9,21 4,17 5,14 2,11 5,6 8,6 Z M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12",
            "person" => "M17,7 A5,5 0 1 1 7,7 A5,5 0 1 1 17,7 M3,23 V20 C3,12 21,12 21,20 V23",
            "search" => "M18,10 A7,7 0 1 1 4,10 A7,7 0 1 1 18,10 M16,16 L22,22",
            "home" => "M3,10 L12,3 21,10 M5,9 V21 H10 V14 H14 V21 H19 V9",
            "activity" => "M2,12 H6 L9,4 14,20 17,12 H22",
            nameof(FileGroup.Folders) or "folder" => "M3,6 H9 L11,8 H21 V20 H3 Z M3,6 V4 H9 L11,6",
            "cloud" => "M6,19 H18 C24,19 24,10 18,10 C18,2 6,2 6,10 C0,10 0,19 6,19 Z",
            "attention" => "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,7 V13 M12,17 V18",
            "history" => "M3,10 A9,9 0 1 1 4,18 M3,3 V10 H10 M12,7 V12 L16,14",
            "brokenSync" => "M4,4 L20,20 M3,10 A9,9 0 0 1 5,6 M10,3 A9,9 0 0 1 19,5 L21,8 M21,2 V8 H15 M21,14 A9,9 0 0 1 19,18 M14,21 A9,9 0 0 1 5,19 L3,16 M3,22 V16 H9",
            "sync" => "M3,10 A9,9 0 0 1 19,5 L21,8 M21,2 V8 H15 M21,14 A9,9 0 0 1 5,19 L3,16 M3,22 V16 H9",
            "pause" => "M6,4 H9 V20 H6 Z M15,4 H18 V20 H15 Z",
            "play" => "M7,3 L21,12 7,21 Z",
            "check" => "M4,12 L9,17 20,6",
            "save" => "M4,3 H17 L21,7 V21 H3 V3 Z M7,3 V10 H17 V3 M7,21 V14 H17 V21",
            "delete" => "M4,6 H20 M9,6 V3 H15 V6 M6,6 L7,21 H17 L18,6 M10,10 V17 M14,10 V17",
            "close" => "M5,5 L19,19 M19,5 L5,19",
            "minimize" => "M4,16 H20",
            "maximize" => "M4,4 H20 V20 H4 Z",
            "add" => "M12,3 V21 M3,12 H21",
            "external" => "M14,3 H21 V10 M21,3 L10,14 M10,4 H4 V20 H20 V14",
            "FilterMove" or "right" => "M9,5 L16,12 9,19",
            "up" => "M5,15 L12,8 19,15",
            "down" => "M5,8 L12,15 19,8",
            "more" => "M12,4 V5 M12,11 V12 M12,18 V19",
            "computer" => "M2,3 H22 V17 H2 Z M12,17 V22 M7,22 H17",
            _ => "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,10 V18 M12,6 V7",
        };
        return Geometry.Parse(data);
    }

    /// <summary>One glyph element that follows its host control's foreground unless a stroke is given.</summary>
    private void SetIcon(string name)
    {
        if (!string.IsNullOrWhiteSpace(FileName))
        {
            // SHGFI_USEFILEATTRIBUTES: resolve the association even for a remote or deleted file.
            var suffix = System.IO.Path.GetExtension(FileName);
            if (HasHandler(suffix) && SHGetFileInfo("item" + suffix, 0x80, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x110) != IntPtr.Zero && info.Icon != IntPtr.Zero)
            {
                try { Content = new Image { Source = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()) }; }
                finally { DestroyIcon(info.Icon); }
                return;
            }
            name = FileTypes.FromExtension(suffix).ToString();
        }
        if (name == "dropbox" && TryFindResource("DropboxIconTemplate") is DataTemplate dropbox)
        {
            Content = dropbox.LoadContent();
            return;
        }
        var path = new ShapePath
        {
            Data = GeometryFor(name),
            Width = 24,
            Height = 24,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.None,
        };
        path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding
        {
            Path = new PropertyPath(Control.ForegroundProperty),
            RelativeSource = new System.Windows.Data.RelativeSource(
                System.Windows.Data.RelativeSourceMode.FindAncestor,
                typeof(Control), 1),
        });

        Content = new Viewbox
        {
            Child = new Canvas { Width = 24, Height = 24, Children = { path } },
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    // Ask for the default app, not the generic Unknown/Open With handler. No file path is queried.
    internal static bool HasHandler(string extension)
    {
        const uint ignoreUnknown = 0x400, friendlyAppName = 4;
        uint length = 0;
        return extension.Length != 0 && AssocQueryString(ignoreUnknown, friendlyAppName, extension, null, IntPtr.Zero, ref length) == 1 && length > 1;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW", ExactSpelling = true)]
    private static extern int AssocQueryString(uint flags, uint query, string extension, string? verb, IntPtr value, ref uint length);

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
