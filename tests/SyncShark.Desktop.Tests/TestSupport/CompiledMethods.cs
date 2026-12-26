using System.Reflection;
using System.Reflection.Emit;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Reads the methods and instructions of a compiled type.</summary>
internal static class CompiledMethods
{
    private static readonly Dictionary<short, OpCode> OpCodeMap = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    /// <summary>Every method and constructor the type declares.</summary>
    internal static IEnumerable<MethodBase> Of(Type type)
    {
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                               BindingFlags.Instance | BindingFlags.Static |
                                               BindingFlags.DeclaredOnly))
        {
            yield return method;
        }

        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic |
                                                         BindingFlags.Instance | BindingFlags.Static |
                                                         BindingFlags.DeclaredOnly))
        {
            yield return constructor;
        }
    }

    /// <summary>The instructions of one method, each with the code bytes and the place of its operand.</summary>
    internal static IEnumerable<(OpCode Code, byte[] Il, int Operand)> Instructions(MethodBase method)
    {
        MethodBody? body;
        try
        {
            body = method.GetMethodBody();
        }
        catch (InvalidOperationException)
        {
            yield break;
        }

        var il = body?.GetILAsByteArray();
        if (il is null)
        {
            yield break;
        }

        var index = 0;
        while (index >= 0 && index < il.Length)
        {
            short code;
            if (il[index] == 0xFE)
            {
                if (index + 1 >= il.Length)
                {
                    yield break;
                }

                code = (short)(0xFE00 | il[index + 1]);
                index += 2;
            }
            else
            {
                code = il[index];
                index++;
            }

            if (!OpCodeMap.TryGetValue(code, out var opCode))
            {
                yield break;
            }

            var operandStart = index;
            yield return (opCode, il, operandStart);
            var step = OperandSize(opCode, il, operandStart);
            if (step < 0 || step > il.Length - index)
            {
                yield break;
            }

            index += step;
        }
    }

    private static int OperandSize(OpCode opCode, byte[] il, int operandStart)
    {
        return opCode.OperandType switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineField or
                OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok or
                OperandType.InlineString or OperandType.InlineSig or OperandType.ShortInlineR => 4,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch => SwitchSize(il, operandStart),
            _ => 0,
        };
    }

    private static int SwitchSize(byte[] il, int operandStart)
    {
        if (operandStart + 4 > il.Length)
        {
            return 4;
        }

        var count = BitConverter.ToInt32(il, operandStart);
        var remaining = il.Length - operandStart - 4;
        if (count < 0 || count > remaining / 4)
        {
            return 4;
        }

        return 4 + (4 * count);
    }
}
