using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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

    /// <summary>
    ///     How many instructions the trace follows to learn what a call returns to code that only keeps notes.
    /// </summary>
    private const int MAX_INSTRUCTIONS_ASIDE = 1_000;

    private const int MAX_DEPTH = 24;

    /// <summary>
    ///     How many different ways a search may come to a choice it can't make. The game's own code needs
    ///     up to eight. A loop over a number of things that nobody knows needs one more for each pass, and
    ///     never ends.
    /// </summary>
    private const int MAX_WAYS = 16;

    /// <summary>
    ///     The position that marks an <see cref="Allocation"/> as the state machine of a call.
    /// </summary>
    private const int MACHINE = -1;

    private const BindingFlags MEMBERS = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    ///     The numbers that a comparison leaves on the stack.
    /// </summary>
    private static readonly object no = 0;

    private static readonly object yes = 1;

    /// <summary>
    ///     What an <c>async</c> method's state machine has as its state when the method is called.
    /// </summary>
    private static readonly object unstarted = -1;


    private static readonly ConcurrentDictionary<MethodBase, Body> bodies = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyList<FieldInfo>> fieldsOf = new();
    private static readonly ConcurrentDictionary<(MethodBase, Type), MethodBase> overrides = new();
    private static readonly ConcurrentDictionary<MethodBase, ParameterInfo[]> parametersOf = new();

    /// <summary>
    ///     What the trace is asking about now. A question about a scope never asks about that scope again.
    /// </summary>
    private readonly HashSet<FieldInfo> asking = [];

    private readonly ICallReader calls = reader;

    /// <summary>
    ///     The methods in this trace that used it all up, though all they do is work something out.
    /// </summary>
    private readonly HashSet<MethodBase> endless = [];

    private readonly Dictionary<MethodBase, bool> harmless = new();

    /// <summary>
    ///     The field that each of .NET's own live objects was read from, such as a list, where the code
    ///     can keep a write to the field aside.
    /// </summary>
    private readonly Dictionary<object, (object, object)> keepers = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    ///     The field that each other live collection was read from once the code had taken a step.
    /// </summary>
    private readonly Dictionary<object, (object Holder, FieldInfo Field)> sources = new(
        ReferenceEqualityComparer.Instance
    );

    private readonly Reads? noted = reads;

    /// <summary>
    ///     How many calls that return nothing and only keep notes the trace is inside of.
    /// </summary>
    private int aside;

    /// <summary>
    ///     How far <see cref="spent"/> can go before the call that is being followed is given up.
    /// </summary>
    private int limit = MAX_INSTRUCTIONS;

    private int spent;

    /// <summary>
    ///     The method in which the last trace gave up, and what it met there, such as the method it
    ///     couldn't follow. That is <see langword="null"/> when the code goes on for too long.
    /// </summary>
    public (MethodBase In, object? At)? Stopped { get; private set; }

    /// <summary>
    ///     Which calls the traces can pass by, or <see langword="null"/> to follow every one.
    /// </summary>
    public Shortcuts? Shortcuts { get; init; }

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
        aside = 0;
        spent = 0;
        limit = MAX_INSTRUCTIONS;
        Shortcuts?.Start();
        endless.Clear();
        Stopped = null;
        before ??= Code.Trace.Empty;
        return Follow(method, values, new Path(this, null, 0) { Memory = before.Memory, Steps = before.Steps }, 0);
    }

    /// <summary>
    ///     Returns what <paramref name="field"/> of the struct that <paramref name="method"/> returns
    ///     holds, or <see cref="Unknown"/> when that can't be read for certain.
    /// </summary>
    public object? FieldOfResult(MethodBase method, IReadOnlyList<object?> values, FieldInfo field)
    {
        Path from = (Path)GoOn(Code.Trace.Empty);
        List<object?>? held = calls.IsChanged(method, values, from)
            ? null
            : Run(method, values, from, 0)
                ?.Select(e => e.Result is not null && e.TryLoad(e.Result, field, out object? value) ? value : Unknown)
                .Distinct()
                .ToList();
        return held is [var only] ? only : Unknown;
    }

    /// <summary>
    ///     Whether more than the code of <paramref name="method"/> runs when it is called with
    ///     <paramref name="values"/> after <paramref name="before"/>.
    /// </summary>
    public bool IsChanged(MethodBase method, IReadOnlyList<object?> values, Trace before)
    {
        return calls.IsChanged(method, values, GoOn(before));
    }

    /// <summary>
    ///     Returns the place that <paramref name="before"/> has come to, for a reader to follow more code
    ///     from.
    /// </summary>
    public ITracePoint GoOn(Trace before)
    {
        aside = 0;
        spent = 0;
        limit = MAX_INSTRUCTIONS;
        Shortcuts?.Start();
        endless.Clear();
        return new Path(this, null, 0) { Memory = before.Memory, Steps = before.Steps };
    }

    private Trace? Follow(MethodBase method, IReadOnlyList<object?> values, Path from, int depth)
    {
        return FollowEach(method, values, from, depth)?.Aggregate((one, other) => one.Or(other));
    }

    /// <summary>
    ///     Returns what each way through <paramref name="method"/> leaves, or <see langword="null"/> when
    ///     some of it can't be read or they differ in what they do.
    /// </summary>
    private IReadOnlyList<Trace>? FollowEach(
        MethodBase method,
        IReadOnlyList<object?> values,
        Path from,
        int depth
    )
    {
        // A reader can follow more code to say whether a call is changed, and that code can make the same call.
        if (depth >= MAX_DEPTH)
            return null;

        Path here = new(this, null, depth) { Caller = from, Memory = from.Memory, Steps = from.Steps };
        object?[] passed = [.. values];

        for (int i = 0; i < passed.Length; i++)
        {
            if (passed[i] is not Variable variable)
                continue;

            here.Store((variable, nameof(Variable)), variable.Initial);
            passed[i] = new Address((variable, nameof(Variable)));
        }

        if (calls.IsChanged(method, values, here)
            || Run(method, passed, here, depth) is not
            {
                Count: > 0,
            } ends
            || ends.Exists(e => !SameSteps(e.Steps, ends[0].Steps)))
            return null;

        return ends.Select(e => new Trace(e.Steps, e.Result, Kept(e.Memory))).ToList();
    }

    private static bool SameSteps(ImmutableList<object> steps, ImmutableList<object> others)
    {
        return ReferenceEquals(steps, others) || steps.SequenceEqual(others);
    }

    /// <summary>
    ///     Returns what lasts once the methods have returned, which leaves out the objects they made but
    ///     for those they hand back in a <see cref="Variable"/>.
    /// </summary>
    private static ImmutableDictionary<(object, object), object?> Kept(
        ImmutableDictionary<(object Holder, object Name), object?> memory
    )
    {
        List<object?> handed = [.. memory.Where(m => m.Key.Holder is Variable).Select(m => m.Value)];
        ImmutableDictionary<(object Holder, object Name), object?>.Builder kept = memory.ToBuilder();
        foreach (((object Holder, object Name) place, object? value) in memory)
        {
            if (place.Holder is Allocation or Cursor)
            {
                if (!handed.Contains(place.Holder))
                    kept.Remove(place);
            }
            else if (place.Holder is not Variable && value is Allocation or Cursor)
                kept[place] = Unknown;
        }

        return kept.ToImmutable();
    }

    /// <summary>
    ///     Returns each way through <paramref name="method"/>, or <see langword="null"/> when some of it
    ///     can't be read.
    /// </summary>
    private List<Path>? Run(MethodBase method, IReadOnlyList<object?> values, Path from, int depth)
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
            int before = spent;
            MethodBase[] ended = [.. endless];
            Trace? trace = Follow(
                lambda.Method,
                Enumerable.Repeat(Unknown, count).ToArray(),
                new Path(this, null, depth),
                depth
            );
            // Code that never ends when it knows nothing of what it is given can end once it does.
            spent = before;
            endless.IntersectWith(ended);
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

    private static IReadOnlyList<FieldInfo> FieldsOf(Type type)
    {
        List<FieldInfo> fields = [];
        for (Type? at = type; at is not null; at = at.BaseType)
            fields.AddRange(at.GetFields(MEMBERS | BindingFlags.DeclaredOnly));

        return fields;
    }

    /// <summary>
    ///     A method's IL, or that of the state machine the compiler moved it into. An instruction that
    ///     names an argument or a local variable keeps its place among the variables of a call.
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
        ///     Where each field of the state machine is among the variables of a call.
        /// </summary>
        public Dictionary<object, int> Fields { get; private init; } = new();

        /// <summary>
        ///     Where each value that the method is given goes among the variables, or
        ///     <see langword="null"/> for one that the state machine leaves out.
        /// </summary>
        public IReadOnlyList<int?> Given { get; private init; } = [];

        /// <summary>
        ///     How many variables a call has: the arguments, the local variables, and then the fields of the
        ///     state machine.
        /// </summary>
        public int Size { get; private init; }

        /// <summary>
        ///     Where the state machine keeps how far it has come.
        /// </summary>
        public int State { get; private init; }

        /// <summary>
        ///     How many values the code can have on the stack at once.
        /// </summary>
        public int StackSize { get; private init; }

        /// <summary>
        ///     Whether the code runs a method through reflection, which takes its arguments in an array.
        /// </summary>
        public bool Reflects { get; } = Code.Any(i => i.Operand is MethodBase run && CodeSearch.IsReflection(run));

        /// <summary>
        ///     Finds the place of a variable, which an <see cref="Address"/> names by that place, or by the
        ///     field when the state machine stores it.
        /// </summary>
        public bool TryPlace(object name, out int place)
        {
            if (name is not int known)
                return Fields.TryGetValue(name, out place);

            place = known;
            return true;
        }

        public static Body Read(MethodBase method)
        {
            MethodBase moved = Instruction.BodyOf(method);

            // The state machine of a generic method takes the method's own type arguments after its class's.
            if (moved.DeclaringType is
                {
                    ContainsGenericParameters: true,
                } generic)
            {
                Type[] types = [.. method.DeclaringType!.GetGenericArguments(), .. method.GetGenericArguments()];
                moved = MethodBase.GetMethodFromHandle(moved.MethodHandle, generic.MakeGenericType(types).TypeHandle)!;
            }

            Type? machine = moved == method ? null : moved.DeclaringType;
            IReadOnlyList<Instruction> code = Instruction.Read(moved, out IReadOnlyList<Finally> finallies);
            List<string[]> names = code.Select(i => i.Op.Name!.Split('.')).ToList();
            MethodBody? il = moved.GetMethodBody();
            int arguments = moved.GetParameters().Length + (moved.IsStatic ? 0 : 1);
            int locals = il?.LocalVariables.Count ?? 0;
            Dictionary<object, int> fields = new();
            foreach (FieldInfo field in machine is null ? [] : fieldsOf.GetOrAdd(machine, FieldsOf))
                fields[field] = arguments + locals + fields.Count;

            // The state machine holds the method's arguments in fields of the same names.
            IEnumerable<string> held = method.GetParameters().Select(p => p.Name!);
            if (!method.IsStatic)
                held = held.Prepend("<>4__this");

            return new Body(
                method,
                machine,
                code.Zip(names, (i, n) => i with { Operand = OperandOf(n, i.Operand) }).ToList(),
                names,
                finallies
            )
            {
                Fields = fields,
                Given = machine is null
                    ? Enumerable.Range(0, arguments).Cast<int?>().ToList()
                    : held
                        .Select(n => machine.GetField(n, MEMBERS) is
                            { } field
                            ? fields[field]
                            : (int?)null
                        )
                        .ToList(),
                Size = arguments + locals + fields.Count,
                State = machine is null ? 0 : fields[machine.GetField("<>1__state", MEMBERS)!],
                StackSize = il?.MaxStackSize ?? 0,
            };

            object? OperandOf(string[] name, object? operand)
            {
                return name[0] switch
                {
                    "ldarg" or "ldarga" or "starg" => Index(),
                    "ldloc" or "ldloca" or "stloc" => arguments + Index(),
                    "ldc" when operand is null => name[2] == "m1" ? -1 : int.Parse(name[2]),
                    _ => operand,
                };

                int Index()
                {
                    return operand as int? ?? int.Parse(name[1]);
                }
            }
        }
    }

    /// <summary>A reference to a variable or a field.</summary>
    private sealed record Address((object Holder, object Name) Place);

    /// <summary>
    ///     One way through the code, up to the next instruction. It changes as it goes on, so whatever
    ///     goes two ways from it, or keeps it as it is, takes a <see cref="Copy"/>.
    /// </summary>
    /// <param name="tracer">The tracer.</param>
    /// <param name="body">
    ///     The code, or <see langword="null"/> before a call goes into it.
    /// </param>
    /// <param name="depth">How deep the call is.</param>
    private sealed class Path(CodeTracer tracer, Body? body, int depth) : ITracePoint
    {
        /// <summary>
        ///     Stands in a variable that the code hasn't written to.
        /// </summary>
        private static readonly object unset = new();

        /// <summary>
        ///     The variables of the call, and then the stack.
        /// </summary>
        private object?[] slots = SlotsFor(body);

        /// <summary>
        ///     Where the next value on the stack goes.
        /// </summary>
        private int top = body?.Size ?? 0;

        public int At { get; set; }

        /// <summary>
        ///     Where the call was made. Other paths can share it, so a write to its variables makes a copy.
        /// </summary>
        public Path? Caller { get; set; }

        /// <summary>
        ///     Where the path goes once the <c>finally</c> block it is in ends.
        /// </summary>
        public ImmutableStack<int> Leaving { get; set; } = [];

        /// <summary>
        ///     What the code has written, apart from the variables of the calls that are still running.
        /// </summary>
        public ImmutableDictionary<(object Holder, object Name), object?> Memory { get; set; }
            = Code.Trace.Empty.Memory;

        /// <summary>
        ///     What the method returns, or what an <c>async</c> one has set as its result.
        /// </summary>
        public object? Result { get; set; }

        /// <summary>The values on the stack.</summary>
        public ReadOnlySpan<object?> Stack => slots.AsSpan(Size, top - Size);

        public ImmutableList<object> Steps { get; set; } = [];

        private Body? Body { get; } = body;
        private int Depth { get; } = depth;
        private int Size { get; } = body?.Size ?? 0;
        private Span<object?> Variables => slots.AsSpan(0, Size);

        private static object?[] SlotsFor(Body? body)
        {
            if (body is null)
                return [];

            object?[] slots = new object?[body.Size + body.StackSize];
            slots.AsSpan(0, body.Size).Fill(unset);
            return slots;
        }

        public Path Copy()
        {
            Path copy = (Path)MemberwiseClone();
            copy.slots = [.. slots];
            return copy;
        }

        /// <summary>
        ///     Goes on to the next instruction, with <paramref name="value"/> on the stack in place of its
        ///     top <paramref name="count"/> values.
        /// </summary>
        public Path Swap(int count, object? value)
        {
            At++;
            top -= count;
            return Push(value);
        }

        public Path Push(object? value)
        {
            slots[top++] = value;
            return this;
        }

        public object? Pop()
        {
            return slots[--top];
        }

        public object?[] Pop(int count)
        {
            top -= count;
            return slots.AsSpan(top, count).ToArray();
        }

        /// <summary>
        ///     Jumps out of a guarded block, which leaves nothing on the stack.
        /// </summary>
        public Path Leave(int target)
        {
            At = target;
            top = Size;
            return this;
        }

        /// <summary>
        ///     Ends the path with what the method returns, and nothing left of its variables.
        /// </summary>
        public void Return(object? result)
        {
            Result = result;
            Leaving = [];
            slots = [];
            top = 0;
        }

        /// <summary>
        ///     Returns the variable at <paramref name="place"/> in this call.
        /// </summary>
        public object? Load(int place)
        {
            return slots[place] == unset ? Unknown : slots[place];
        }

        public Path Store(int place, object? value)
        {
            slots[place] = value;
            return this;
        }

        /// <summary>
        ///     Finds what the code has written to a variable of any call that is running, or to a field.
        /// </summary>
        public bool TryLoad(object holder, object name, out object? value)
        {
            if (!IsCall(holder))
                return Memory.TryGetValue((holder, name), out value);

            Path? call = CallOf(holder, name, out int place);
            value = call?.slots[place];
            return call is not null && value != unset;
        }

        public Path Store((object Holder, object Name) to, object? value)
        {
            if (!IsCall(to.Holder))
                Memory = Memory.SetItem(to, value);
            else if (CallOf(to.Holder, to.Name, out int place) is
                     { } call)
            {
                if (call == this)
                    slots[place] = value;
                else
                    Caller = Caller!.With(call, place, value);
            }

            return this;
        }

        /// <summary>
        ///     Whether <paramref name="holder"/> stands for a call, which has its variables in a path.
        /// </summary>
        private static bool IsCall(object holder)
        {
            return holder is Frame or Allocation
            {
                Position: MACHINE,
            };
        }

        /// <summary>
        ///     Returns the call that <paramref name="holder"/> stands for, and where it has the variable, or
        ///     <see langword="null"/> when that call has ended.
        /// </summary>
        private Path? CallOf(object holder, object name, out int place)
        {
            (int at, MethodBase? method) = holder is Allocation machine
                ? (machine.Copy, machine.Method)
                : (((Frame)holder).Depth, null);

            for (Path? call = this; call is not null; call = call.Caller)
            {
                if (call.Depth == at
                    && call.Body is
                        { } code
                    && (method is null || method == code.Method)
                    && code.TryPlace(name, out place))
                    return call;
            }

            place = 0;
            return null;
        }

        /// <summary>
        ///     Returns a copy of this path in which the variable at <paramref name="place"/> of
        ///     <paramref name="call"/>, here or further out, holds <paramref name="value"/>.
        /// </summary>
        private Path With(Path call, int place, object? value)
        {
            Path copy = Copy();
            if (call == this)
                copy.slots[place] = value;
            else
                copy.Caller = Caller!.With(call, place, value);

            return copy;
        }

        /// <summary>
        ///     Puts <paramref name="now"/> everywhere <paramref name="was"/> is kept.
        /// </summary>
        public Path Replace(object was, object? now)
        {
            Replace(slots.AsSpan(0, top), was, now);
            Caller = Caller?.With(was, now);

            foreach (((object, object) place, object? value) in Memory)
            {
                if (ReferenceEquals(value, was))
                    Memory = Memory.SetItem(place, now);
            }

            return this;
        }

        private static void Replace(Span<object?> values, object was, object? now)
        {
            foreach (ref object? value in values)
            {
                if (ReferenceEquals(value, was))
                    value = now;
            }
        }

        /// <summary>
        ///     Returns this path with <paramref name="now"/> in each variable, here or further out, that
        ///     holds <paramref name="was"/>, which makes a copy when there is one.
        /// </summary>
        private Path With(object was, object? now)
        {
            Path? caller = Caller?.With(was, now);
            bool holds = false;
            foreach (object? value in Variables)
                holds |= ReferenceEquals(value, was);

            if (!holds && caller == Caller)
                return this;

            Path copy = Copy();
            copy.Caller = caller;
            Replace(copy.Variables, was, now);
            return copy;
        }

        /// <summary>
        ///     Whether <paramref name="made"/> is still in use anywhere.
        /// </summary>
        public bool Holds(Allocation made)
        {
            for (Path? call = this; call is not null; call = call.Caller)
            {
                if (Array.IndexOf(call.slots, made, 0, call.top) >= 0)
                    return true;
            }

            return Memory.ContainsValue(made);
        }

        /// <summary>
        ///     Returns a number that is the same for any two paths that <see cref="Matches"/>. It counts the
        ///     plain values alone, such as how far a loop has come, which is what tells most paths apart.
        /// </summary>
        public int Outline()
        {
            int outline = HashCode.Combine(top, Steps.Count, Memory.Count);

            for (Path? call = this; call is not null; call = call.Caller)
            {
                Span<object?> variables = call.Variables;
                for (int i = 0; i < variables.Length; i++)
                    outline += PlainHash(i, variables[i]);
            }

            foreach (((object _, object name), object? value) in Memory)
                outline += PlainHash(name, value);

            return outline;

            static int PlainHash<T>(T name, object? value)
            {
                return value is ValueType and IConvertible ? HashCode.Combine(name, value) : 0;
            }
        }

        /// <summary>
        ///     Whether both paths go on the same way from here.
        /// </summary>
        public bool Matches(Path other)
        {
            return MatchesApartFromMemory(other)
                && Memory.Count == other.Memory.Count
                && IsKnownTo(other.Memory, false);
        }

        /// <summary>
        ///     Goes on as either this path or <paramref name="other"/>, so that everything in which their
        ///     memories differ is unknown, and returns whether they are alike apart from that. How far a loop
        ///     has come has to be the same.
        /// </summary>
        public bool TryJoin(Path other)
        {
            if (!MatchesApartFromMemory(other) || !HaveComeAsFar(other) || !other.HaveComeAsFar(this))
                return false;

            Memory = new Trace(Steps, null, Memory).Or(new Trace(Steps, null, other.Memory)).Memory;
            return true;
        }

        private bool MatchesApartFromMemory(Path other)
        {
            return Equals(Result, other.Result)
                && slots.AsSpan(0, top).SequenceEqual(other.slots.AsSpan(0, other.top))
                && SameSteps(Steps, other.Steps)
                && Leaving.SequenceEqual(other.Leaving)
                && HoldTheSame(Caller, other.Caller);
        }

        private bool HaveComeAsFar(Path other)
        {
            foreach (((object Holder, object Name) place, object? at) in Memory)
            {
                if (place.Holder is Cursor
                    && !(other.Memory.TryGetValue(place, out object? there) && Equals(at, there)))
                    return false;
            }

            return true;
        }

        /// <summary>
        ///     Whether the path has taken no step since <paramref name="from"/> made the call, and has
        ///     written to nothing but objects of its own.
        /// </summary>
        public bool OnlyReads(Path from)
        {
            return Steps.Count == from.Steps.Count && HoldTheSame(Caller, from) && IsKnownTo(from.Memory, true);
        }

        /// <summary>
        ///     Whether the variables of two calls, and of those further out, hold the same.
        /// </summary>
        private static bool HoldTheSame(Path? call, Path? other)
        {
            for (; call != other; call = call.Caller, other = other.Caller)
            {
                if (call is null || other is null || !call.Variables.SequenceEqual(other.Variables))
                    return false;
            }

            return true;
        }

        /// <summary>
        ///     Whether <paramref name="memory"/> contains all that this path has written.
        ///     <paramref name="orMade"/> allows for what is in the objects that the code made.
        /// </summary>
        private bool IsKnownTo(ImmutableDictionary<(object Holder, object Name), object?> memory, bool orMade)
        {
            if (ReferenceEquals(memory, Memory))
                return true;

            foreach (((object Holder, object Name) place, object? value) in Memory)
            {
                if (memory.TryGetValue(place, out object? known)
                        ? !Equals(value, known)
                        : !orMade || place.Holder is not Allocation)
                    return false;
            }

            return true;
        }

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
            return FollowEach(method, values, after)?.Aggregate((one, other) => one.Or(other));
        }

        public IReadOnlyList<Trace>? FollowEach(
            MethodBase method,
            IReadOnlyList<object?> values,
            Trace? after = null
        )
        {
            Path from = after is null
                ? this
                : new Path(tracer, null, Depth) { Memory = after.Memory, Steps = after.Steps };
            int spent = tracer.spent;
            IReadOnlyList<Trace>? ways = tracer.FollowEach(method, values, from, Depth + 1);
            // A side question that goes nowhere mustn't use up what the trace has left.
            tracer.spent = spent;
            return ways;
        }

        /// <summary>
        ///     Reads <paramref name="field"/> of <paramref name="holder"/>, which is its class for a static
        ///     one.
        /// </summary>
        public object? Look(object holder, FieldInfo field)
        {
            return tracer.noted is null ? Reads.Find(holder, field) : tracer.noted.Note(holder, field);
        }
    }

    /// <summary>
    ///     The search through the paths of one call.
    /// </summary>
    private sealed class Search(CodeTracer tracer, Body body, int depth)
    {
        private readonly Allocation? machine
            = body.Machine is null ? null : new Allocation(body.Machine, body.Method, MACHINE, depth);

        /// <summary>The paths still to follow.</summary>
        private Open open;

        /// <summary>
        ///     The different paths that have reached each choice, each with its
        ///     <see cref="Path.Outline"/>. This lets the search follow equal ones once.
        /// </summary>
        private Dictionary<int, List<(int Outline, Path Path)>>? seen;

        public List<Path>? Run(IReadOnlyList<object?> values, Path from)
        {
            List<Path> ends = new(1);
            open.Push(Enter(values, from));

            while (open.TryPop(out Path? path))
            {
                if (tracer.Shortcuts is not null && open.Count > 0)
                    path = Join(path);

                if (tracer.spent++ >= tracer.limit || path.At >= body.Code.Count)
                {
                    tracer.Stopped ??= (body.Method, null);
                    return null;
                }

                int at = path.At;

                if (body.Code[at].Op != OpCodes.Ret)
                {
                    if (!Follow(path))
                    {
                        tracer.Stopped ??= (body.Method, body.Code[at].Operand);
                        return null;
                    }

                    continue;
                }

                if (machine is not null)
                    path.Memory = LeaveScopes(path.Memory, from.Memory);

                path.Return(
                    machine is not null ? path.Result :
                    path.Stack.IsEmpty ? null : path.Stack[^1]
                );
                if (ends.Count == 0 || !ends.Exists(path.Matches))
                    ends.Add(path);
            }

            return ends;
        }

        /// <summary>
        ///     Returns <paramref name="memory"/> with each <see cref="Scope"/> as it was
        ///     <paramref name="before"/>. What an <c>async</c> method puts there never reaches its caller.
        /// </summary>
        private static ImmutableDictionary<(object Holder, object Name), object?> LeaveScopes(
            ImmutableDictionary<(object Holder, object Name), object?> memory,
            ImmutableDictionary<(object Holder, object Name), object?> before
        )
        {
            return ReferenceEquals(memory, before)
                ? memory
                : memory
                    .RemoveRange(memory.Keys.Where(k => k.Holder is Scope))
                    .SetItems(before.Where(m => m.Key.Holder is Scope));
        }

        /// <summary>
        ///     Returns whichever of <paramref name="path"/> and the open ones is furthest back in the code,
        ///     together with those that only remember something else there. So what comes after a choice, or
        ///     after a loop, is followed once.
        /// </summary>
        private Path Join(Path path)
        {
            if (path.At < open.Nearest())
                return path;

            List<Path> waiting = [path, .. open.TakeAll()];
            Path first = waiting.MinBy(p => p.At)!;

            foreach (Path other in waiting)
            {
                if (other != first && !(other.At == first.At && first.TryJoin(other)))
                    open.Push(other);
            }

            return first;
        }

        /// <summary>
        ///     Returns the path at the start of the method, with <paramref name="values"/> as its arguments.
        /// </summary>
        private Path Enter(IReadOnlyList<object?> values, Path from)
        {
            Path start = new(tracer, body, depth) { Caller = from, Memory = from.Memory, Steps = from.Steps };

            for (int i = 0; i < values.Count && i < body.Given.Count; i++)
            {
                if (body.Given[i] is
                    { } place)
                    start.Store(place, values[i]);
            }

            return machine is null ? start : start.Store(0, machine).Store(body.State, unstarted);
        }

        /// <summary>
        ///     Follows one instruction, and returns whether it can be read.
        /// </summary>
        private bool Follow(Path path)
        {
            int at = path.At;
            (OpCode op, object? operand) = body.Code[at];
            string[] name = body.Names[at];
            ReadOnlySpan<object?> stack = path.Stack;

            switch (name[0])
            {
                case "ldarg" or "ldloc":
                    open.Push(path.Swap(0, path.Load((int)operand!)));
                    return true;

                case "ldarga" or "ldloca":
                    open.Push(path.Swap(0, new Address((new Frame(depth), operand!))));
                    return true;

                case "ldc" or "ldstr" or "ldftn":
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
                        // Adding 0 leaves a number that nobody knows as it was.
                        open.Push(path.Swap(2, name[0] == "add" && stack[^1] is 0 ? stack[^2] : Unknown));
                    else if (right != 0 || name[0] is not ("div" or "rem"))
                        open.Push(path.Swap(2, Compute(name[0], left, right)));

                    return true;

                case "ceq" or "cgt" or "clt":
                    open.Push(
                        path.Swap(
                            2,
                            Test(name[0], stack[^2..], op.Name!.Contains(".un")) switch
                            {
                                true => yes,
                                false => no,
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
                    path.At = (int)operand!;
                    open.Push(path);
                    return true;

                case "leave":
                    Leave(path, (int)operand!);
                    return true;

                case "endfinally":
                    path.Leaving = path.Leaving.Pop(out int target);
                    path.At = target;
                    open.Push(path);
                    return true;

                case "throw" or "rethrow":
                    return true;

                case "cpobj" or "cpblk" or "initblk" or "calli" or "jmp":
                    return false;

                case "brtrue" or "brfalse" or "beq" or "bne" or "bge" or "bgt" or "ble" or "blt":
                    int sides = op.StackBehaviourPop == StackBehaviour.Popi ? 1 : 2;
                    Choose(path, sides, Test(name[0], stack[^sides..], op.Name!.Contains(".un")), (int)operand!);
                    return true;

                case "switch":
                    Choose(path, (int[])operand!);
                    return true;
            }

            path.At++;

            switch (name[0])
            {
                case "starg" or "stloc":
                    open.Push(path.Store((int)operand!, path.Pop()));
                    return true;

                case "stfld":
                    object? stored = path.Pop();
                    object? into = path.Pop();
                    if (into is null)
                        return true;

                    open.Push(
                        into is Address part
                            ? Rewrite(path, part, (FieldInfo)operand!, stored, at)
                            : path.Store((into, operand!), stored)
                    );
                    return into is Address or Stub
                        || (into != Unknown && tracer.calls.CanWrite((FieldInfo)operand!));

                case "stsfld":
                    FieldInfo to = (FieldInfo)operand!;
                    object? kept = path.Pop();
                    bool generated = IsGenerated(to.DeclaringType!);
                    open.Push(generated ? path : path.Store((to.DeclaringType!, to), kept));
                    return generated || tracer.calls.CanWrite(to);

                case "initobj":
                    object? cleared = path.Pop();
                    object? nothing = operand is Type
                    {
                        IsGenericParameter: false,
                    } kind
                        ? Blank.Of(kind)
                        : Unknown;
                    open.Push(cleared is Address blank ? path.Store(blank.Place, nothing) : path);
                    // A constructor clears the struct it is about to fill in.
                    return cleared is Address or Allocation;

                case "stobj" or "stind":
                    object? written = path.Pop();
                    object? over = path.Pop();
                    open.Push(over is Address there ? path.Store(there.Place, written) : path);
                    return over is Address
                    {
                        Place.Holder: Stub or Variable,
                    };

                case "stelem":
                    object?[] element = path.Pop(3);
                    open.Push(
                        element[0] is Allocation array && IsKept(path, array)
                            ? element[1] is int ? path.Store((array, element[1]!), element[2]) : Empty(path, array, Unknown)
                            : path
                    );
                    return element[0] is Allocation;

                case "newarr":
                    object? length = path.Pop();
                    Allocation row = new(null, body.Method, at, depth);
                    open.Push((body.Reflects ? Empty(path, row, length) : path).Push(row));
                    return true;

                case "conv":
                    object? converted = path.Pop();
                    open.Push(path.Push(converted is int && name[1] != "i4" ? Unknown : converted));
                    return true;

                // A cast to a type that the object isn't of throws. The type of a stub can be a base of the exact one.
                // What a reader has stand for an object is of a type of its own, from another assembly.
                case "castclass" when TypeOf(stack[^1]) is
                        { } held
                    && held.Assembly == ((Type)operand!).Assembly
                    && Cast(stack[^1], (Type)operand) is null
                    && !(stack[^1] is Stub && held.IsAssignableFrom((Type)operand)):
                    return true;

                case "castclass" or "box" or "unbox" or "constrained" or "volatile" or "readonly" or "tail" or "nop":
                    open.Push(path);
                    return true;

                case "call" or "callvirt" or "newobj":
                    return FollowCall(path, at, (MethodBase)operand!, name[0]);

                default:
                    for (int i = PopCount(op); i > 0; i--)
                        path.Pop();

                    open.Push(op.StackBehaviourPush == StackBehaviour.Push0 ? path : path.Push(Unknown));
                    return true;
            }
        }

        /// <summary>
        ///     Forgets what the code has put in an <paramref name="array"/> of its own, and notes how long it
        ///     is.
        /// </summary>
        private static Path Empty(Path path, Allocation array, object? length)
        {
            path.Memory = path.Memory.RemoveRange(path.Memory.Keys.Where(k => k.Name is int && array.Equals(k.Holder)));
            return path.Store((array, nameof(Array.Length)), length);
        }

        /// <summary>
        ///     Whether the memory follows what the code puts in an <paramref name="array"/>.
        /// </summary>
        private static bool IsKept(Path path, Allocation array)
        {
            return path.Memory.ContainsKey((array, nameof(Array.Length)));
        }

        /// <summary>
        ///     Returns the items of an array that the code gives a method through reflection, or
        ///     <see langword="null"/> when nobody knows how many there are.
        /// </summary>
        private static object?[]? ItemsOf(Path path, object? array)
        {
            return array switch
            {
                null => [],
                Allocation made => path.Memory.GetValueOrDefault((made, nameof(Array.Length))) is int length
                    ? Enumerable.Range(0, length).Select(i => path.Memory.GetValueOrDefault((made, i))).ToArray()
                    : null,
                _ => null,
            };
        }

        /// <summary>
        ///     Reads an item of a live array. It is apart from <see cref="Follow(Path)"/>, where
        ///     the lambda's captures would be made anew for every instruction.
        /// </summary>
        private static object? ItemAt(Path path, Array items, int place)
        {
            return path.Look(items, place, () => SystemCalls.Plain(items.GetValue(place)));
        }

        private bool FollowCall(Path path, int at, MethodBase method, string kind)
        {
            ParameterInfo[] parameters = parametersOf.GetOrAdd(method, static m => m.GetParameters());
            bool creates = kind == "newobj";
            int self = method.IsStatic || creates ? 0 : 1;
            object?[] raw = path.Pop(parameters.Length + self);

            if (creates && typeof(Delegate).IsAssignableFrom(method.DeclaringType))
            {
                open.Push(path.Push(raw[1] is MethodBase code ? new Lambda(raw[0], code) : Unknown));
                return raw[1] is MethodBase;
            }

            object?[] values = Values(path, raw);

            if (SystemCalls.IsAwait(method))
            {
                open.Push(HasResult(method) ? path.Push(method.Name == "get_IsCompleted" ? yes : values[0]) : path);
                return true;
            }

            if (method.DeclaringType?.Namespace == typeof(MemberInfo).Namespace
                && Reflect(path, at, method, values) is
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
                        return Step(path, cursor, method.Name);

                    // A loop through a crowd may end after any of them.
                    case Crowd crowd when method.Name is "MoveNext" or "get_Current" or "Dispose":
                        open.Push(
                            method.Name == "Dispose"
                                ? path
                                : path.Push(method.Name == "MoveNext" ? Unknown : crowd.Each)
                        );
                        return true;

                    case Scope scope when method.Name == "get_Value" && Held(path, scope) is var kept && kept != Unknown:
                        open.Push(path.Push(kept));
                        return true;

                    case Scope scope when method.Name == "set_Value":
                        open.Push(path.Store((scope, scope.Field), values[1]));
                        return true;

                    case Lambda lambda when method.Name == "Invoke":
                        return Enter(path, lambda.Method, Arguments(lambda, values[1..]), method);

                    case Delegate live when method.Name == "Invoke" && live.GetInvocationList().Length == 1:
                        return Enter(
                            path,
                            live.Method,
                            Arguments(new Lambda(live.Target, live.Method), values[1..]),
                            method
                        );

                    case var other when CodeSearch.RunsDelegate(method) && !DoesNothing(path, other as Delegate):
                        return false;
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
                path.Result = values.Length > 1 ? values[1] : null;
                open.Push(path);
                return true;
            }

            bool isGetter = method.IsSpecialName && method.Name.StartsWith("get_", StringComparison.Ordinal);
            Call? call = !tracer.calls.IsChanged(method, values, path) ? tracer.calls.Read(method, values, path) :
                isGetter ? new Call(Unknown) : Call.Unreadable;

            if (ReferenceEquals(call, Call.Ends))
                return true;

            if (call is null
                && self == 1
                && values.Length == 2
                && values[0] is object?[] list
                && SystemCalls.Grown(method, list, values[1], tracer.noted) is
                    { } grown)
            {
                path.Replace(list, grown);
                open.Push(HasResult(method) ? path.Push(ReferenceEquals(grown, list) ? no : yes) : path);
                return true;
            }

            if (call is null && SystemCalls.Owns(method))
            {
                call = ReadSystemCall(path, method, values, out bool? reads);

                if (call is null && self == 1 && tracer.keepers.TryGetValue(values[0]!, out (object, object) keeper))
                {
                    // Nobody can say what a list holds once the code has changed it, unless it took everything out.
                    Type held = TypeOf(values[0])!;
                    Stub changed = method.Name == "Clear" ? new Emptied(held) : new Stub(held);
                    tracer.keepers[changed] = keeper;
                    path.Replace(values[0]!, changed).Store(keeper, changed);
                    call = new Call(Unknown);
                }

                if (call is null || !(reads ?? AreHarmless(values)))
                    return false;
            }
            else if (call is
                     {
                         KeepsMethods: false,
                     }
                     && !MayRun(path, values))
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
                    Allocation created = Allocate(path, method.DeclaringType!, at);
                    foreach (FieldInfo field in fieldsOf.GetOrAdd(method.DeclaringType!, FieldsOf))
                        path.Memory = path.Memory.Remove((created, field));

                    return Enter(path, method, [created, .. Passed(method, parameters, raw, values)], method, created);
                }
                else
                {
                    bool returns = HasResult(method) || method.IsConstructor;
                    IReadOnlyCollection<FieldInfo>? notes = tracer.Shortcuts is null || (returns && tracer.aside == 0)
                        ? null
                        : NotesOf(method, parameters, values);
                    bool isAside = !returns && notes is not null;
                    bool passesBy = notes is not null
                        && (returns ? tracer.Shortcuts!.AllowUnknown(notes) : tracer.Shortcuts!.Allow(notes));
                    int before = tracer.spent;
                    int limit = tracer.limit;
                    if (returns && notes is not null)
                        tracer.limit = Math.Min(limit, before + MAX_INSTRUCTIONS_ASIDE);

                    tracer.aside += isAside ? 1 : 0;
                    bool followed = !passesBy
                        && !tracer.endless.Contains(method)
                        && Enter(path, method, Passed(method, parameters, raw, values), method);
                    tracer.aside -= isAside ? 1 : 0;
                    bool isEndless = tracer.spent >= tracer.limit;
                    tracer.limit = limit;
                    if (followed)
                        return true;

                    // A getter changes nothing, even when nobody can tell what it returns.
                    notes ??= isGetter ? [] : NotesOf(method, parameters, values);

                    if (notes is not null)
                    {
                        tracer.Stopped = null;
                        path.Memory = Code.Trace.Forget(path.Memory, notes);

                        if (isEndless)
                        {
                            tracer.endless.Add(method);
                            tracer.spent = before;
                        }
                    }

                    call = notes is not null ? new Call(Unknown) : Call.Unreadable;
                }
            }

            if (ReferenceEquals(call, Call.Unreadable))
                return false;

            // Nobody saw what the call did with an array of the code's own.
            foreach (object? value in values)
            {
                if (value is Allocation array && IsKept(path, array))
                    Empty(path, array, Unknown);
            }

            if (call.Steps is not null)
                path.Steps = path.Steps.AddRange(call.Steps);

            if (call.Changes)
                path.Replace(values[0]!, call.Result);

            for (int i = 0; i < raw.Length; i++)
            {
                // A getter leaves the value it is called on alone, and any other call through a reference may not.
                if (raw[i] is Address address && (i >= self || (!isGetter && method.DeclaringType!.IsValueType)))
                    path.Store(address.Place, method.IsConstructor && i < self ? call.Result : call.Out);
            }

            object? result = creates && call.Result == Unknown
                ? Allocate(path, method.DeclaringType!, at)
                : call.Result;
            open.Push(creates || HasResult(method) ? path.Push(result) : path);
            return true;
        }

        /// <summary>
        ///     Returns what the code finds in <paramref name="scope"/>. Whether anything around it fills the
        ///     scope in can depend on what the scope held before, which nobody knows.
        /// </summary>
        private object? Held(Path path, Scope scope)
        {
            if (path.Memory.TryGetValue((scope, scope.Field), out object? written))
                return written;

            if (!tracer.asking.Add(scope.Field))
                return Unknown;

            try
            {
                return tracer.calls.IsUnset(scope.Field, path) ? Blank.Of(scope.Type!.GetGenericArguments()[0]) : Unknown;
            }
            finally
            {
                tracer.asking.Remove(scope.Field);
            }
        }

        /// <summary>
        ///     Returns what a call that <see cref="SystemCalls.Owns"/> covers does. Where .NET runs a lambda
        ///     here and now, <paramref name="reads"/> says whether that only read.
        /// </summary>
        private Call? ReadSystemCall(Path path, MethodBase method, object?[] values, out bool? reads)
        {
            bool acted = MayBeStale(path, values);

            // What the lambda below holds is only made where a call is given one, because few are.
            if (Array.Exists(values, static v => v is Lambda))
            {
                Path from = path;
                bool? found = null;
                Call? call = SystemCalls.Read(
                    method,
                    values,
                    acted,
                    (lambda, given) =>
                    {
                        object? result = Evaluate(from, lambda, given, out bool pure);
                        found = pure && found != false;
                        return result;
                    },
                    tracer.noted
                );
                reads = found;
                return call;
            }

            reads = null;
            return SystemCalls.Read(method, values, acted, static (_, _) => Unknown, tracer.noted);
        }

        /// <summary>
        ///     Returns what <paramref name="method"/> is passed. It takes a reference as it is only where it
        ///     asks for one.
        /// </summary>
        private static object?[] Passed(
            MethodBase method,
            ParameterInfo[] parameters,
            object?[] raw,
            object?[] values
        )
        {
            if (raw == values)
                return values;

            object?[] passed = [.. values];
            int self = raw.Length - parameters.Length;

            for (int i = 0; i < raw.Length; i++)
            {
                if (i < self ? method.DeclaringType!.IsValueType : parameters[i - self].ParameterType.IsByRef)
                    passed[i] = raw[i];
            }

            return passed;
        }

        /// <summary>
        ///     Returns the fields that a call may write to, or <see langword="null"/> when it may do anything
        ///     else.
        /// </summary>
        private IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method, ParameterInfo[] parameters, object?[] values)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                if (IsChangeable(values[(values.Length - parameters.Length) + i], parameters[i].ParameterType))
                    return null;
            }

            return AreHarmless(values) ? tracer.calls.NotesOf(method) : null;
        }

        /// <summary>
        ///     Whether <paramref name="value"/> is a collection whose items the trace knows, and that a method
        ///     which takes it as a <paramref name="type"/> can change.
        /// </summary>
        private static bool IsChangeable(object? value, Type type)
        {
            return (value is Array or Emptied
                    || (value is not (null or Stub) && SystemCalls.Holds(value.GetType())))
                && !(type.IsInterface
                    && (type.Name.StartsWith("IReadOnly", StringComparison.Ordinal)
                        || type.Name.StartsWith("IEnumerable", StringComparison.Ordinal)));
        }

        /// <summary>
        ///     Whether every method that a <paramref name="known"/> delegate runs leaves the game alone. One
        ///     that nobody knows may do anything.
        /// </summary>
        private bool DoesNothing(Path path, Delegate? known)
        {
            return known is not null && Array.TrueForAll(known.GetInvocationList(), IsNothing);

            bool IsNothing(Delegate one)
            {
                IEnumerable<object?> given = one.Method.GetParameters().Select(_ => Unknown);
                Call? call = tracer.calls.Read(
                    one.Method,
                    one.Method.IsStatic ? [.. given] : [one.Target, .. given],
                    path
                );
                return call is null
                    ? tracer.IsHarmless(new Lambda(one.Target, one.Method), depth + 1)
                    : call is
                      {
                          Steps: null, Changes: false,
                      }
                      && !ReferenceEquals(call, Call.Unreadable);
            }
        }

        private bool AreHarmless(object?[] values)
        {
            foreach (object? value in values)
            {
                if (value is Lambda lambda && !tracer.IsHarmless(lambda, depth + 1))
                    return false;
            }

            return true;
        }

        /// <summary>
        ///     Follows a call that reads or writes a field, or runs a method, through reflection, as if the code
        ///     had named the member. One whose member or arguments nobody knows can't be read, and it returns
        ///     <see langword="null"/> for the rest.
        /// </summary>
        private bool? Reflect(Path path, int at, MethodBase method, object?[] values)
        {
            object? on = values.Length > 1 && values[1] != Unknown ? values[1] : null;

            switch (values.FirstOrDefault())
            {
                case FieldInfo
                {
                    IsStatic: false,
                } field when values.Length == 2 && on is not null:
                    open.Push(path.Push(Load(path, on, field)));
                    return true;

                case FieldInfo
                {
                    IsStatic: false,
                } field when values.Length == 3 && on is not (null or Stub):
                    open.Push(path.Store((on, field), values[2]));
                    return tracer.calls.CanWrite(field);

                // What .NET runs for this depends on how often the field has been read.
                case var _ when method.Name == nameof(FieldInfo.GetValue)
                    && method.DeclaringType!.IsAssignableTo(typeof(FieldInfo)):
                    open.Push(path.Push(Unknown));
                    return true;

                case MethodInfo
                {
                    Name: "Clear",
                } clear when values is [_, not null, null] && SystemCalls.Owns(clear):
                    if (!FollowCall(path.Push(on), at, clear, "callvirt"))
                        return false;

                    open.Push(open.Pop().Push(null));
                    return true;

                case MethodBase looked when method.Name == nameof(MethodBase.GetParameters):
                    open.Push(path.Push(looked.GetParameters()));
                    return true;

                case MethodInfo run when method.Name == nameof(MethodBase.Invoke)
                    && values.Length == 3
                    && HasResult(run)
                    && ItemsOf(path, values[2]) is
                        { } given:
                    // Running it with another number of arguments throws.
                    if (given.Length != run.GetParameters().Length)
                        return true;

                    foreach (object? value in run.IsStatic ? given : given.Prepend(values[1]))
                        path.Push(value);

                    return FollowCall(path, at, run, run.IsVirtual ? "callvirt" : "call");

                default:
                    return method.Name is "SetValue" or "Invoke" ? false : null;
            }
        }

        /// <summary>
        ///     Goes into <paramref name="method"/> and on from each way out of it, and returns whether it can
        ///     be read. When it can't, <paramref name="path"/> is as it was.
        /// </summary>
        private bool Enter(
            Path path,
            MethodBase method,
            object?[] values,
            MethodBase called,
            object? created = null
        )
        {
            if (tracer.Run(method, values, path, depth + 1) is not
                { } ends)
                return false;

            // All that these ends differ in is what they wrote down, and each one costs as much to go on from.
            if (tracer.Shortcuts is not null
                && ends.Count > 1
                && ends.TrueForAll(e => e.Caller == path
                    && Equals(e.Result, ends[0].Result)
                    && SameSteps(e.Steps, path.Steps)
                ))
            {
                ends[0].Memory = ends
                    .Select(e => new Trace(e.Steps, null, e.Memory))
                    .Aggregate((one, other) => one.Or(other))
                    .Memory;
                ends.RemoveRange(1, ends.Count - 1);
            }

            foreach (Path end in ends)
            {
                Path after = ends.Count == 1 ? end.Caller! : end.Caller!.Copy();
                after.Memory = end.Memory;
                after.Steps = end.Steps;
                open.Push(created is not null || HasResult(called) ? after.Push(created ?? end.Result) : after);
            }

            return true;
        }

        /// <summary>
        ///     Goes on as if a call may have run each lambda in <paramref name="values"/>, so that only what
        ///     they write is in doubt, and returns whether none of them takes a step or writes to a variable
        ///     of a call.
        /// </summary>
        private bool MayRun(Path path, object?[] values)
        {
            foreach (object? value in values)
            {
                if (value is not Lambda lambda || tracer.IsHarmless(lambda, depth + 1))
                    continue;

                object?[] given = lambda.Method.GetParameters().Select(_ => Unknown).ToArray();
                if (tracer.Run(lambda.Method, Arguments(lambda, given), path, depth + 1) is not
                    {
                        Count: > 0,
                    } ends
                    || ends.Exists(e => e.Steps.Count > path.Steps.Count || e.Caller != path))
                    return false;

                Trace before = new(path.Steps, null, path.Memory);
                path.Memory = ends.Aggregate(before, (all, e) => all.Or(new Trace(e.Steps, null, e.Memory))).Memory;
            }

            return true;
        }

        /// <summary>
        ///     Returns what <paramref name="lambda"/> returns, and whether it only reads.
        /// </summary>
        private object? Evaluate(Path path, Lambda lambda, object?[] values, out bool pure)
        {
            List<Path>? ends = tracer.Run(lambda.Method, Arguments(lambda, values), path, depth + 1);
            pure = ends is not null;
            object? result = ends?.Count > 0 ? ends[0].Result : Unknown;

            foreach (Path end in ends ?? [])
            {
                pure &= end.OnlyReads(path);
                if (!Equals(end.Result, result))
                    result = Unknown;
            }

            return result;
        }

        /// <summary>
        ///     Moves a loop on by one, or reads where it is.
        /// </summary>
        private bool Step(Path path, Cursor cursor, string call)
        {
            if (!path.Memory.TryGetValue((cursor, nameof(Cursor)), out object? position))
                position = -1;

            // Ways through a call can leave a loop at different places.
            if (position is not int at)
                return false;

            switch (call)
            {
                case "MoveNext":
                    path.Store((cursor, nameof(Cursor)), at + 1);
                    open.Push(path.Push(at + 1 < cursor.Items.Length ? yes : no));
                    return true;

                case "get_Current":
                    open.Push(path.Push(cursor.Items[at]));
                    return true;

                case "Dispose":
                    path.Replace(cursor, null);
                    path.Memory = path.Memory.Remove((cursor, nameof(Cursor)));
                    open.Push(path);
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
                    Type.IsValueType: true, Position: not MACHINE,
                })
                return path.Store(address.Place, Unknown);

            object? was = Load(path, address.Place.Holder, address.Place.Name);

            // Code can take a struct apart and put the same values back.
            if (was is not null && Load(path, was, field) is var had && had != Unknown && Equals(had, value))
                return path;

            Allocation now = Allocate(path, field.DeclaringType, at);
            ImmutableDictionary<(object Holder, object Name), object?>.Builder memory = path.Memory.ToBuilder();

            // What an earlier object from the same place held is still in the memory.
            foreach (FieldInfo old in fieldsOf.GetOrAdd(field.DeclaringType!, FieldsOf))
            {
                memory.Remove((now, old));
                if (was is Blank)
                    memory[(now, old)] = Blank.Of(old.FieldType);
            }

            // The memory often holds hundreds of other fields.
            IEnumerable<object> names = was is Allocation
            {
                Type:
                { } type,
            }
                ? fieldsOf.GetOrAdd(type, FieldsOf)
                : path.Memory.Keys.Where(k => k.Holder.Equals(was)).Select(k => k.Name);

            foreach (object copied in names)
            {
                if (path.Memory.TryGetValue((was!, copied), out object? held))
                    memory[(now, copied)] = held;
            }

            memory[(now, field)] = value;
            path.Memory = memory.ToImmutable();
            return path.Store(address.Place, now);
        }

        private Allocation Allocate(Path path, Type? type, int at)
        {
            Allocation created = new(type, body.Method, at, 0);
            while (path.Holds(created))
                created = created with { Copy = created.Copy + 1 };

            return created;
        }

        private static object?[] Arguments(Lambda lambda, object?[] values)
        {
            return lambda.Method.IsStatic ? values : [lambda.Target, .. values];
        }

        /// <summary>
        ///     Goes both ways from a choice the trace can't make, which rests on the top
        ///     <paramref name="sides"/> values.
        /// </summary>
        private void Choose(Path path, int sides, bool? jumps, int target)
        {
            if (jumps is null && !IsNew(path))
                return;

            for (; sides > 0; sides--)
                path.Pop();

            if (jumps is null)
            {
                Path other = path.Copy();
                other.At++;
                open.Push(other);
            }

            path.At = jumps == false ? path.At + 1 : target;
            open.Push(path);
        }

        /// <summary>
        ///     Goes to the one of <paramref name="targets"/> that the top value picks, or on past them, and
        ///     every way when the trace doesn't know the value.
        /// </summary>
        private void Choose(Path path, int[] targets)
        {
            int? picked = path.Stack[^1] as int?;
            if (picked is null && !IsNew(path))
                return;

            path.Pop();
            path.At = picked >= 0 && picked < targets.Length ? targets[picked.Value] : path.At + 1;
            open.Push(path);

            if (picked is not null)
                return;

            foreach (int way in targets.Distinct())
            {
                Path other = path.Copy();
                other.At = way;
                open.Push(other);
            }
        }

        private bool IsNew(Path path)
        {
            seen ??= new Dictionary<int, List<(int, Path)>>();
            int outline = path.Outline();
            if (!seen.TryGetValue(path.At, out List<(int Outline, Path Path)>? ways))
                seen[path.At] = ways = [];

            foreach ((int other, Path way) in ways)
            {
                if (other == outline && path.Matches(way))
                    return false;
            }

            ways.Add((outline, path.Copy()));
            if (ways.Count > MAX_WAYS)
                tracer.spent = tracer.limit;

            return true;
        }

        /// <summary>
        ///     Runs each <c>finally</c> block between the path and <paramref name="target"/>, innermost first.
        /// </summary>
        private void Leave(Path path, int target)
        {
            int next = target;

            for (int i = body.Finallies.Count - 1; i >= 0; i--)
            {
                if (!Guards(body.Finallies[i], path.At) || Guards(body.Finallies[i], target))
                    continue;

                path.Leaving = path.Leaving.Push(next);
                next = body.Finallies[i].Handler;
            }

            open.Push(path.Leave(next));

            return;

            static bool Guards(Finally block, int at)
            {
                return at >= block.Start && at < block.End;
            }
        }

        /// <summary>
        ///     Returns <paramref name="raw"/> with what each reference in it leads to in its place.
        /// </summary>
        private object?[] Values(Path path, object?[] raw)
        {
            if (!Array.Exists(raw, static v => v is Address))
                return raw;

            object?[] values = new object?[raw.Length];
            for (int i = 0; i < raw.Length; i++)
                values[i] = Value(path, raw[i]);

            return values;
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
            if (path.TryLoad(holder, name, out object? value) || path.Memory.TryGetValue((Anything, name), out value))
            {
                if (tracer is { Shortcuts: { } shortcuts, aside: 0 } && name is FieldInfo written)
                    shortcuts.Read(written);

                return value;
            }

            if (holder is Blank && name is FieldInfo empty)
                return Blank.Of(empty.FieldType);

            if (holder is Stub
                || name is not FieldInfo field
                || (!field.IsStatic && !field.DeclaringType!.IsInstanceOfType(holder)))
                return Unknown;

            if (!tracer.calls.IsCurrent(field, field.IsStatic ? null : holder, path))
                return Unknown;

            value = path.Look(holder, field);
            // What code keeps for the length of a call says nothing about the next one.
            if (value?.GetType() is
                {
                    IsGenericType: true,
                } kept
                && kept.GetGenericTypeDefinition() == typeof(AsyncLocal<>))
                return field.IsStatic ? new Scope(kept, field) : new Stub(kept);

            if (value is not null && SystemCalls.Holds(value.GetType()))
            {
                if (tracer.calls.CanWrite(field))
                    tracer.keepers[value] = (holder, name);
                else if (path.Steps.Count > 0)
                    tracer.sources[value] = (holder, field);
            }

            return value;
        }

        /// <summary>
        ///     Whether what a live collection in <paramref name="values"/> holds may have changed since the
        ///     code took its first step.
        /// </summary>
        private bool MayBeStale(Path path, object?[] values)
        {
            if (path.Steps.TrueForAll(static s => s is PlayedStep))
                return false;

            bool isKnown = false;

            foreach (object? value in values)
            {
                if (value is not IEnumerable or string or object?[])
                    continue;

                isKnown = tracer.sources.TryGetValue(value, out (object Holder, FieldInfo Field) source)
                    && tracer.calls.IsCurrent(source.Field, source.Field.IsStatic ? null : source.Holder, path);
                if (!isKnown)
                    return true;
            }

            return !isKnown;
        }

        /// <summary>
        ///     Whether a jump is taken or a comparison holds, or <see langword="null"/> when the values don't
        ///     say.
        /// </summary>
        private static bool? Test(string test, ReadOnlySpan<object?> sides, bool unsigned)
        {
            if (sides[0] == Unknown || sides[^1] == Unknown)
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

            if ((sides[0] is AnyOf one && sides[1] is not null && one.MayBe(sides[1]!))
                || (sides[1] is AnyOf other && sides[0] is not null && other.MayBe(sides[0]!)))
                return null;

            bool same = sides[0] is not AnyOf
                && (ReferenceEquals(sides[0], sides[1]) || (sides[0] is Stub && sides[0]!.Equals(sides[1])));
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
        ///     An interface doesn't say what the object is.
        /// </summary>
        private static Type? TypeOf(object? value)
        {
            return value switch
            {
                Stub
                {
                    Type.IsInterface: true,
                } => null,
                Stub stub => stub.Type,
                _ => value == Unknown ? null : value?.GetType(),
            };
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

    /// <summary>
    ///     The paths that a search has still to follow, the newest first. Most code has one at a
    ///     time.
    /// </summary>
    private struct Open
    {
        private Path? latest;
        private Stack<Path>? earlier;

        public readonly int Count => (latest is null ? 0 : 1) + (earlier?.Count ?? 0);

        /// <summary>
        ///     Returns where in the code the path is that is furthest back.
        /// </summary>
        public readonly int Nearest()
        {
            int nearest = latest?.At ?? int.MaxValue;
            if (earlier is null)
                return nearest;

            foreach (Path path in earlier)
                nearest = Math.Min(nearest, path.At);

            return nearest;
        }

        public IReadOnlyList<Path> TakeAll()
        {
            List<Path> all = [];
            while (TryPop(out Path? path))
                all.Add(path);

            return all;
        }

        public void Push(Path path)
        {
            if (latest is not null)
                (earlier ??= new Stack<Path>()).Push(latest);

            latest = path;
        }

        public Path Pop()
        {
            return TryPop(out Path? path) ? path : throw new InvalidOperationException("The search has ended.");
        }

        public bool TryPop([NotNullWhen(true)] out Path? path)
        {
            path = latest;
            latest = null;
            return path is not null || earlier?.TryPop(out path) == true;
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
