using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Works out what a method does from its IL, without running it. It follows every path through the
///     method and keeps the steps each one takes, so a choice that only picks a visual effect doesn't
///     matter, and one that changes a step makes the method unreadable.
/// </summary>
/// <remarks>
///     A value is a constant, whatever the call reader returned for it, or <see cref="Unknown"/>. An
///     <c>await</c> carries straight on, as it does when the task has finished. A path that throws
///     doesn't count.
/// </remarks>
public sealed class CodeTracer
{
    /// <summary>
    ///     How many instructions one trace may follow. The longest card in the game takes about a tenth of
    ///     this.
    /// </summary>
    private const int MAX_INSTRUCTIONS = 20_000;

    private static readonly object arguments = new();
    private static readonly object locals = new();

    private readonly ICallReader calls;
    private readonly Dictionary<MethodBase, bool> harmless = new();
    private bool checking;

    /// <summary>
    ///     Stands for every value the trace can't follow.
    /// </summary>
    public static object Unknown { get; } = new();

    /// <summary>
    ///     Creates a tracer that asks <paramref name="calls"/> what each call does.
    /// </summary>
    public CodeTracer(ICallReader calls)
    {
        this.calls = calls;
    }

    /// <summary>
    ///     Returns the steps <paramref name="method"/> takes, in order, or <see langword="null"/> when
    ///     they can't be read for certain. <paramref name="values"/> holds the object the method is called
    ///     on, if it has one, and then its arguments.
    /// </summary>
    public IReadOnlyList<object>? Trace(MethodBase method, IReadOnlyList<object?> values)
    {
        MethodBase body = Instruction.BodyOf(method);
        ImmutableDictionary<(object, object), object?> memory = ImmutableDictionary<(object, object), object?>.Empty;

        if (body == method)
        {
            for (int i = 0; i < values.Count; i++)
                memory = memory.SetItem((arguments, i), values[i]);
        }
        else
        {
            // The state machine holds the method's arguments in fields of the same names.
            Allocation machine = new(-1);
            memory = memory.SetItem((arguments, 0), machine).SetItem((machine, "<>1__state"), -1);
            string[] names = method.GetParameters().Select(p => p.Name!).ToArray();
            if (!method.IsStatic)
                names = ["<>4__this", .. names];

            for (int i = 0; i < values.Count; i++)
                memory = memory.SetItem((machine, names[i]), values[i]);
        }

        IReadOnlyList<Instruction> code = Instruction.Read(body, out IReadOnlyList<Finally> finallies);
        return new Search(this, code, finallies).Run(new Path { Memory = memory });
    }

    private Call? ReadCall(MethodBase method, IReadOnlyList<object?> values)
    {
        if ((SystemCalls.Read(method, values) ?? calls.Read(method, values)) is
            { } call)
            return call;

        return IsHarmless(method) ? new Call(Unknown) : null;
    }

    /// <summary>
    ///     Whether <paramref name="method"/> takes no steps, whatever it is given. It looks one call deep,
    ///     so a method whose own calls the reader doesn't know counts as harmful, and so does one that a
    ///     subclass can replace.
    /// </summary>
    private bool IsHarmless(MethodBase method)
    {
        if (checking
            || (method is
                {
                    IsVirtual: true, IsFinal: false,
                }
                && method.DeclaringType is not
                {
                    IsSealed: true,
                }))
            return false;

        if (!harmless.TryGetValue(method, out bool known))
        {
            object?[] values = Enumerable
                .Repeat(Unknown, method.GetParameters().Length + (method.IsStatic ? 0 : 1))
                .ToArray();
            if (method.IsConstructor)
                values[0] = new Allocation(-1);

            checking = true;

            try
            {
                harmless[method] = known = Trace(method, values) is
                {
                    Count: 0,
                };
            }
            finally
            {
                checking = false;
            }
        }

        return known;
    }

    /// <summary>
    ///     An object the method creates. One place in the code always stands for one object.
    /// </summary>
    // The position only tells two objects apart.
    // ReSharper disable once NotAccessedPositionalProperty.Local
    private sealed record Allocation(int Position);

    /// <summary>A reference to a variable or a field.</summary>
    private sealed record Address((object Holder, object Name) Place);

    /// <summary>
    ///     One way through the method, up to the next instruction.
    /// </summary>
    private sealed record Path
    {
        public int At { get; init; }

