using System;
using Android.Views;
using Android.Widget;

namespace SyncShark.Android.Screens;

/// <summary>The one look of a page or card that has nothing to show: the fin, what is missing, why, and the next step.</summary>
internal static class EmptyState
{
    /// <summary>Adds it to the parent and returns it. The caller removes it when there is something to show.</summary>
    internal static View Show(ViewGroup parent, string text, string? hint = null, string? action = null, Action? act = null)
    {
        View view = LayoutInflater.From(parent.Context)!.Inflate(Resource.Layout.empty_state,parent,false)!;
        Part(Resource.Id.empty_text,text);
        Part(Resource.Id.empty_hint,hint);
        Part(Resource.Id.empty_action,action);
        view.FindViewById(Resource.Id.empty_action)!.Click += (_,_) => act?.Invoke();
        parent.AddView(view);
        return view;

        void Part(int id, string? words)
        {
            var part = view.FindViewById<TextView>(id)!;
            part.Text = words;
            part.Visibility = string.IsNullOrEmpty(words) ? ViewStates.Gone : ViewStates.Visible;
        }
    }
}
