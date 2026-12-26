using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Threading;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Works out what a method would do from its IL, without running it. It reads the game's live
///     objects and never writes to them, and it follows both ways from a choice it can't make, so one
///     that only picks a visual effect doesn't matter, and one that changes a step makes the method
///     unreadable.
/// </summary>
/// <remarks>
///     A value is a live object, a number, a <see cref="Stub"/>, whatever the call reader returned for
///     it, or <see cref="Unknown"/>. An <c>await</c> carries straight on, as it does when the task has
///     finished. A path that throws doesn't count.
/// </remarks>
/// <param name="reader">Knows the game.</param>
/// <param name="reads">
///     Notes everything the traces read of the live objects, if anyone wants to know.
/// </param>
public sealed class CodeTracer(ICallReader reader, Reads? reads = null)
{
    /// <summary>
    ///     How many instructions one trace may follow, and how deep its calls may go. The longest card in
    ///     the game takes about a tenth of either.
    /// </summary>
    private const int MAX_INSTRUCTIONS = 10_000;

    private const int MAX_DEPTH = 24;

    /// <summary>
    ///     How many different ways a search may come to a choice it can't make. The game's own code needs
    ///     up to eight. A loop over a number of things that nobody knows needs one more for each pass, and
    ///     never ends.
    /// </summary>
    private const int MAX_WAYS = 16;

    private static readonly ConcurrentDictionary<MethodBase, Body> bodies = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyList<FieldInfo>> fieldsOf = new();
    private static readonly ConcurrentDictionary<(MethodBase, Type), MethodBase> overrides = new();

    private readonly ICallReader calls = reader;
    private readonly Dictionary<MethodBase, bool> harmless = new();

    /// <summary>
    ///     The field that each of .NET's own live objects was read from, such as a list, where the code
    ///     can keep a write to the field aside.
    /// </summary>
    private readonly Dictionary<object, (object, object)> keepers = new(ReferenceEqualityComparer.Instance);

    private readonly Reads? noted = reads;

    private int spent;

    /// <summary>
    ///     Stands for every value the trace can't follow.
    /// </summary>
    public static object Unknown { get; } = new();

    /// <summary>
    ///     Stands for every object that has a field, where a trace has lost track of what the field holds.
    /// </summary>
    public static Stub Anything { get; } = new(null);

    /// <summary>
    ///     Returns what <paramref name="method"/> does after <paramref name="before"/>, or
    ///     <see langword="null"/> when that can't be read for certain. <paramref name="values"/> holds the
    ///     object the method is called on, if it has one, and then its arguments, with a
    ///     <see cref="Variable"/> for each one passed by reference.
    /// </summary>
    public Trace? Trace(MethodBase method, IReadOnlyList<object?> values, Trace? before = null)
    {
        spent = 0;
        before ??= Code.Trace.Empty;
        return Follow(method, values, new Path { Memory = before.Memory, Steps = before.Steps }, 0);
    }

    /// <summary>
    ///     Whether more than the code of <paramref name="method"/> runs when it is called with
    ///     <paramref name="values"/> after <paramref name="before"/>.
    /// </summary>
    public bool IsChanged(MethodBase method, IReadOnlyList<object?> values, Trace before)
    {
        spent = 0;
        return calls.IsChanged(
            method,
            values,
            new Point(this, new Path { Memory = before.Memory, Steps = before.Steps }, 0)
        );
    }

    private Trace? Follow(MethodBase method, IReadOnlyList<object?> values, Path from, int depth)
    {
        // A reader can follow more code to say whether a call is changed, and that code can make the same call.
        if (depth >= MAX_DEPTH)
            return null;

        foreach (Variable variable in values.OfType<Variable>())
            from = from.Store((variable, nameof(Variable)), variable.Initial);

        object?[] passed = values
            .Select(v => v is Variable variable ? new Address((variable, nameof(Variable))) : v)
            .ToArray();
        if (calls.IsChanged(method, values, new Point(this, from, depth))
            || Run(method, passed, from, depth) is not
            {
                Count: > 0,
            } ends
            || ends.Any(e => !e.Steps.SequenceEqual(ends[0].Steps)))
            return null;

        return ends
            .Select(e => new Trace(e.Steps, e.Stack[0], Kept(e.Memory)))
            .Aggregate((one, other) => one.Or(other));
    }

    /// <summary>
    ///     Returns what lasts once the methods have returned, which leaves out the objects they made but
    ///     for those they hand back in a <see cref="Variable"/>.
    /// </summary>
    private static ImmutableDictionary<(object, object), object?> Kept(
        ImmutableDictionary<(object Holder, object Name), object?> memory
    )
    {
        HashSet<object?> handed = memory.Where(m => m.Key.Holder is Variable).Select(m => m.Value).ToHashSet();
        return memory
            .RemoveRange(memory.Keys.Where(k => k.Holder is Allocation or Cursor && !handed.Contains(k.Holder)))
            .SetItems(
                memory
                    .Where(m => m.Key.Holder is not (Allocation or Cursor or Variable)
                        && m.Value is Allocation or Cursor
                    )
                    .Select(m => KeyValuePair.Create(m.Key, (object?)Unknown))
            );
    }