        /// <summary>
        ///     Where the path goes once the <c>finally</c> block it is in ends.
        /// </summary>
        public ImmutableList<int> Leaving { get; init; } = [];

        public ImmutableDictionary<(object, object), object?> Memory { get; init; }
            = ImmutableDictionary<(object, object), object?>.Empty;

        public ImmutableList<object?> Stack { get; init; } = [];
        public ImmutableList<object> Steps { get; init; } = [];

        public Path Push(object? value)
        {
            return this with { Stack = Stack.Add(value) };
        }

        public Path Pop(int count, out ImmutableList<object?> values)
        {
            values = Stack.GetRange(Stack.Count - count, count);
            return this with { Stack = Stack.RemoveRange(Stack.Count - count, count) };
        }

        public object? Load(object? holder, object name)
        {
            return holder is not null && Memory.TryGetValue((holder, name), out object? value) ? value : Unknown;
        }

        public Path Store((object, object) place, object? value)
        {
            return this with { Memory = Memory.SetItem(place, value) };
        }

        /// <summary>
        ///     Whether both paths go on the same way from here.
        /// </summary>
        public bool Matches(Path other)
        {
            return Stack.SequenceEqual(other.Stack)
                && Steps.SequenceEqual(other.Steps)
                && Leaving.SequenceEqual(other.Leaving)
                && Memory.Count == other.Memory.Count
                && Memory.All(m => other.Memory.TryGetValue(m.Key, out object? value) && Equals(m.Value, value));
        }
    }

    /// <summary>The search through one method's paths.</summary>
    private sealed class Search
    {
        private readonly IReadOnlyList<Instruction> code;
        private readonly IReadOnlyList<Finally> finallies;
        private readonly Stack<Path> open = new();

        /// <summary>
        ///     The paths that have reached each choice, so the search follows equal ones once.
        /// </summary>
        private readonly Dictionary<int, List<Path>> seen = new();

        private readonly CodeTracer tracer;

        public Search(CodeTracer tracer, IReadOnlyList<Instruction> code, IReadOnlyList<Finally> finallies)
        {
            this.tracer = tracer;
            this.code = code;
            this.finallies = finallies;
        }

        public IReadOnlyList<object>? Run(Path start)
        {
            ImmutableList<object>? steps = null;
            open.Push(start);

            for (int count = 0; open.TryPop(out Path? path); count++)
            {
                if (count == MAX_INSTRUCTIONS || path.At >= code.Count)
                    return null;

                if (code[path.At].Op == OpCodes.Ret)
                {
                    if (steps is not null && !steps.SequenceEqual(path.Steps))
                        return null;

                    steps = path.Steps;
                }
                else if (!Follow(path))
                    return null;
            }

            return steps;
        }

