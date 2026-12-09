using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Displays history metadata without expanding paths into every row.</summary>
internal sealed class ActivityRows(Main ui, IReadOnlyList<ActivityEntry> rows, string separator, string device, string bin) : BaseAdapter<ActivityEntry>
{
    public override int Count => rows.Count;
    public override ActivityEntry this[int position] => rows[position];
    public override long GetItemId(int position) => position;
    public override View GetView(int position, View convertView, ViewGroup parent)
    {
        var view = convertView ?? ui.LayoutInflater.Inflate(Resource.Layout.activity_row,parent,false);
        var (line,run,pair) = rows[position];
        view.FindViewById<TextView>(Resource.Id.row_title).Text = RunLineText.Title(line,run);
        view.FindViewById<TextView>(Resource.Id.row_detail).Text = string.Join(separator,
            new[]{RunLineText.Subtitle(line,run,device,bin),pair,RunLineText.Size(line)}.Where(s=>!string.IsNullOrEmpty(s)));
        view.FindViewById<TextView>(Resource.Id.row_time).Text = line.At?.LocalDateTime.ToShortTimeString();
        var icon = view.FindViewById<ImageView>(Resource.Id.row_icon);
        icon.SetImageResource(run != null ? Resource.Drawable.ic_clock : RunLineText.Icon(line) switch {
            "folder" => Resource.Drawable.ic_pairs, "file" => Icon(FileTypes.FromExtension(Path.GetExtension(line.Event.Path))),
            _ => Resource.Drawable.ic_activity
        });
        return view;
    }
    private static int Icon(FileGroup group) => group switch {
        FileGroup.Images or FileGroup.Video => Resource.Drawable.ic_media,
        FileGroup.Audio => Resource.Drawable.ic_audio,
        FileGroup.Spreadsheets => Resource.Drawable.ic_grid,
        FileGroup.CodeText => Resource.Drawable.ic_code,
        FileGroup.Folders or FileGroup.Archives => Resource.Drawable.ic_pairs,
        _ => Resource.Drawable.ic_file
    };
}
