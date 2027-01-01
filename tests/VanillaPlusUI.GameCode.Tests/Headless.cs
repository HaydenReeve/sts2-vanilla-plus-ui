using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;
using MegaCrit.Sts2.Core.TestSupport;

using Logger = MegaCrit.Sts2.Core.Logging.Logger;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Prepares the game's code to run in the test process, with no engine, window, or save. It turns
///     on the game's own test mode and replaces only what asks the engine, the text files, or the
///     saves.
/// </summary>
internal static class Headless
{
    private static readonly Harmony harmony = new("VanillaPlusUI.GameCode.Tests");

    // The engine's table keeps only the address, so this field keeps the function alive.
    private static readonly EngineCall nothing = () => 0;

    private static readonly NAudioManager silence
        = (NAudioManager)RuntimeHelpers.GetUninitializedObject(typeof(NAudioManager));

    private static readonly SceneTree tree = (SceneTree)RuntimeHelpers.GetUninitializedObject(typeof(SceneTree));

    private static readonly SceneTreeTimer timer
        = (SceneTreeTimer)RuntimeHelpers.GetUninitializedObject(typeof(SceneTreeTimer));

    /// <summary>
    ///     What waits for a timer of the engine's.
    /// </summary>
    private static readonly List<Action> waiting = [];

    private static readonly SaveManager noSave
        = (SaveManager)RuntimeHelpers.GetUninitializedObject(typeof(SaveManager));

    private static readonly ProgressState noProgress
        = (ProgressState)RuntimeHelpers.GetUninitializedObject(typeof(ProgressState));

    /// <summary>
    ///     What the game has logged as a warning or an error since <see cref="Start"/>.
    /// </summary>
    public static ConcurrentQueue<string> Problems { get; } = [];

