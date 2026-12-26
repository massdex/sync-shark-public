using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>The Desktop modules depend on each other only in the designated direction.</summary>
public sealed class DependencyDirectionTests
{
    /// <summary>The compiled app depends only in the allowed directions.</summary>
    [Fact]
    public void The_compiled_dependency_direction_is_respected()
    {
        var assembly = typeof(PairsViewModel).Assembly;
        var violations = new List<string>();
        foreach (var type in assembly.GetTypes())
        {
            var source = NamespaceOf(type);
            foreach (var dependency in Dependencies(type))
            {
                var target = NamespaceOf(dependency);
                if (type == typeof(global::Massdex.SyncShark.Desktop.Services.ThemeService) && dependency == typeof(global::SyncShark.Core.Store.LaunchAppearance)) continue;
                if (!IsAllowedDependency(source,target))
                {
                    violations.Add(source + " -> " + target + " (" + type.FullName + ")");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    /// <summary>A screen touches a file or folder only at the places named here; every other effect goes through the host or a service.</summary>
    [Fact]
    public void Screens_change_no_files()
    {
        var found = typeof(PairsViewModel).Assembly.GetTypes().Where(type => ScreenModule(NamespaceOf(type))).SelectMany(FileOperations);
        Assert.Equal(ScreenFileOperations.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    /// <summary>Each file operation is found with its member, a second one in the same member or in another too, and so is a temporary file; working on a path is not one.</summary>
    [Fact]
    public void The_file_check_has_passing_and_failing_fixtures()
    {
        const string delete = "File: Void Delete(System.String)", temporary = "Path: System.String GetTempFileName()";
        var found = typeof(FileDeleter).GetNestedTypes(BindingFlags.NonPublic).Prepend(typeof(FileDeleter)).SelectMany(FileOperations);
        Assert.Equal(new[] { "Call: " + delete, "Call: " + delete, "Later: " + delete, "Later: " + temporary }.Select(use => nameof(DependencyDirectionTests) + "." + use),
            found.Order(StringComparer.Ordinal));
        Assert.True(ScreenModule("Massdex.SyncShark.Desktop.ViewModels.Files"));
        Assert.False(ScreenModule("Massdex.SyncShark.Desktop.Services"));
    }

    private static class FileDeleter
    {
        internal static void Call(string folder)
        {
            File.Delete(Path.Combine(folder, "a"));
            File.Delete(Path.Combine(folder, "b"));
        }

        // The compiler moves this body into a nested type.
        internal static async Task Later()
        {
            await Task.Yield();
            File.Delete(Path.GetTempFileName());
        }
    }

    // The folder check of a new pair, and the temporary file that holds a PDF preview: it is made, then opened so that it deletes itself when closed.
    private static readonly string[] ScreenFileOperations =
    [
        "PairsViewModel.Create: Directory: Boolean Exists(System.String)",
        "FileMedia.Load: Path: System.String GetTempFileName()",
        "FileMedia.Load: FileStream: Void .ctor(System.String, System.IO.FileStreamOptions)",
    ];

    // Every use of a file operation in the code of a type, each as the member it was written in and the exact overload.
    private static IEnumerable<string> FileOperations(Type type)
    {
        return CompiledMethods.Of(type).SelectMany(method => Members(method).Where(FileOperation).Select(call => $"{Outer(type).Name}.{Written(method)}: {call.DeclaringType!.Name}: {call}"));

        static Type Outer(Type type) => type.DeclaringType is { } outer ? Outer(outer) : type;

        // The compiler puts the name of the member in angle brackets when it moves a lambda or an async body elsewhere.
        static string Written(MethodBase method) => Regex.Match(method.DeclaringType!.Name + "." + method.Name, @"<([\w.]+)>") is { Success: true } moved ? moved.Groups[1].Value : method.Name;
    }

    private static bool ScreenModule(string source) => Regex.IsMatch(source, @"^Massdex\.SyncShark\.Desktop\.(ViewModels|Views|Presentation|Text)(\.|$)");

    private static bool FileOperation(MemberInfo member) => member is MethodBase { DeclaringType: { } type } &&
        (type == typeof(Path) && member.Name == nameof(Path.GetTempFileName) || type == typeof(File) || type == typeof(Directory) || type == typeof(FileStream) || type == typeof(StreamReader) || type == typeof(StreamWriter) ||
         type == typeof(RandomAccess) || typeof(FileSystemInfo).IsAssignableFrom(type));

    /// <summary>The Desktop builds in the client API it shares, so it needs neither the host's nor the CLI's program.</summary>
    [Fact]
    public void The_desktop_assembly_does_not_reference_host_engine_or_cli() =>
        Assert.DoesNotContain(typeof(PairsViewModel).Assembly.GetReferencedAssemblies(), assembly =>
            assembly.Name!.Contains("SyncShark.Engine", StringComparison.OrdinalIgnoreCase) || assembly.Name.Equals("syncshark", StringComparison.OrdinalIgnoreCase) ||
            assembly.Name.Equals("Sync Shark", StringComparison.OrdinalIgnoreCase));

    /// <summary>The rule accepts an allowed dependency and refuses a forbidden one.</summary>
    [Fact]
    public void The_dependency_rule_has_passing_and_failing_fixtures()
    {
        Assert.True(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels",
            "Massdex.SyncShark.Desktop.Host"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.Text",
            "Massdex.SyncShark.Desktop.ViewModels"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels",
            "Massdex.SyncShark.Desktop.Views"));
        Assert.True(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels", "SyncShark.Core.Contracts"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels", "SyncShark.Core.Store"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.Host", "SyncShark.Core.Loop"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels.Files", "SyncShark.Dropbox"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.Views", "System.Net.Http"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels", "Microsoft.Win32"));
        Assert.True(IsAllowedDependency("Massdex.SyncShark.Desktop.Services", "Microsoft.Win32"));
        Assert.True(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels", "System.IO"));
    }

    /// <summary>A dependency that appears only inside a method is found as well.</summary>
    [Fact]
    public void A_method_body_only_operation_reference_is_seen()
    {
        var dependencies = Dependencies(typeof(BodyCaller));
        Assert.Contains(typeof(BodyTarget), dependencies);
        Assert.Contains(typeof(GenericArgument), dependencies);
        Assert.Contains(typeof(FieldValue), dependencies);
        Assert.Contains(typeof(ReturnValue), dependencies);
        Assert.Contains(typeof(ParameterValue), dependencies);
    }

    private sealed class GenericArgument;
    private sealed class FieldValue;
    private sealed class ReturnValue;
    private sealed class ParameterValue;

    private static class BodyTarget
    {
        internal static readonly FieldValue Field = new();
        internal static ReturnValue Touch<T>(ParameterValue? value)
        {
            return new();
        }
    }

    private static class BodyCaller
    {
        internal static void Call()
        {
            GC.KeepAlive(BodyTarget.Field);
            BodyTarget.Touch<GenericArgument>(null);
        }
    }

    // A Windows or process facility belongs to the modules that wrap it.
    private static readonly (string Space, string[] Modules)[] OwnedOutside =
    [
        ("Microsoft.VisualBasic", ["Services"]), ("Microsoft.Win32", ["Host", "Services"]), ("System.Diagnostics", ["Host", "Services"]),
        ("System.Drawing", ["Services"]), ("System.IO.Pipes", ["Host", "Services"]), ("System.Security.Principal", ["Services"]), ("Windows", ["Views"]),
    ];

    // Every module may use these. What stands in neither list, such as Dropbox, the web or a database, is refused.
    private static readonly string[] FreeOutside =
    [
        "MS", "SyncShark.Cli.Shared", "SyncShark.Host.Presentation", "System.Collections", "System.ComponentModel", "System.Globalization", "System.IO",
        "System.Linq", "System.Reflection", "System.Runtime", "System.Text", "System.Threading", "System.Windows",
    ];

    private static bool Within(string target, string space) => target == space || target.StartsWith(space + ".", StringComparison.Ordinal);

    private static bool IsAllowedDependency(string source, string target)
    {
        // The launch reader is the only non-contract dependency, checked by exact type above.
        if (Regex.IsMatch(target, @"^SyncShark\.Core(\.|$)"))
        {
            return Regex.IsMatch(target, @"^SyncShark\.Core\.Contracts(\.|$)");
        }

        if (!target.StartsWith("Massdex.SyncShark.Desktop", StringComparison.Ordinal))
        {
            var module = Regex.Match(source, @"^Massdex\.SyncShark\.Desktop(?:\.(\w+)|$)");
            if (!module.Success || target.Length == 0 || Within(target, "Massdex.SyncShark")) return true;
            foreach (var (space, modules) in OwnedOutside)
                if (Within(target, space)) return modules.Contains(module.Groups[1].Value);
            return target == "System" || FreeOutside.Any(space => Within(target, space));
        }

        if (source == target || target.StartsWith(source + ".", StringComparison.Ordinal) ||
            source.StartsWith(target + ".", StringComparison.Ordinal))
        {
            return true;
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Text", StringComparison.Ordinal))
        {
            return target.StartsWith("Massdex.SyncShark.Desktop.Text", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Host", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.ViewModels", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Views", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Services", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Presentation", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Text", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.ViewModels", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.Views", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Presentation", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.ViewModels", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Views", StringComparison.Ordinal);
        }

        return true;
    }

    private static string NamespaceOf(Type type)
    {
        return type.Namespace ?? string.Empty;
    }

    private static IEnumerable<Type> Dependencies(Type type)
    {
        var seen = new HashSet<Type>();
        void Add(Type? candidate)
        {
            if (candidate is null || !seen.Add(candidate))
            {
                return;
            }

            if (candidate.IsArray)
            {
                Add(candidate.GetElementType());
                return;
            }

            if (candidate.IsGenericType)
            {
                foreach (var argument in candidate.GetGenericArguments())
                {
                    Add(argument);
                }
            }

            if (candidate.IsByRef || candidate.IsPointer)
            {
                Add(candidate.GetElementType());
            }
        }

        Add(type.BaseType);
        foreach (var contract in type.GetInterfaces())
        {
            Add(contract);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                             BindingFlags.Instance | BindingFlags.Static |
                                             BindingFlags.DeclaredOnly))
        {
            Add(field.FieldType);
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic |
                                                    BindingFlags.Instance | BindingFlags.Static |
                                                    BindingFlags.DeclaredOnly))
        {
            Add(property.PropertyType);
        }

        foreach (var member in CompiledMethods.Of(type))
        {
            if (member is MethodInfo method) Add(method.ReturnType);
            foreach (var parameter in member.GetParameters()) Add(parameter.ParameterType);
            foreach (var dependency in MethodBodyDependencies(member)) Add(dependency);
        }

        return seen;
    }

    private static IEnumerable<Type> MethodBodyDependencies(MethodBase method)
    {
        foreach (var resolved in Members(method))
        {
            if (resolved is Type resolvedType)
            {
                yield return resolvedType;
            }
            else if (resolved.DeclaringType is { } declaring)
            {
                yield return declaring;
                if (resolved is FieldInfo field) yield return field.FieldType;
                if (resolved is MethodBase call)
                {
                    foreach (var parameter in call.GetParameters()) yield return parameter.ParameterType;
                    if (call is MethodInfo info)
                    {
                        yield return info.ReturnType;
                        foreach (var argument in info.GetGenericArguments()) yield return argument;
                    }
                }
            }
        }
    }

    // Every type, field and method that the code of one method names.
    private static IEnumerable<MemberInfo> Members(MethodBase method)
    {
        foreach (var (opCode, il, operandStart) in CompiledMethods.Instructions(method))
        {
            if ((opCode.OperandType is OperandType.InlineMethod or OperandType.InlineField or
                 OperandType.InlineType or OperandType.InlineTok) &&
                operandStart + 4 <= il.Length)
            {
                var token = BitConverter.ToInt32(il, operandStart);
                MemberInfo? resolved = null;
                try
                {
                    resolved = opCode.OperandType == OperandType.InlineType
                        ? method.Module.ResolveType(token, method.DeclaringType?.GetGenericArguments(),
                            method.IsGenericMethod ? method.GetGenericArguments() : null)
                        : method.Module.ResolveMember(token, method.DeclaringType?.GetGenericArguments(),
                            method.IsGenericMethod ? method.GetGenericArguments() : null);
                }
                catch (ArgumentException)
                {
                    // A malformed token is not an operation reference.
                }

                if (resolved is not null) yield return resolved;
            }
        }
    }
}
