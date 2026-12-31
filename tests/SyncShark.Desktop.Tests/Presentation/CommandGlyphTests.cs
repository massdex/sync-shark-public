using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.Layout;

namespace Massdex.SyncShark.Desktop.Tests.Presentation;

/// <summary>What a command glyph draws for a file name and for an icon name.</summary>
[Collection(nameof(WpfCollection))]
public sealed class CommandGlyphTests(WpfTestApp wpf)
{
    /// <summary>Rows of one file type share the image that Windows gave once.</summary>
    [Fact]
    public void Files_of_one_type_share_one_Windows_icon() => wpf.Run(_ =>
    {
        const string type = ".txt";
        var first = Assert.IsType<Image>(new CommandGlyph { FileName = "First" + type }.Content);
        var second = Assert.IsType<Image>(new CommandGlyph { FileName = "Second" + type.ToUpperInvariant() }.Content);
        Assert.Same(first.Source, second.Source);
    });

    /// <summary>A name without a drawing is an error, not another icon; no name draws nothing.</summary>
    [Fact]
    public void An_unknown_icon_name_is_refused() => wpf.Run(_ =>
    {
        Assert.Null(new CommandGlyph().Content);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CommandGlyph { IconName = "not-an-icon" });
    });

    /// <summary>Each sign that the app names by a literal, in code or in XAML, has a drawing; a name without one ends the window when it is drawn.</summary>
    [Fact]
    public void Every_sign_named_in_code_or_Xaml_has_a_drawing() => wpf.Run(_ =>
    {
        var app = typeof(CommandGlyph).Assembly;
        var code = app.GetTypes().SelectMany(CompiledMethods.Of).SelectMany(NamedSigns)
            .Append((nameof(CommandGlyph.Device), CommandGlyph.Device))
            .Concat(Enum.GetNames<NavGlyph>().Select(name => (nameof(NavGlyph), name)));
        var pages = Directory.EnumerateFiles(SourceTextFenceTests.DesktopSource(), "*.xaml", SearchOption.AllDirectories)
            .SelectMany(file => NamedSigns(XDocument.Load(file)).Select(name => (Path.GetFileName(file), name)));
        Assert.Empty(Undrawn(code));
        Assert.Empty(Undrawn(pages));

        Func<bool, WorkspaceMenuItem> entry = known => WorkspaceMenuItem.Entry("Name", known ? "sync" : "made-up");
        Assert.Equal("made-up", Assert.Single(Undrawn(NamedSigns(entry.Method))).Name);
        var page = XDocument.Parse("<Grid><CommandGlyph IconName='made-up'/><CommandGlyph IconName='{Binding Sign, FallbackValue=made-up}'/><Setter Property='IconName' Value='made-up'/><ComboBox Tag='made-up'/></Grid>");
        Assert.Equal(Enumerable.Repeat("made-up", 4), NamedSigns(page));
    });

    private static (string Place, string Name)[] Undrawn(IEnumerable<(string Place, string Name)> named) => named.Where(sign =>
    {
        try
        {
            return new CommandGlyph { IconName = sign.Name }.Content == null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }
    }).ToArray();

    // The picker of an icon choice keeps the name of its sign in Tag.
    private static IEnumerable<string> NamedSigns(XDocument page) =>
        from element in page.Descendants()
        from attribute in element.Attributes()
        let property = attribute.Name.LocalName == "Value" ? (string?)element.Attribute("Property") : attribute.Name.LocalName
        where property == nameof(CommandGlyph.IconName) || property == "Tag" && (element.Name.LocalName == "ComboBox" || (string?)element.Parent?.Attribute("TargetType") == "ComboBox")
        from name in attribute.Value.StartsWith('{')
            ? Regex.Matches(attribute.Value, @"(?:FallbackValue|TargetNullValue)\s*=\s*([\w-]+)").Select(match => match.Groups[1].Value)
            : [attribute.Value]
        select name;

    private static bool TakesSign(string? name) => name != null && Regex.IsMatch(name, "(?:Icon|IconName|Glyph)$", RegexOptions.IgnoreCase);

    // Follows the literals over the evaluation stack to each argument, property or result that is named for a sign. Both sides of a choice arrive.
    // shortcut: a literal that goes through a local variable or a collection first is not seen; follow those too when the app names a sign that way.
    private static IEnumerable<(string Place, string Name)> NamedSigns(MethodBase method)
    {
        var stack = new Stack<string[]>();
        var arriving = new Dictionary<int, string[][]>();
        var reached = true;
        string[] Pop() => stack.TryPop(out var top) ? top : [];
        foreach (var (code, il, operand) in CompiledMethods.Instructions(method))
        {
            arriving.Remove(operand - code.Size, out var other);
            if (!reached) stack = new(other ?? []);
            else if (other != null) stack = new(stack.Reverse().Zip(other, (here, there) => here.Union(there).ToArray()));
            reached = code.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw);

            var called = code.FlowControl == FlowControl.Call && code != OpCodes.Calli || code == OpCodes.Newobj
                ? method.Module.ResolveMethod(BitConverter.ToInt32(il, operand), method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null) : null;
            var signs = new List<string>();
            if (called != null)
            {
                foreach (var parameter in called.GetParameters().Reverse())
                {
                    var value = Pop();
                    if (parameter.ParameterType == typeof(string) && (TakesSign(parameter.Name) || called.Name.StartsWith("set_", StringComparison.Ordinal) && TakesSign(called.Name))) signs.AddRange(value);
                }
                if (!called.IsStatic && code != OpCodes.Newobj) Pop();
                if (code == OpCodes.Newobj || called is MethodInfo { ReturnType: var type } && type != typeof(void)) stack.Push([]);
            }
            else if (code == OpCodes.Ret)
            {
                if (method is MethodInfo { ReturnType: var type } && type == typeof(string) && TakesSign(method.Name)) signs.AddRange(Pop());
            }
            else if (code == OpCodes.Dup)
            {
                stack.Push(stack.TryPeek(out var top) ? top : []);
            }
            else
            {
                for (var i = Count(code.StackBehaviourPop); i > 0; i--) Pop();
                for (var i = Count(code.StackBehaviourPush); i > 0; i--) stack.Push(code == OpCodes.Ldstr ? [method.Module.ResolveString(BitConverter.ToInt32(il, operand))] : []);
            }
            foreach (var sign in signs) yield return ($"{method.DeclaringType}.{method.Name}", sign);

            var target = code.OperandType switch
            {
                OperandType.ShortInlineBrTarget => operand + 1 + (sbyte)il[operand],
                OperandType.InlineBrTarget => operand + 4 + BitConverter.ToInt32(il, operand),
                _ => 0,
            };
            if (target <= operand) continue;
            var leaving = stack.Reverse().ToArray();
            arriving[target] = arriving.TryGetValue(target, out var before) ? before.Zip(leaving, (one, two) => one.Union(two).ToArray()).ToArray() : leaving;
        }
    }

    // The names of the stack behaviours list one part for each value: Pop0, Popi, Popi_pop1.
    private static int Count(StackBehaviour behaviour) =>
        behaviour is StackBehaviour.Pop0 or StackBehaviour.Push0 or StackBehaviour.Varpop or StackBehaviour.Varpush ? 0 : behaviour.ToString().Split('_').Length;
}
