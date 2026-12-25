using System.IO;
using System.Reflection;
using System.Reflection.Emit;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>Fenced controls are constructed only by their house owner.</summary>
public sealed class ControlOwnerTests
{
    /// <summary>Controls with an owner of their own are created only there.</summary>
    [Fact]
    public void Only_the_house_owner_constructs_fenced_controls()
    {
        var assembly = typeof(DesktopText).Assembly;
        var violations = assembly.GetTypes().SelectMany(CompiledMethods.Of).SelectMany(m => RawConstructions(m).Select(t => $"{m.DeclaringType}.{m.Name}: {t}"));
        Assert.Empty(violations);
        Func<object> raw = () => new System.Windows.Controls.ContextMenu();
        Assert.Contains(typeof(System.Windows.Controls.ContextMenu), RawConstructions(raw.Method));
    }

    private static readonly Lazy<HashSet<Type>> HouseOwners = new(() => SourceTextFenceTests.WorkspaceStyles(Path.Combine(SourceTextFenceTests.DesktopSource(),"Themes","Workspace.xaml")).Values.Where(t=>t.Assembly==typeof(DesktopText).Assembly).ToHashSet());

    private static IEnumerable<Type> RawConstructions(MethodBase method)
    {
        foreach (var (op, il, offset) in CompiledMethods.Instructions(method))
        {
            if (op != OpCodes.Newobj && !(op == OpCodes.Call && method.IsConstructor)) continue;
            if (method.Module.ResolveMethod(BitConverter.ToInt32(il, offset), method.DeclaringType?.GetGenericArguments(),
                method.IsGenericMethod ? method.GetGenericArguments() : null) is not ConstructorInfo ctor || ctor.DeclaringType is not {} type) continue;
            if (typeof(System.Windows.Forms.ToolStripDropDownMenu).IsAssignableFrom(type) || typeof(System.Windows.Forms.ToolStripMenuItem).IsAssignableFrom(type)) { yield return type; continue; }
            if (!SourceTextFenceTests.HouseKind(type)) continue;
            var owner = typeof(global::Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem);
            if (method.DeclaringType == owner && (type == owner || type == typeof(System.Windows.Controls.ContextMenu) || op == OpCodes.Call && type == owner.BaseType)) continue;
            if (op == OpCodes.Call && method.DeclaringType is {} derived && derived.BaseType == type && HouseOwners.Value.Contains(derived)) continue;
            yield return type;
        }
    }
}