    /// <summary>
    ///     Returns each way through <paramref name="method"/>, with what it returns on the stack, or
    ///     <see langword="null"/> when some of it can't be read.
    /// </summary>
    private IReadOnlyList<Path>? Run(MethodBase method, IReadOnlyList<object?> values, Path from, int depth)
    {
        // A method made at run time belongs to no class, and .NET won't show its code.
        return depth < MAX_DEPTH
            && method.DeclaringType is not null
            && bodies.GetOrAdd(method, Body.Read) is
            {
                Code.Count: > 0,
            } body
                ? new Search(this, body, depth).Run(values, from)
                : null;
    }

    /// <summary>
    ///     Whether <paramref name="lambda"/> takes no steps and writes nothing, whatever it is given. The
    ///     code it is passed to may run it at any time.
    /// </summary>
    private bool IsHarmless(Lambda lambda, int depth)
    {
        if (!harmless.TryGetValue(lambda.Method, out bool known))
        {
            int count = lambda.Method.GetParameters().Length + (lambda.Method.IsStatic ? 0 : 1);
            Trace? trace = Follow(lambda.Method, Enumerable.Repeat(Unknown, count).ToArray(), new Path(), depth);
            harmless[lambda.Method] = known = trace is
            {
                Steps.Count: 0, Memory.Count: 0,
            };
        }

        return known;
    }

    /// <summary>
    ///     Returns the method that a call on an object of <paramref name="type"/> reaches.
    /// </summary>
    private static MethodBase Resolve(MethodBase method, Type type)
    {
        return overrides.GetOrAdd(
            (method, type),
            static key =>
            {
                (MethodBase called, Type owner) = key;
                Type declaring = called.DeclaringType!;
                if (called is not MethodInfo
                    {
                        IsVirtual: true, IsGenericMethod: false,
                    } info
                    || !declaring.IsAssignableFrom(owner))
                    return called;

                if (declaring.IsInterface)
                {
                    if (owner.IsArray)
                        return called;

                    InterfaceMapping map = owner.GetInterfaceMap(declaring);
                    return map.TargetMethods[Array.IndexOf(map.InterfaceMethods, info)];
                }

                const BindingFlags DECLARED = BindingFlags.Instance
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.DeclaredOnly;
                MethodInfo root = info.GetBaseDefinition();

                for (Type? at = owner; at is not null; at = at.BaseType)
                {
                    if (at.GetMethods(DECLARED).FirstOrDefault(m => m.IsVirtual && m.GetBaseDefinition() == root) is
                        { } found)
                        return found;
                }

                return called;
            }
        );
    }

    /// <summary>
    ///     A method's IL, or that of the state machine the compiler moved it into.
    /// </summary>
    private sealed record Body
    (
        MethodBase Method,
        Type? Machine,
        IReadOnlyList<Instruction> Code,
        IReadOnlyList<string[]> Names,
        IReadOnlyList<Finally> Finallies
    )
    {
        /// <summary>
        ///     The names of the arguments and local variables that a call can have in memory.
        /// </summary>
        public IReadOnlyList<object> Variables { get; } = VariablesOf(Method, Code, Names);

        private static IReadOnlyList<object> VariablesOf(
            MethodBase method,
            IReadOnlyList<Instruction> code,
            IReadOnlyList<string[]> names
        )
        {
            IEnumerable<int> arguments = Enumerable.Range(0, method.GetParameters().Length + 1);
            // Locals sit below zero, where no argument does.
            IEnumerable<int> locals = code
                .Zip(names)
                .Where(i => i.Second[0] is "stloc" or "ldloca")
                .Select(i => ~Search.Index(i.Second, i.First.Operand));
            return arguments.Concat(locals).Distinct().Cast<object>().ToList();
        }

        public static Body Read(MethodBase method)
        {
            MethodBase moved = Instruction.BodyOf(method);

            // The state machine of a generic method takes the method's own type arguments after its class's.
            if (moved.DeclaringType is
                {
                    ContainsGenericParameters: true,
                } machine)
            {
                Type[] types = [.. method.DeclaringType!.GetGenericArguments(), .. method.GetGenericArguments()];
                moved = MethodBase.GetMethodFromHandle(moved.MethodHandle, machine.MakeGenericType(types).TypeHandle)!;
            }

            IReadOnlyList<Instruction> code = Instruction.Read(moved, out IReadOnlyList<Finally> finallies);
            return new Body(
                method,
                moved == method ? null : moved.DeclaringType,
                code,
                code.Select(i => i.Op.Name!.Split('.')).ToList(),
                finallies
            );
        }
    }

    /// <summary>A reference to a variable or a field.</summary>
    private sealed record Address((object Holder, object Name) Place);

    /// <summary>
    ///     One way through the code, up to the next instruction.
    /// </summary>
    private sealed record Path
    {
        public int At { get; init; }

        /// <summary>
        ///     Where the path goes once the <c>finally</c> block it is in ends.
        /// </summary>
        public ImmutableList<int> Leaving { get; init; } = [];

        public ImmutableDictionary<(object Holder, object Name), object?> Memory { get; init; }
            = Code.Trace.Empty.Memory;

        /// <summary>
        ///     What an <c>async</c> method has set as its result.
        /// </summary>
        public object? Result { get; init; }

        public ImmutableArray<object?> Stack { get; init; } = [];
        public ImmutableList<object> Steps { get; init; } = [];

