using System.Runtime.InteropServices;

namespace Massdex.SyncShark.Desktop.Services;

internal static class ExplorerOrder
{
    [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int StrCmpLogicalW(string left,string right);
    internal static readonly IComparer<string> Names=Comparer<string>.Create(StrCmpLogicalW);
}
