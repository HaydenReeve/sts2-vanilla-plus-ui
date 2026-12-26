using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     One IL instruction of a method, with its operand looked up.
/// </summary>
/// <param name="Op">What the instruction does.</param>
/// <param name="Operand">
///     The method, field, type, string, or number it names. A jump holds the position of its target in
///     the method's list, and a <c>switch</c> holds an array of them.
/// </param>
public readonly record struct Instruction(OpCode Op, object? Operand)
{
    private static readonly Dictionary<short, OpCode> ops = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>
    ///     Returns the method that holds the code of <paramref name="method"/>, which for an <c>async</c>
    ///     method is the one that steps its state machine.
    /// </summary>
    public static MethodBase BodyOf(MethodBase method)
    {
        return method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is
            { } machine
            ? machine.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            : method;
    }

    /// <summary>
    ///     Reads the instructions of <paramref name="method"/>, or returns an empty list when it has no
    ///     IL. It never runs any of it.
    /// </summary>
    public static IReadOnlyList<Instruction> Read(MethodBase method)
    {
        return Read(method, out _);
    }

    /// <summary>
    ///     Reads the instructions of <paramref name="method"/>, and where each of its <c>finally</c>
    ///     blocks sits.
    /// </summary>
    internal static IReadOnlyList<Instruction> Read(MethodBase method, out IReadOnlyList<Finally> finallies)
    {
        finallies = [];
        MethodBody? body = method.GetMethodBody();
        if (body?.GetILAsByteArray() is not
            { } il)
            return [];

        Type[]? typeArguments = method.DeclaringType?.GetGenericArguments();
        Type[]? methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        List<Instruction> code = new();
        Dictionary<int, int> positions = new();
        int at = 0;

        while (at < il.Length)
        {
            positions[at] = code.Count;
            short value = il[at++];
            if (value == 0xFE)
                value = (short)((0xFE << 8) | il[at++]);

            OpCode op = ops[value];
            code.Add(new Instruction(op, ReadOperand(op)));
        }

        // Every jump holds an offset until all the positions are known.
        for (int i = 0; i < code.Count; i++)
        {
            code[i] = code[i].Op.OperandType switch
            {
                OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget => code[i] with
                {
                    Operand = positions[(int)code[i].Operand!],
                },
                OperandType.InlineSwitch => code[i] with
                {
                    Operand = ((int[])code[i].Operand!).Select(o => positions[o]).ToArray(),
                },
                _ => code[i],
            };
        }

        finallies = body
            .ExceptionHandlingClauses.Where(c => c.Flags == ExceptionHandlingClauseOptions.Finally)
            .Select(c => new Finally(
                    positions[c.TryOffset],
                    positions[c.TryOffset + c.TryLength],
                    positions[c.HandlerOffset]
                )
            )
            .ToList();
        return code;

        object? ReadOperand(OpCode op)
        {
            int start = at;

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    return null;

                case OperandType.ShortInlineI:
                    return (int)(sbyte)il[at++];

                case OperandType.ShortInlineVar:
                    return (int)il[at++];

                case OperandType.InlineVar:
                    at += 2;
                    return (int)BitConverter.ToUInt16(il, start);

                case OperandType.ShortInlineBrTarget:
                    at++;
                    return at + (sbyte)il[start];

                case OperandType.InlineBrTarget:
                    at += 4;
                    return at + BitConverter.ToInt32(il, start);

                case OperandType.InlineI:
                    at += 4;
                    return BitConverter.ToInt32(il, start);

                case OperandType.InlineI8:
                    at += 8;
                    return BitConverter.ToInt64(il, start);

                case OperandType.ShortInlineR:
                    at += 4;
                    return BitConverter.ToSingle(il, start);

                case OperandType.InlineR:
                    at += 8;
                    return BitConverter.ToDouble(il, start);

                case OperandType.InlineString:
                    at += 4;
                    return method.Module.ResolveString(BitConverter.ToInt32(il, start));

                case OperandType.InlineSwitch:
                    int count = BitConverter.ToInt32(il, start);
                    at += 4 + (count * 4);
                    int next = at;
                    return Enumerable
                        .Range(0, count)
                        .Select(i => next + BitConverter.ToInt32(il, start + 4 + (i * 4)))
                        .ToArray();

                case OperandType.InlineSig:
                    at += 4;
                    return null;

                default:
                    at += 4;
                    return method.Module.ResolveMember(BitConverter.ToInt32(il, start), typeArguments, methodArguments);
            }
        }
    }
}

/// <summary>
///     Where a <c>finally</c> block and the code it guards sit in a method's list of instructions.
/// </summary>
/// <param name="Start">The first instruction guarded.</param>
/// <param name="End">
///     The first instruction past the guarded ones.
/// </param>
/// <param name="Handler">The first instruction of the block.</param>
internal readonly record struct Finally(int Start, int End, int Handler);