        /// <summary>
        ///     Returns the path at the next instruction, with <paramref name="value"/> on the stack in place
        ///     of its top <paramref name="count"/> values. It copies the path once, because a trace takes
        ///     this step thousands of times.
        /// </summary>
        public Path Swap(int count, object? value)
        {
            object?[] stack = new object?[Stack.Length - count + 1];
            Stack.CopyTo(0, stack, 0, Stack.Length - count);
            stack[^1] = value;
            return this with { At = At + 1, Stack = ImmutableCollectionsMarshal.AsImmutableArray(stack) };
        }

        public Path Push(object? value)
        {
            return this with { Stack = Stack.Add(value) };
        }

        public Path Pop(int count, out ImmutableArray<object?> values)
        {
            values = Stack[^count..];
            return this with { Stack = Stack[..^count] };
        }

        public Path Store((object, object) place, object? value)
        {
            return this with { Memory = Memory.SetItem(place, value) };
        }

        /// <summary>
        ///     Returns this path with <paramref name="now"/> everywhere <paramref name="was"/> is kept.
        /// </summary>
        public Path Replace(object was, object? now)
        {
            return this with
            {
                Stack = [.. Stack.Select(v => ReferenceEquals(v, was) ? now : v)],
                Memory = Memory.SetItems(
                    Memory.Where(m => ReferenceEquals(m.Value, was)).Select(m => KeyValuePair.Create(m.Key, now))
                ),
            };
        }

        /// <summary>
        ///     Returns a number that is the same for any two paths that <see cref="Matches"/>. It counts the
        ///     plain values alone, such as how far a loop has come, which is what tells most paths apart.
        /// </summary>
        public int Outline()
        {
            int outline = HashCode.Combine(Stack.Length, Steps.Count, Memory.Count);

            foreach (((object _, object name), object? value) in Memory)
            {
                if (value is ValueType and IConvertible)
                    outline += HashCode.Combine(name, value);
            }

            return outline;
        }

        /// <summary>
        ///     Whether both paths go on the same way from here.
        /// </summary>
        public bool Matches(Path other)
        {
            return Equals(Result, other.Result)
                && Stack.SequenceEqual(other.Stack)
                && Steps.SequenceEqual(other.Steps)
                && Leaving.SequenceEqual(other.Leaving)
                && Memory.Count == other.Memory.Count
                && Memory.All(m => other.Memory.TryGetValue(m.Key, out object? value) && Equals(m.Value, value));
        }
    }

    /// <summary>Where a call reader is asked from.</summary>
    private sealed class Point(CodeTracer tracer, Path path, int depth) : ITracePoint
    {
        public ImmutableDictionary<(object Holder, object Name), object?> Memory => path.Memory;
        public ImmutableList<object> Steps => path.Steps;

        public object? Look(object holder, object name, Func<object?> read)
        {
            return tracer.noted is null ? read() : tracer.noted.Note(holder, name, read);
        }

        public object?[] LookAll(Func<IEnumerable<object?>> read)
        {
            return tracer.noted is null ? read().ToArray() : tracer.noted.NoteAll(read);
        }

        public Trace? Follow(MethodBase method, IReadOnlyList<object?> values, Trace? after = null)
        {
            Path from = after is null ? path : new Path { Memory = after.Memory, Steps = after.Steps };
            int spent = tracer.spent;
            Trace? trace = tracer.Follow(method, values, from, depth + 1);
            // A side question that goes nowhere mustn't use up what the trace has left.
            tracer.spent = spent;
            return trace;
        }

        /// <summary>
        ///     Reads <paramref name="field"/> of <paramref name="holder"/>, which is its class for a static
        ///     one.
        /// </summary>
        public object? Look(object holder, FieldInfo field)
        {
            return Look(
                holder,
                field,
                () => SystemCalls.Plain(field.IsStatic ? StaticFields.Read(field) : field.GetValue(holder))
            );
        }
    }

    /// <summary>
    ///     The search through the paths of one call.
    /// </summary>
    private sealed class Search(CodeTracer tracer, Body body, int depth)
    {
        private readonly Frame frame = new(depth);
        private readonly Allocation machine = new(body.Machine, body.Method, -1, depth);
        private readonly Stack<Path> open = new();

        /// <summary>
        ///     The paths that have reached each choice, so the search follows equal ones once.
        /// </summary>
        private readonly Dictionary<(int At, int Outline), List<Path>> seen = new();

        /// <summary>
        ///     How many different paths have reached each choice.
        /// </summary>
        private readonly Dictionary<int, int> ways = new();

        public IReadOnlyList<Path>? Run(IReadOnlyList<object?> values, Path from)
        {
            List<Path> ends = new();
            open.Push(Enter(values, from));

            while (open.TryPop(out Path? path))
            {
                if (tracer.spent++ >= MAX_INSTRUCTIONS || path.At >= body.Code.Count)
                    return null;

                if (body.Code[path.At].Op != OpCodes.Ret)
                {
                    if (!Follow(path))
                        return null;

                    continue;
                }

                object? result = body.Machine is null ? path.Stack.LastOrDefault() : path.Result;
                Path end = new()
                {
                    Memory = path.Memory.RemoveRange(
                        body
                            .Variables.Select(v => ((object)frame, v))
                            .Concat(body.Machine is null ? [] : PlacesOf(path, machine))
                    ),
                    Stack = [result],
                    Steps = path.Steps,
                };
                if (!ends.Any(end.Matches))
                    ends.Add(end);
            }

            return ends;
        }

