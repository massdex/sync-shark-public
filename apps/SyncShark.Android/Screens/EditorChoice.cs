using System;
using System.Collections.Generic;
using System.Linq;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>A name with its present value; a tap opens the fixed set of choices in place, below the name.</summary>
internal sealed class EditorChoice
{
    private readonly TextView value;
    private readonly View head, options;
    private readonly ImageView arrow;
    private readonly string label;
    private int? picked;
    /// <summary>The present choice. Read it only where there is one: from the start, or once a row was tapped.</summary>
    internal int Index => picked!.Value;
    internal event Action? Changed;

    internal EditorChoice(ScreenActivity ui,LinearLayout parent,string label,string[] values,int? initial) : this(ui,parent,label)
    {
        picked=values.Length==0 ? null : initial<0 ? 0 : initial; // A value that is not among them stands for the first.
        CheckedTextView[] rows=[];
        rows=Rows(ui,values,i=>{ picked=i; Paint(); Open(false); Changed?.Invoke(); });
        Paint();

        void Paint()
        {
            Say(picked is int index ? values[index] : null);
            for(int i=0;i<rows.Length;i++) Mark(rows[i],i==picked);
        }
    }

    private EditorChoice(ScreenActivity ui,LinearLayout parent,string label)
    {
        this.label=label;
        var box=ui.LayoutInflater.Inflate(Resource.Layout.editor_choice,parent,false)!;
        head=box.FindViewById(Resource.Id.choice_head)!;
        options=box.FindViewById(Resource.Id.choice_options)!;
        value=box.FindViewById<TextView>(Resource.Id.choice_input)!;
        arrow=box.FindViewById<ImageView>(Resource.Id.choice_arrow)!;
        box.FindViewById<TextView>(Resource.Id.choice_label)!.Text=label;
        head.Click+=(_,_)=>Open(options.Visibility!=ViewStates.Visible);
        Open(false);
        parent.AddView(box);
    }

    /// <summary>The same for several values; an empty set means all. The answer gives the set of chosen IDs as it stands when it is called, so a caller reads it at Apply.</summary>
    internal static Func<HashSet<string>> Many(ScreenActivity ui,LinearLayout parent,string label,(string Id,string Label)[] values,IReadOnlySet<string> chosen)
    {
        var choice=new EditorChoice(ui,parent,label);
        var selected=new HashSet<string>(chosen);
        CheckedTextView[] rows=[];
        rows=choice.Rows(ui,values.Select(v=>v.Label).ToArray(),i=>{ if(!selected.Remove(values[i].Id)) selected.Add(values[i].Id); Paint(); });
        Paint();
        return ()=>new HashSet<string>(selected);

        void Paint()
        {
            var labels=values.Where(v=>selected.Contains(v.Id)).Select(v=>v.Label).ToArray();
            choice.Say(labels.Length==0 ? ui.GetString(Resource.String.all_choices) : string.Join(ui.GetString(Resource.String.row_separator),labels));
            for(int i=0;i<rows.Length;i++) Mark(rows[i],selected.Contains(values[i].Id));
        }
    }

    private void Open(bool open)
    {
        options.Visibility=open ? ViewStates.Visible : ViewStates.Gone;
        arrow.SetImageDrawable(ActivityIcon.Sign(arrow.Context!,open ? GlyphPaths.Up : GlyphPaths.Down));
    }

    private void Say(string? text)
    {
        value.Text=text;
        head.ContentDescription=string.Join(head.Context!.GetString(Resource.String.row_separator),new[]{label,text}.Where(part=>!string.IsNullOrEmpty(part)));
    }

    private CheckedTextView[] Rows(ScreenActivity ui,string[] labels,Action<int> tapped) => labels.Select((text,i)=>{
        var row=(CheckedTextView)ui.LayoutInflater.Inflate(Resource.Layout.choice_option,(ViewGroup)options,false)!;
        row.Text=text; row.Click+=(_,_)=>tapped(i);
        ((ViewGroup)options).AddView(row);
        return row;
    }).ToArray();

    private static void Mark(CheckedTextView row,bool chosen)
    {
        row.Checked=chosen;
        row.SetTextAppearance(chosen ? Resource.Style.RowTitle : Resource.Style.RowLabel);
        // The chosen row has a fill of its own, white in High contrast.
        row.SetTextColor(new global::Android.Graphics.Color(MaterialColors.GetColor(row,chosen ? Resource.Attribute.colorOnSecondaryContainer : Resource.Attribute.colorOnSurface)));
        row.CheckMarkTintList=row.TextColors;
        row.SetCheckMarkDrawable(chosen ? ActivityIcon.Sign(row.Context!,GlyphPaths.For(TrayState.Watching)) : null);
        if(chosen) row.SetBackgroundResource(Resource.Drawable.choice_selected); else row.Background=null;
    }
}
