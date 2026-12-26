using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using VanillaPlusUI.Core.Frames;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Reads static fields without setting up a class on a background thread. .NET runs the static
///     constructor of a class on the first thread that reads a field of it, and one from the game or a
///     mod can count on the main thread.
/// </summary>
public static class StaticFields
{
    private static readonly ConcurrentDictionary<Type, TaskCompletionSource> classes = new();
    private static readonly ConcurrentQueue<Type> waiting = new();

    [ThreadStatic]
    private static bool inBackground;

    /// <summary>
    ///     Runs <paramref name="work"/>, which waits for <see cref="SetUp"/> wherever it reads from a
    ///     class for the first time.
    /// </summary>
    public static void InBackground(Action work)
    {
#if DEBUG || UAT
        BackgroundTime.Enter();
#endif
        inBackground = true;

        try
        {
            work();
        }
        finally
        {
            inBackground = false;
#if DEBUG || UAT
            BackgroundTime.Exit();
#endif
        }
    }

    /// <summary>
    ///     Sets up the classes that the background work waits for. Call it on the main thread, each frame
    ///     that such work goes on.
    /// </summary>
    public static void SetUp()
    {
        while (waiting.TryDequeue(out Type? type))
        {
            try
            {
                RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            }
            catch (TypeInitializationException)
            {
                // Whoever reads the field meets the same error, where it can be handled.
            }

            classes[type].SetResult();
        }
    }

    /// <summary>
    ///     Returns what the static <paramref name="field"/> holds.
    /// </summary>
    public static object? Read(FieldInfo field)
    {
        if (inBackground
            && field is
            {
                IsLiteral: false,
                DeclaringType:
                {
                    TypeInitializer: not null,
                } type,
            })
            WaitFor(type);

        return field.GetValue(null);
    }

    private static void WaitFor(Type type)
    {
        TaskCompletionSource own = new();
        TaskCompletionSource ready = classes.GetOrAdd(type, own);
        if (ready == own)
            waiting.Enqueue(type);

#if DEBUG || UAT
        // A wait for the main thread isn't work.
        BackgroundTime.Exit();
#endif
        ready.Task.Wait();
#if DEBUG || UAT
        BackgroundTime.Enter();
#endif
    }
}