        /// <summary>
        ///     Follows one instruction, and returns whether it can be read.
        /// </summary>
        private bool Follow(Path path)
        {
            (OpCode op, object? operand) = code[path.At];
            Path next = path with { At = path.At + 1 };
            string[] name = op.Name!.Split('.');

            switch (name[0])
            {
                case "ldarg":
                    open.Push(next.Push(path.Load(arguments, Index(name, operand))));
                    return true;

                case "ldloc":
                    open.Push(next.Push(path.Load(locals, Index(name, operand))));
                    return true;

                case "ldarga":
                    open.Push(next.Push(new Address((arguments, operand!))));
                    return true;

                case "ldloca":
                    open.Push(next.Push(new Address((locals, operand!))));
                    return true;

                case "starg":
                    open.Push(
                        next.Pop(1, out ImmutableList<object?> argument).Store((arguments, operand!), argument[0])
                    );
                    return true;

                case "stloc":
                    next = next.Pop(1, out ImmutableList<object?> local);
                    open.Push(next.Store((locals, Index(name, operand)), local[0]));
                    return true;

                case "ldc" when operand is not null || name[1] == "i4":
                    open.Push(next.Push(operand ?? (name[2] == "m1" ? -1 : int.Parse(name[2]))));
                    return true;

                case "ldstr":
                    open.Push(next.Push(operand));
                    return true;

                case "ldnull":
                    open.Push(next.Push(null));
                    return true;

                case "dup":
                    open.Push(next.Push(path.Stack[^1]));
                    return true;

                case "ldfld" or "ldflda":
                    next = next.Pop(1, out ImmutableList<object?> holder);
                    string field = ((FieldInfo)operand!).Name;
                    open.Push(
                        next.Push(
                            name[0] == "ldfld" || holder[0] is null
                                ? path.Load(holder[0], field)
                                : new Address((holder[0]!, field))
                        )
                    );
                    return true;

                case "stfld":
                    next = next.Pop(2, out ImmutableList<object?> stored);
                    if (stored[0] is not (Allocation or Address))
                        return false;

                    open.Push(next.Store((stored[0]!, ((FieldInfo)operand!).Name), stored[1]));
                    return true;

                case "ldsfld":
                    open.Push(next.Push(Constant((FieldInfo)operand!)));
                    return true;

                case "stsfld":
                    // The compiler keeps each lambda in a field of its own.
                    open.Push(next.Pop(1, out _));
                    return IsGenerated(((FieldInfo)operand!).DeclaringType);

                case "initobj":
                    next = next.Pop(1, out ImmutableList<object?> cleared);
                    open.Push(cleared[0] is Address blank ? next.Store(blank.Place, Unknown) : next);
                    return cleared[0] is Address;

                case "ldobj" or "ldind":
                    next = next.Pop(1, out ImmutableList<object?> source);
                    open.Push(next.Push(Value(path, source[0])));
                    return true;

                case "stobj" or "stind" or "cpobj" or "cpblk" or "initblk" or "calli" or "jmp":
                    return false;

                case "stelem":
                    open.Push(next.Pop(3, out ImmutableList<object?> element));
                    return element[0] is Allocation;

                case "newarr":
                    open.Push(next.Pop(1, out _).Push(new Allocation(path.At)));
                    return true;

                case "castclass" or "isinst" or "box" or "unbox" or "conv" or "constrained" or "volatile" or "readonly"
                    or "tail" or "nop":
                    // A failed cast gives null, which the trace doesn't follow.
                    open.Push(name[0] == "isinst" ? next.Pop(1, out _).Push(Unknown) : next);
                    return true;

                case "add" or "sub":
                    next = next.Pop(2, out ImmutableList<object?> terms);
                    open.Push(
                        next.Push(
                            terms is [int left, int right] ? name[0] == "add" ? left + right : left - right : Unknown
                        )
                    );
                    return true;

                case "ceq" or "cgt" or "clt":
                    next = next.Pop(2, out ImmutableList<object?> compared);
                    open.Push(
                        next.Push(
                            Test(name[0], compared, op.Name.Contains(".un")) switch
                            {
                                true => 1,
                                false => 0,
                                null => Unknown,
                            }
                        )
                    );
                    return true;

                case "br":
                    open.Push(path with { At = (int)operand! });
                    return true;

                case "brtrue" or "brfalse" or "beq" or "bne" or "bge" or "bgt" or "ble" or "blt":
                    next = next.Pop(
                        op.StackBehaviourPop == StackBehaviour.Popi ? 1 : 2,
                        out ImmutableList<object?> sides
                    );
                    Choose(path, next, Test(name[0], sides, op.Name.Contains(".un")), (int)operand!);
                    return true;

                case "switch":
                    next = next.Pop(1, out ImmutableList<object?> choice);
                    int[] targets = (int[])operand!;

                    if (choice[0] is int picked)
                        open.Push(picked >= 0 && picked < targets.Length ? next with { At = targets[picked] } : next);
                    else if (IsNew(path))
                    {
                        open.Push(next);
                        foreach (int target in targets.Distinct())
                            open.Push(next with { At = target });
                    }

                    return true;

                case "leave":
                    Leave(path, (int)operand!);
                    return true;

                case "endfinally":
                    open.Push(path with { At = path.Leaving[0], Leaving = path.Leaving.RemoveAt(0) });
                    return true;

                case "throw" or "rethrow":
                    return true;

                case "ldftn" or "ldvirtftn":
                    // The code may run at any time from here on, so it must not do anything to the fight.
                    if (!tracer.IsHarmless((MethodBase)operand!))
                        return false;

                    open.Push(next.Pop(name[0] == "ldftn" ? 0 : 1, out _).Push(Unknown));
                    return true;

                case "call" or "callvirt" or "newobj":
                    return FollowCall(path, next, (MethodBase)operand!, name[0] == "newobj");

                default:
                    next = next.Pop(PopCount(op), out _);
                    open.Push(op.StackBehaviourPush == StackBehaviour.Push0 ? next : next.Push(Unknown));
                    return true;
            }
        }