        /// <summary>
        ///     Returns the path at the start of the method, with <paramref name="values"/> as its arguments.
        /// </summary>
        private Path Enter(IReadOnlyList<object?> values, Path from)
        {
            Path start = new() { Memory = from.Memory, Steps = from.Steps };
            if (body.Machine is null)
                return start with { Memory = start.Memory.SetItems(values.Select((v, i) => Item((frame, i), v))) };

            // The state machine holds the method's arguments in fields of the same names.
            IEnumerable<string> names = body.Method.GetParameters().Select(p => p.Name!);
            if (!body.Method.IsStatic)
                names = names.Prepend("<>4__this");

            return start with
            {
                Memory = start
                    .Memory.SetItem((frame, 0), machine)
                    .SetItem((machine, Field("<>1__state")!), -1)
                    .SetItems(
                        names
                            .Zip(values)
                            .Where(n => Field(n.First) is not null)
                            .Select(n => Item((machine, Field(n.First)!), n.Second))
                    ),
            };

            FieldInfo? Field(string name)
            {
                return body.Machine.GetField(
                    name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                );
            }

            static KeyValuePair<(object, object), object?> Item((object, object) place, object? value)
            {
                return KeyValuePair.Create(place, value);
            }
        }

        /// <summary>
        ///     Follows one instruction, and returns whether it can be read.
        /// </summary>
        private bool Follow(Path path)
        {
            (OpCode op, object? operand) = body.Code[path.At];
            string[] name = body.Names[path.At];
            ImmutableArray<object?> stack = path.Stack;

            switch (name[0])
            {
                case "ldarg":
                    open.Push(path.Swap(0, Load(path, frame, Index(name, operand))));
                    return true;

                // Locals sit below zero, where no argument does.
                case "ldloc":
                    open.Push(path.Swap(0, Load(path, frame, ~Index(name, operand))));
                    return true;

                case "ldarga":
                    open.Push(path.Swap(0, new Address((frame, operand!))));
                    return true;

                case "ldloca":
                    open.Push(path.Swap(0, new Address((frame, ~(int)operand!))));
                    return true;

                case "ldc" when operand is not null || name[1] == "i4":
                    open.Push(path.Swap(0, operand ?? (name[2] == "m1" ? -1 : int.Parse(name[2]))));
                    return true;

                case "ldstr" or "ldftn":
                    open.Push(path.Swap(0, operand));
                    return true;

                case "ldtoken":
                    open.Push(path.Swap(0, operand as Type ?? Unknown));
                    return true;

                case "ldnull":
                    open.Push(path.Swap(0, null));
                    return true;

                case "dup":
                    open.Push(path.Swap(0, stack[^1]));
                    return true;

                case "ldfld" or "ldflda":
                    object? holder = Value(path, stack[^1]);

                    // Reading a field of nothing throws.
                    if (holder is not null)
                    {
                        open.Push(
                            path.Swap(
                                1,
                                name[0] == "ldfld" || holder == Unknown
                                    ? Load(path, holder, operand!)
                                    : new Address((holder, operand!))
                            )
                        );
                    }

                    return true;

                case "ldsfld":
                    FieldInfo field = (FieldInfo)operand!;
                    // The compiler keeps each lambda it has made in a field, and makes it again when that is empty.
                    open.Push(
                        path.Swap(
                            0,
                            !IsGenerated(field.DeclaringType!) ? Load(path, field.DeclaringType!, field) :
                            field.Name == "<>9" ? new Stub(field.DeclaringType) : null
                        )
                    );
                    return true;

                case "ldsflda":
                    open.Push(path.Swap(0, new Address((((FieldInfo)operand!).DeclaringType!, operand))));
                    return true;

                case "ldobj" or "ldind":
                    open.Push(path.Swap(1, Value(path, stack[^1])));
                    return true;

                case "ldlen":
                    open.Push(path.Swap(1, stack[^1] is Array whole ? whole.Length : Unknown));
                    return true;

                case "ldelem":
                    if (stack[^2] is not Array items || stack[^1] is not int place)
                        open.Push(path.Swap(2, Unknown));
                    // Reading past the end throws.
                    else if (place >= 0 && place < items.Length)
                        open.Push(path.Swap(2, ItemAt(path, items, place)));

                    return true;

                case "isinst":
                    open.Push(path.Swap(1, Cast(stack[^1], (Type)operand!)));
                    return true;

                case "neg" or "not":
                    open.Push(
                        path.Swap(1, stack[^1] is not int number ? Unknown : name[0] == "neg" ? -number : ~number)
                    );
                    return true;

                case "add" or "sub" or "mul" or "div" or "rem" or "and" or "or" or "xor":
                    if (stack[^2] is not int left || stack[^1] is not int right)
                        open.Push(path.Swap(2, Unknown));
                    else if (right != 0 || name[0] is not ("div" or "rem"))
                        open.Push(path.Swap(2, Compute(name[0], left, right)));

                    return true;

                case "ceq" or "cgt" or "clt":
                    open.Push(
                        path.Swap(
                            2,
                            Test(name[0], stack[^2..], op.Name!.Contains(".un")) switch
                            {
                                true => 1,
                                false => 0,
                                null => Unknown,
                            }
                        )
                    );
                    return true;

                case "ldvirtftn":
                    open.Push(
                        path.Swap(
                            1,
                            TypeOf(stack[^1]) is
                                { } known
                                ? Resolve((MethodBase)operand!, known)
                                : Unknown
                        )
                    );
                    return true;

                case "br":
                    open.Push(path with { At = (int)operand! });
                    return true;

                case "leave":
                    Leave(path, (int)operand!);
                    return true;

                case "endfinally":
                    open.Push(path with { At = path.Leaving[0], Leaving = path.Leaving.RemoveAt(0) });
                    return true;

                case "throw" or "rethrow":
                    return true;

                case "cpobj" or "cpblk" or "initblk" or "calli" or "jmp":
                    return false;
            }

            Path next = path with { At = path.At + 1 };

            switch (name[0])
            {
                case "starg":
                    next = next.Pop(1, out ImmutableArray<object?> argument);
                    open.Push(next.Store((frame, operand!), argument[0]));
                    return true;

                case "stloc":
                    next = next.Pop(1, out ImmutableArray<object?> local);
                    open.Push(next.Store((frame, ~Index(name, operand)), local[0]));
                    return true;

                case "stfld":
                    next = next.Pop(2, out ImmutableArray<object?> stored);
                    if (stored[0] is null)
                        return true;

                    open.Push(
                        stored[0] is Address part
                            ? Rewrite(next, part, (FieldInfo)operand!, stored[1], path.At)
                            : next.Store((stored[0]!, operand!), stored[1])
                    );
                    return stored[0] is Address or Stub
                        || (stored[0] != Unknown && tracer.calls.CanWrite((FieldInfo)operand!));

                case "stsfld":
                    FieldInfo target = (FieldInfo)operand!;
                    next = next.Pop(1, out ImmutableArray<object?> kept);
                    bool generated = IsGenerated(target.DeclaringType!);
                    open.Push(generated ? next : next.Store((target.DeclaringType!, target), kept[0]));
                    return generated || tracer.calls.CanWrite(target);

                case "initobj":
                    next = next.Pop(1, out ImmutableArray<object?> cleared);
                    bool empty = operand is Type
                    {
                        IsValueType: false,
                    } or Type
                    {
                        IsGenericType: true, Name: "Nullable`1",
                    };
                    open.Push(cleared[0] is Address blank ? next.Store(blank.Place, empty ? null : Unknown) : next);
                    // A constructor clears the struct it is about to fill in.
                    return cleared[0] is Address or Allocation;

                case "stobj" or "stind":
                    next = next.Pop(2, out ImmutableArray<object?> written);
                    open.Push(written[0] is Address there ? next.Store(there.Place, written[1]) : next);
                    return written[0] is Address
                    {
                        Place.Holder: Stub or Variable,
                    };

                case "stelem":
                    open.Push(next.Pop(3, out ImmutableArray<object?> element));
                    return element[0] is Allocation;

                case "newarr":
                    open.Push(next.Pop(1, out _).Push(new Allocation(null, body.Method, path.At, depth)));
                    return true;

                case "conv":
                    open.Push(path.Stack[^1] is int && name[1] != "i4" ? next.Pop(1, out _).Push(Unknown) : next);
                    return true;

                case "castclass" or "box" or "unbox" or "constrained" or "volatile" or "readonly" or "tail" or "nop":
                    open.Push(next);
                    return true;

                case "brtrue" or "brfalse" or "beq" or "bne" or "bge" or "bgt" or "ble" or "blt":
                    next = next.Pop(
                        op.StackBehaviourPop == StackBehaviour.Popi ? 1 : 2,
                        out ImmutableArray<object?> sides
                    );
                    Choose(path, next, Test(name[0], sides, op.Name!.Contains(".un")), (int)operand!);
                    return true;

                case "switch":
                    next = next.Pop(1, out ImmutableArray<object?> choice);
                    int[] targets = (int[])operand!;

                    if (choice[0] is int picked)
                        open.Push(picked >= 0 && picked < targets.Length ? next with { At = targets[picked] } : next);
                    else if (IsNew(path))
                    {
                        open.Push(next);
                        foreach (int way in targets.Distinct())
                            open.Push(next with { At = way });
                    }

                    return true;

                case "call" or "callvirt" or "newobj":
                    return FollowCall(path, next, (MethodBase)operand!, name[0]);

                default:
                    next = next.Pop(PopCount(op), out _);
                    open.Push(op.StackBehaviourPush == StackBehaviour.Push0 ? next : next.Push(Unknown));
                    return true;
            }
        }