    static Headless()
    {
        TestMode.IsOn = true;

        FillEngine();
        // The engine's classes refuse to load when a method has no address, or to call one on no object.
        Replace(AccessTools.Method(typeof(GodotObject), "ClassDB_get_method_with_compatibility"), nameof(AnyMethod));
        Replace(AccessTools.Method("Godot.NativeInterop.ExceptionUtils:ThrowIfNullPtr"), nameof(Nothing));
        Replace(AccessTools.Method(typeof(Engine), nameof(Engine.GetMainLoop)), nameof(Tree));
        Replace(AccessTools.Method(typeof(SceneTree), "add_ProcessFrame"), nameof(Nothing));
        Replace(AccessTools.Method(typeof(SceneTree), "remove_ProcessFrame"), nameof(Nothing));
        Replace(AccessTools.Method(typeof(SceneTree), nameof(SceneTree.CreateTimer)), nameof(Timer));
        Replace(AccessTools.Method(typeof(SceneTreeTimer), "add_Timeout"), nameof(Wait));
        Replace(AccessTools.Method(typeof(NCard), nameof(NCard.UpdateVisuals)), nameof(Nothing));
        Replace(AccessTools.Method(typeof(Logger), "GetIsRunningFromGodotEditor"), nameof(No));
        Replace(AccessTools.Method(typeof(ConsoleLogPrinter), nameof(ConsoleLogPrinter.Print)), nameof(Print));
        Replace(AccessTools.Method(typeof(PeerVersionInfo), nameof(PeerVersionInfo.LocalDefault)), nameof(NoVersion));
        Replace(
            AccessTools.PropertyGetter(typeof(ReflectionHelper), nameof(ReflectionHelper.ModTypes)),
            nameof(NoTypes)
        );
        Replace(AccessTools.Method(typeof(GodotFileIo), nameof(GodotFileIo.FileExists)), nameof(No));
        Replace(AccessTools.PropertyGetter(typeof(SaveManager), nameof(SaveManager.PrefsSave)), nameof(Preferences));
        Replace(AccessTools.PropertyGetter(typeof(SaveManager), nameof(SaveManager.Progress)), nameof(Progress));
        Replace(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SeenFtue)), nameof(Yes));
        Replace(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.MarkRelicAsSeen)), nameof(Nothing));

        Replace(AccessTools.PropertyGetter(typeof(NAudioManager), nameof(NAudioManager.Instance)), nameof(Silence));

        foreach (MethodInfo play in AccessTools.GetDeclaredMethods(typeof(NAudioManager)))
        {
            if (play.Name == nameof(NAudioManager.PlayOneShot))
                Replace(play, nameof(Nothing));
        }

        foreach (MethodInfo text in AccessTools.GetDeclaredMethods(typeof(LocString)))
        {
            if (text.Name is nameof(LocString.GetFormattedText) or nameof(LocString.GetRawText))
                Replace(text, nameof(NoText));
            else if (text.Name == nameof(LocString.Exists))
                Replace(text, nameof(Yes));
        }

        SaveManager.MockInstanceForTesting(noSave);
        CardSelectorStack.SetTestSelector(new FirstCards());
        ModelDb.Init(
            typeof(AbstractModel)
                .Assembly.GetTypes()
                .Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(AbstractModel)))
                .ToArray()
        );
        foreach (Type added in ModdedPowerTests
                     .Added.Concat(RuleTests.Added)
                     .Concat(RuleGiftTests.Added)
                     .Concat(ModdedCardTests.Added)
                     .Concat(PartyTests.Added)
                     .Concat(PowerAnswerTests.Added)
                     .Concat(CardPowerTests.Added)
                     .Concat(HoveredCardTests.Added)
                     .Concat(ModdedRelicTests.Added)
                     .Concat(ReplayTests.Added)
                     .Concat(WaningPowerTests.Added)
                     .Concat(ModdedAnswerTests.Added)
                     .Concat(HiddenCodeTests.Added)
                     .Concat(PlayerHpTests.Added)
                     .Append(CostTests.Added)
                     .Append(MismatchTests.Added))
            ModelDb.Inject(added);

        AssemblyInfo.Init();
        ModelIdSerializationCache.Init();
        ModelDb.InitIds();
        OtherMod.Load(harmony);
    }

    /// <summary>
    ///     Prepares the game the first time, and forgets what it has logged.
    /// </summary>
    public static void Start()
    {
        Problems.Clear();
        waiting.Clear();
    }

    /// <summary>
    ///     Runs what waits for a timer, as if its time had passed.
    /// </summary>
    public static void EndTimers()
    {
        List<Action> due = [.. waiting];
        waiting.Clear();
        due.ForEach(a => a());
    }

    /// <summary>
    ///     Points every call into the engine at a function that does nothing and returns zero.
    /// </summary>
    private static void FillEngine()
    {
        Type engine = typeof(StringName).Assembly.GetType("Godot.NativeInterop.NativeFuncs")!;
        MethodInfo initialize = AccessTools.Method(engine, "Initialize");
        int size = Marshal.SizeOf(AccessTools.Field(engine, "_unmanagedCallbacks").FieldType);
        nint table = Marshal.AllocHGlobal(size);
        for (int offset = 0; offset < size; offset += nint.Size)
            Marshal.WriteIntPtr(table, offset, Marshal.GetFunctionPointerForDelegate(nothing));

        initialize.Invoke(null, [table, size]);
        Marshal.FreeHGlobal(table);
    }

    private static void Replace(MethodInfo original, string replacement)
    {
        harmony.Patch(original, new HarmonyMethod(typeof(Headless), replacement));
    }

    private static bool Nothing()
    {
        return false;
    }

    private static bool AnyMethod(out nint __result)
    {
        __result = 1;
        return false;
    }

    private static bool Yes(out bool __result)
    {
        __result = true;
        return false;
    }

    private static bool No(out bool __result)
    {
        __result = false;
        return false;
    }

    private static bool NoText(out string __result)
    {
        __result = string.Empty;
        return false;
    }

    private static bool NoTypes(out Type[] __result)
    {
        __result = [];
        return false;
    }

    private static bool NoVersion(out PeerVersionInfo __result)
    {
        __result = new PeerVersionInfo { version = string.Empty };
        return false;
    }

    private static bool Preferences(out PrefsSave __result)
    {
        __result = new PrefsSave { FastMode = FastModeType.Instant };
        return false;
    }

    private static bool Progress(out ProgressState __result)
    {
        __result = noProgress;
        return false;
    }

    private static bool Silence(out NAudioManager __result)
    {
        __result = silence;
        return false;
    }

    private static bool Tree(out MainLoop __result)
    {
        __result = tree;
        return false;
    }

    private static bool Timer(out SceneTreeTimer __result)
    {
        __result = timer;
        return false;
    }

    private static bool Wait(Action value)
    {
        waiting.Add(value);
        return false;
    }

    private static bool Print(LogLevel logLevel, string text)
    {
        if (logLevel >= LogLevel.Warn)
            Problems.Enqueue(text);

        return false;
    }

    private delegate nint EngineCall();

    /// <summary>
    ///     Picks the first cards on offer, as many as the choice needs and at least one.
    /// </summary>
    private sealed class FirstCards : ICardSelector
    {
        public Task<IEnumerable<CardModel>> GetSelectedCards(
            IEnumerable<CardModel> options,
            int minSelect,
            int maxSelect
        )
        {
            int count = Math.Max(minSelect, Math.Min(1, maxSelect));
            return Task.FromResult<IEnumerable<CardModel>>(options.Take(count).ToList());
        }

        public CardRewardSelection GetSelectedCardReward(
            IReadOnlyList<CardCreationResult> options,
            IReadOnlyList<CardRewardAlternative> alternatives
        )
        {
            throw new NotSupportedException();
        }
    }
}