        private bool FollowCall(Path path, Path next, MethodBase method, bool creates)
        {
            ParameterInfo[] parameters = method.GetParameters();
            int extra = method.IsStatic || creates ? 0 : 1;
            next = next.Pop(parameters.Length + extra, out ImmutableList<object?> raw);
            object?[] values = raw.Select(v => Value(path, v)).ToArray();

            if (tracer.ReadCall(method, values) is not
                { } call)
                return false;

            if (creates && call.Result == Unknown)
                call = new Call(new Allocation(path.At));

            if (call.Step is not null)
                next = next with { Steps = next.Steps.Add(call.Step) };

            for (int i = 0; i < raw.Count; i++)
            {
                if (raw[i] is not Address address)
                    continue;

                // A getter leaves the value it is called on alone, and any other call through a reference may not.
                if (i >= extra || method.IsConstructor)
                    next = next.Store(address.Place, method.IsConstructor && i < extra ? call.Result : Unknown);
                else if (!method.IsSpecialName && !SystemCalls.IsAwait(method))
                    next = next.Store(address.Place, Unknown);
            }

            open.Push(
                creates
                || (method is MethodInfo
                    {
                        ReturnType: var type,
                    }
                    && type != typeof(void))
                    ? next.Push(call.Result)
                    : next
            );
            return true;
        }

        /// <summary>
        ///     Goes both ways from a choice the trace can't make.
        /// </summary>
        private void Choose(Path path, Path next, bool? jumps, int target)
        {
            if (jumps is null && !IsNew(path))
                return;

            if (jumps != true)
                open.Push(next);

            if (jumps != false)
                open.Push(next with { At = target });
        }

        private bool IsNew(Path path)
        {
            if (!seen.TryGetValue(path.At, out List<Path>? paths))
                seen[path.At] = paths = new List<Path>();

            if (paths.Any(path.Matches))
                return false;

            paths.Add(path);
            return true;
        }

        /// <summary>
        ///     Runs each <c>finally</c> block between the path and <paramref name="target"/>, innermost first.
        /// </summary>
        private void Leave(Path path, int target)
        {
            ImmutableList<int> route =
            [
                .. finallies.Where(f => Guards(f, path.At) && !Guards(f, target)).Select(f => f.Handler), target,
                .. path.Leaving,
            ];
            open.Push(path with { At = route[0], Leaving = route.RemoveAt(0), Stack = [] });

            return;

            static bool Guards(Finally block, int at)
            {
                return at >= block.Start && at < block.End;
            }
        }

        private static object? Value(Path path, object? value)
        {
            return value is Address address ? path.Load(address.Place.Holder, address.Place.Name) : value;
        }

        /// <summary>
        ///     Whether a jump is taken or a comparison holds, or <see langword="null"/> when the values don't
        ///     say.
        /// </summary>
        private static bool? Test(string test, IReadOnlyList<object?> sides, bool unsigned)
        {
            if (sides is [var value] && value is not int && value != Unknown)
                return value is null == (test == "brfalse");

            if (sides[0] is not int first || sides[^1] is not int second)
                return null;

            long left = unsigned ? (uint)first : first;
            long right = unsigned ? (uint)second : second;
            return test switch
            {
                "brtrue" => left != 0,
                "brfalse" => left == 0,
                "beq" or "ceq" => left == right,
                "bne" => left != right,
                "bge" => left >= right,
                "bgt" or "cgt" => left > right,
                "ble" => left <= right,
                _ => left < right,
            };
        }

        private static object? Constant(FieldInfo field)
        {
            return field.DeclaringType == typeof(decimal) && field.IsInitOnly ? field.GetValue(null) : Unknown;
        }

        private static bool IsGenerated(Type? type)
        {
            return type?.Name.StartsWith('<') == true;
        }

        private static int Index(string[] name, object? operand)
        {
            return operand as int? ?? int.Parse(name[1]);
        }

        private static int PopCount(OpCode op)
        {
            return op.StackBehaviourPop switch
            {
                StackBehaviour.Pop0 => 0,
                StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
                StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8
                    or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8
                    or StackBehaviour.Popref_popi_popref or StackBehaviour.Popref_popi_pop1 => 3,
                _ => 2,
            };
        }
    }
}