        /// <summary>
        ///     Reads an item of a live array. It is apart from <see cref="Follow(Path)"/>, where
        ///     the lambda's captures would be made anew for every instruction.
        /// </summary>
        private object? ItemAt(Path path, Array items, int place)
        {
            return new Point(tracer, path, depth).Look(items, place, () => SystemCalls.Plain(items.GetValue(place)));
        }

        private bool FollowCall(Path path, Path next, MethodBase method, string kind)
        {
            ParameterInfo[] parameters = method.GetParameters();
            bool creates = kind == "newobj";
            int self = method.IsStatic || creates ? 0 : 1;
            next = next.Pop(parameters.Length + self, out ImmutableArray<object?> raw);

            if (creates && typeof(Delegate).IsAssignableFrom(method.DeclaringType))
            {
                open.Push(next.Push(raw[1] is MethodBase code ? new Lambda(raw[0], code) : Unknown));
                return raw[1] is MethodBase;
            }

            object?[] values = raw.Select(v => Value(path, v)).ToArray();

            if (SystemCalls.IsAwait(method))
            {
                open.Push(HasResult(method) ? next.Push(method.Name == "get_IsCompleted" ? 1 : values[0]) : next);
                return true;
            }

            if (method.DeclaringType?.Namespace == typeof(MemberInfo).Namespace
                && Reflect(path, next, method, values) is
                    { } known)
                return known;

            if (self == 1)
            {
                switch (values[0])
                {
                    // Calling a method on nothing throws.
                    case null when !method.DeclaringType!.IsValueType:
                        return true;

                    case Cursor cursor:
                        return Step(path, next, cursor, method.Name);

                    case Lambda lambda when method.Name == "Invoke":
                        return Enter(next, lambda.Method, Arguments(lambda, values[1..]), method);

                    case Delegate live when method.Name == "Invoke" && live.GetInvocationList().Length == 1:
                        return Enter(
                            next,
                            live.Method,
                            Arguments(new Lambda(live.Target, live.Method), values[1..]),
                            method
                        );
                }

                if (kind == "callvirt"
                    && TypeOf(values[0]) is
                        { } type)
                    method = Resolve(method, type);
            }

            // An async method hands its result to a builder.
            if (method.Name == "SetResult"
                && raw[0] is Address
                {
                    Place.Holder: Allocation holder,
                }
                && holder.Equals(machine))
            {
                open.Push(next with { Result = values.Length > 1 ? values[1] : null });
                return true;
            }

            Point here = new(tracer, path, depth);
            bool isGetter = method.IsSpecialName && method.Name.StartsWith("get_", StringComparison.Ordinal);
            Call? call = !tracer.calls.IsChanged(method, values, here) ? tracer.calls.Read(method, values, here) :
                isGetter ? new Call(Unknown) : Call.Unreadable;

            if (call is null && SystemCalls.Owns(method))
            {
                // A lambda that .NET runs here and now is followed with what it is given.
                bool? reads = null;
                call = SystemCalls.Read(
                    method,
                    values,
                    path.Steps.Count > 0,
                    (lambda, given) =>
                    {
                        object? result = Evaluate(path, lambda, given, out bool pure);
                        reads = pure && reads != false;
                        return result;
                    },
                    tracer.noted
                );

                if (call is null && self == 1 && tracer.keepers.TryGetValue(values[0]!, out (object, object) keeper))
                {
                    // Nobody can say what a list holds once the code has changed it, unless it took everything out.
                    Type held = TypeOf(values[0])!;
                    Stub changed = method.Name == "Clear" ? new Emptied(held) : new Stub(held);
                    tracer.keepers[changed] = keeper;
                    next = next.Replace(values[0]!, changed).Store(keeper, changed);
                    call = new Call(Unknown);
                }

                if (call is null || !(reads ?? AreHarmless(values)))
                    return false;
            }
            else if (call is
                     {
                         KeepsMethods: false,
                     }
                     && !AreHarmless(values))
                return false;

            if (call is null)
            {
                bool isOpen = kind == "callvirt"
                    && method is
                    {
                        IsVirtual: true, IsFinal: false,
                    }
                    && !method.DeclaringType!.IsSealed
                    && TypeOf(values[0]) is null;

                if (isOpen || (isGetter && self == 1 && values[0] == Unknown))
                    call = isGetter ? new Call(Unknown) : Call.Unreadable;
                else if (creates)
                {
                    Allocation created = Allocate(next, method.DeclaringType!, path.At);
                    next = next with { Memory = next.Memory.RemoveRange(PlacesOf(next, created)) };
                    return Enter(next, method, [created, .. Passed(0)], method, created);
                }
                else if (Enter(next, method, Passed(self), method))
                    return true;
                else
                {
                    // A getter changes nothing, even when nobody can tell what it returns.
                    IReadOnlyCollection<FieldInfo>? notes = isGetter ? [] :
                        AreHarmless(values) ? tracer.calls.NotesOf(method) : null;
                    if (notes is not null)
                        next = next with { Memory = Code.Trace.Forget(next.Memory, notes) };

                    call = notes is not null ? new Call(Unknown) : Call.Unreadable;
                }
            }

            if (ReferenceEquals(call, Call.Unreadable))
                return false;

            if (call.Steps is not null)
                next = next with { Steps = next.Steps.AddRange(call.Steps) };

            if (call.Changes)
                next = next.Replace(values[0]!, call.Result);

            for (int i = 0; i < raw.Length; i++)
            {
                // A getter leaves the value it is called on alone, and any other call through a reference may not.
                if (raw[i] is Address address && (i >= self || (!isGetter && method.DeclaringType!.IsValueType)))
                    next = next.Store(address.Place, method.IsConstructor && i < self ? call.Result : Unknown);
            }

            object? result = creates && call.Result == Unknown
                ? Allocate(next, method.DeclaringType!, path.At)
                : call.Result;
            open.Push(creates || HasResult(method) ? next.Push(result) : next);
            return true;

            // A method takes a reference as it is only where it asks for one.
            IEnumerable<object?> Passed(int from)
            {
                return raw.Select((v, i) => i < from ? method.DeclaringType!.IsValueType ? v : values[i] :
                    parameters[i - from].ParameterType.IsByRef ? v : values[i]
                );
            }

            bool AreHarmless(IEnumerable<object?> given)
            {
                return given.OfType<Lambda>().All(l => tracer.IsHarmless(l, depth + 1));
            }
        }

        /// <summary>
        ///     Follows a call that reads or writes a field, or empties a collection, through reflection, as if
        ///     the code had named the member. Any other that writes or runs something can't be read, and it
        ///     returns <see langword="null"/> for the rest.
        /// </summary>
        private bool? Reflect(Path path, Path next, MethodBase method, object?[] values)
        {
            object? on = values.Length > 1 && values[1] != Unknown ? values[1] : null;

            switch (values.FirstOrDefault())
            {
                case FieldInfo
                {
                    IsStatic: false,
                } field when values.Length == 2 && on is not null:
                    open.Push(next.Push(Load(path, on, field)));
                    return true;

                case FieldInfo
                {
                    IsStatic: false,
                } field when values.Length == 3 && on is not (null or Stub):
                    open.Push(next.Store((on, field), values[2]));
                    return tracer.calls.CanWrite(field);

                case MethodInfo
                {
                    Name: "Clear",
                } clear when values is [_, not null, null] && SystemCalls.Owns(clear):
                    if (!FollowCall(path, next.Push(on), clear, "callvirt"))
                        return false;

                    open.Push(open.Pop().Push(null));
                    return true;

                default:
                    return method.Name is "SetValue" or "Invoke" ? false : null;
            }
        }

        /// <summary>
        ///     Goes into <paramref name="method"/> and on from each way out of it, and returns whether it can
        ///     be read.
        /// </summary>
        private bool Enter(
            Path next,
            MethodBase method,
            IEnumerable<object?> values,
            MethodBase called,
            object? created = null
        )
        {
            if (tracer.Run(method, values.ToArray(), next, depth + 1) is not
                { } ends)
                return false;

            foreach (Path end in ends)
            {
                Path after = next with { Memory = end.Memory, Steps = end.Steps };
                open.Push(created is not null || HasResult(called) ? after.Push(created ?? end.Stack[0]) : after);
            }

            return true;
        }

        /// <summary>
        ///     Returns what <paramref name="lambda"/> returns, and whether it only reads.
        /// </summary>
        private object? Evaluate(Path path, Lambda lambda, object?[] values, out bool pure)
        {
            IReadOnlyList<Path>? ends = tracer.Run(lambda.Method, Arguments(lambda, values), path, depth + 1);
            pure = ends is not null
                && ends.All(e => e.Steps.Count == path.Steps.Count
                    && e.Memory.All(m => path.Memory.TryGetValue(m.Key, out object? value)
                        ? Equals(m.Value, value)
                        : m.Key.Holder is Allocation
                    )
                );
            return ends is
                {
                    Count: > 0,
                }
                && ends.All(e => Equals(e.Stack[0], ends[0].Stack[0]))
                    ? ends[0].Stack[0]
                    : Unknown;
        }

        /// <summary>
        ///     Moves a loop on by one, or reads where it is.
        /// </summary>
        private bool Step(Path path, Path next, Cursor cursor, string call)
        {
            int at = path.Memory.TryGetValue((cursor, nameof(Cursor)), out object? position) ? (int)position! : -1;

            switch (call)
            {
                case "MoveNext":
                    next = next.Store((cursor, nameof(Cursor)), at + 1);
                    open.Push(next.Push(at + 1 < cursor.Items.Length ? 1 : 0));
                    return true;

                case "get_Current":
                    open.Push(next.Push(cursor.Items[at]));
                    return true;

                case "Dispose":
                    open.Push(next);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        ///     Writes to a field of the struct at <paramref name="address"/>. Copies of a struct look like one
        ///     object here, so the write makes a new one. One inside another struct becomes unknown.
        /// </summary>
        private Path Rewrite(Path path, Address address, FieldInfo field, object? value, int at)
        {
            if (address.Place.Holder is Allocation
                {
                    Type.IsValueType: true, Position: >= 0,
                })
                return path.Store(address.Place, Unknown);

            object? was = Load(path, address.Place.Holder, address.Place.Name);
            Allocation now = Allocate(path, field.DeclaringType, at);
            List<KeyValuePair<(object, object), object?>> fields = PlacesOf(path, was)
                .Select(p => KeyValuePair.Create(((object)now, p.Name), path.Memory[p]))
                .ToList();
            return path with
            {
                Memory = path
                    .Memory.RemoveRange(PlacesOf(path, now))
                    .SetItems(fields)
                    .SetItem((now, field), value)
                    .SetItem(address.Place, now),
            };
        }

        /// <summary>
        ///     Returns the fields of <paramref name="holder"/> that the memory contains. It looks
        ///     up those an object of a known type can have, because the memory often contains
        ///     hundreds of others.
        /// </summary>
        private static IEnumerable<(object Holder, object Name)> PlacesOf(Path path, object? holder)
        {
            return holder is Allocation
            {
                Type:
                { } type,
            }
                ? fieldsOf
                    .GetOrAdd(type, FieldsOf)
                    .Select(f => (Holder: holder, Name: (object)f))
                    .Where(path.Memory.ContainsKey)
                : path.Memory.Keys.Where(k => k.Holder.Equals(holder));
        }

        private static IReadOnlyList<FieldInfo> FieldsOf(Type type)
        {
            List<FieldInfo> fields = [];

            for (Type? at = type; at is not null; at = at.BaseType)
            {
                fields.AddRange(
                    at.GetFields(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
                    )
                );
            }

            return fields;
        }

        private Allocation Allocate(Path path, Type? type, int at)
        {
            Allocation created = new(type, body.Method, at, 0);
            while (path.Stack.Contains(created) || path.Memory.ContainsValue(created))
                created = created with { Copy = created.Copy + 1 };

            return created;
        }

        private static object?[] Arguments(Lambda lambda, object?[] values)
        {
            return lambda.Method.IsStatic ? values : [lambda.Target, .. values];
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
            (int, int) key = (path.At, path.Outline());
            if (!seen.TryGetValue(key, out List<Path>? paths))
                seen[key] = paths = new List<Path>();

            if (paths.Any(path.Matches))
                return false;

            paths.Add(path);
            ways[path.At] = ways.GetValueOrDefault(path.At) + 1;
            if (ways[path.At] > MAX_WAYS)
                tracer.spent = MAX_INSTRUCTIONS;

            return true;
        }

        /// <summary>
        ///     Runs each <c>finally</c> block between the path and <paramref name="target"/>, innermost first.
        /// </summary>
        private void Leave(Path path, int target)
        {
            ImmutableList<int> route =
            [
                .. body.Finallies.Where(f => Guards(f, path.At) && !Guards(f, target)).Select(f => f.Handler),
                target, .. path.Leaving,
            ];
            open.Push(path with { At = route[0], Leaving = route.RemoveAt(0), Stack = [] });

            return;

            static bool Guards(Finally block, int at)
            {
                return at >= block.Start && at < block.End;
            }
        }

        private object? Value(Path path, object? value)
        {
            return value is Address address ? Load(path, address.Place.Holder, address.Place.Name) : value;
        }

        /// <summary>
        ///     Reads a variable or a field, from the live object when the code hasn't written to it.
        /// </summary>
        private object? Load(Path path, object holder, object name)
        {
            if (path.Memory.TryGetValue((holder, name), out object? value))
                return value;

            if (path.Memory.TryGetValue((Anything, name), out value))
                return value;

            if (holder is Stub
                || name is not FieldInfo field
                || (!field.IsStatic && !field.DeclaringType!.IsInstanceOfType(holder)))
                return Unknown;

            object? live = field.IsStatic ? null : holder;
            Point here = new(tracer, path, depth);
            if (!tracer.calls.IsCurrent(field, live, here))
                return Unknown;

            value = here.Look(holder, field);
            // What code keeps for the length of a call says nothing about the next one.
            if (value?.GetType() is
                {
                    IsGenericType: true,
                } kept
                && kept.GetGenericTypeDefinition() == typeof(AsyncLocal<>))
                return new Stub(kept);

            if (value is not null && SystemCalls.Holds(value.GetType()) && tracer.calls.CanWrite(field))
                tracer.keepers[value] = (holder, name);

            return value;
        }

        /// <summary>
        ///     Whether a jump is taken or a comparison holds, or <see langword="null"/> when the values don't
        ///     say.
        /// </summary>
        private static bool? Test(string test, IReadOnlyList<object?> sides, bool unsigned)
        {
            if (sides.Any(s => s == Unknown))
                return null;

            if (sides is [int first, ..] && sides[^1] is int second)
            {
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

            if (sides is [var value])
                return value is null == (test == "brfalse");

            // The compiler tests for null with a comparison that only makes sense for numbers.
            if (sides[0] is ValueType || sides[1] is ValueType)
                return null;

            bool same = ReferenceEquals(sides[0], sides[1]) || (sides[0] is Stub && sides[0]!.Equals(sides[1]));
            return test switch
            {
                "beq" or "ceq" => same,
                "bne" or "cgt" => !same,
                _ => null,
            };
        }

        private static int Compute(string op, int left, int right)
        {
            return op switch
            {
                "add" => left + right,
                "sub" => left - right,
                "mul" => left * right,
                "div" => left / right,
                "rem" => left % right,
                "and" => left & right,
                "or" => left | right,
                _ => left ^ right,
            };
        }

        private static object? Cast(object? value, Type type)
        {
            // A number has lost its own type, and a stub without one could be anything.
            return value is null ? null :
                value is ValueType
                || TypeOf(value) is not
                    { } known ? Unknown :
                type.IsAssignableFrom(known) ? value : null;
        }

        /// <summary>
        ///     Returns the exact type of an object, or <see langword="null"/> when the trace doesn't know it.
        /// </summary>
        private static Type? TypeOf(object? value)
        {
            return value is Stub stub ? stub.Type : value == Unknown ? null : value?.GetType();
        }

        private static bool HasResult(MethodBase method)
        {
            return method is MethodInfo
                {
                    ReturnType: var type,
                }
                && type != typeof(void);
        }

        private static bool IsGenerated(Type type)
        {
            return type.Name.StartsWith('<');
        }

        public static int Index(string[] name, object? operand)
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

    // These only tell two frames or two objects apart.
    // ReSharper disable NotAccessedPositionalProperty.Local
    /// <summary>
    ///     The variables of one call, which the ones inside it can't reach but by reference.
    /// </summary>
    private sealed record Frame(int Depth) : Stub((Type?)null);

    /// <summary>
    ///     An object the code creates. One place in the code stands for one object, unless an earlier one
    ///     from there is still in use.
    /// </summary>
    private sealed record Allocation(Type? Type, MethodBase Method, int Position, int Copy) : Stub(Type);

    // ReSharper restore NotAccessedPositionalProperty.Local
}
