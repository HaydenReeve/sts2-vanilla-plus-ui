using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using VanillaPlusUI.Core.Code;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class CodeTracerTests
{
    [Fact]
    public void AStepKeepsItsArgumentsAcrossAwaits()
    {
        Assert.Equal(["Hit 6", "Hit 3"], Trace(nameof(Cards.TwoHits)));
    }

    [Fact]
    public void ALoopWithAKnownCountRepeatsItsStep()
    {
        Assert.Equal(["Hit 2", "Hit 2", "Hit 2"], Trace(nameof(Cards.ThreeHits)));
    }

    [Fact]
    public void AChoiceThatChangesNoStepDoesNotMatter()
    {
        Assert.Equal(["Hit 6"], Trace(nameof(Cards.DifferentLooks)));
    }

    [Fact]
    public void AChoiceThatChangesAStepCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.DifferentHits)));
    }

    [Fact]
    public void ALoopWithAnUnknownCountCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.HitsPerCard)));
    }

    [Fact]
    public void AnUnknownCallCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.Mystery)));
    }

    [Fact]
    public void AHelperThatDoesNothingToTheFightIsFollowed()
    {
        Assert.Equal(["Hit 6"], Trace(nameof(Cards.WithHelper)));
    }

    [Fact]
    public void ALambdaThatTakesAStepCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.HitsLater)));
    }

    [Fact]
    public void AGuardThatThrowsDoesNotCount()
    {
        Assert.Equal(["Hit 6"], Trace(nameof(Cards.Guarded)));
    }

    [Fact]
    public void AFinallyBlockRunsAfterItsSteps()
    {
        Assert.Equal(["Hit 6", "Hit 1"], Trace(nameof(Cards.WithFinally)));
    }

    [Fact]
    public void TracingNeverRunsTheCode()
    {
        Trace(nameof(Cards.TwoHits));

        Assert.Equal(0, Cards.Dealt);
    }

    private static IEnumerable<object>? Trace(string card)
    {
        MethodInfo method = typeof(Cards).GetMethod(card, BindingFlags.Static | BindingFlags.Public)!;
        object?[] values = method.GetParameters().Select(_ => CodeTracer.Unknown).ToArray();
        return new CodeTracer(new HitReader()).Trace(method, values);
    }

    /// <summary>Knows only the command that hits.</summary>
    private sealed class HitReader : ICallReader
    {
        public Call? Read(MethodBase method, IReadOnlyList<object?> arguments)
        {
            return method.Name == nameof(Cards.Hit) ? new Call(null, $"Hit {arguments[0]}") : null;
        }
    }

    /// <summary>
    ///     Cards written the way the game writes them.
    /// </summary>
    private static class Cards
    {
        /// <summary>
        ///     The damage dealt, which stays at zero unless some of this code runs.
        /// </summary>
        public static int Dealt { get; private set; }

        public static Task Hit(int damage)
        {
            Dealt += damage;
            return Task.CompletedTask;
        }

        public static async Task TwoHits()
        {
            await Hit(6);
            await Hit(3);
        }

        public static async Task ThreeHits()
        {
            for (int i = 0; i < 3; i++)
                await Hit(2);
        }

        public static async Task DifferentLooks(bool fancy)
        {
            string look = fancy ? "Fancy" : "Plain";
            await Hit(6);
            GC.KeepAlive(look);
        }

        public static async Task DifferentHits(bool strong)
        {
            await Hit(strong ? 9 : 6);
        }

        public static async Task HitsPerCard(int cards)
        {
            for (int i = 0; i < cards; i++)
                await Hit(1);
        }

        public static async Task Mystery()
        {
            await Hit(6);
            Unread();
        }

        public static async Task WithHelper()
        {
            GC.KeepAlive(Helper());
            await Hit(6);
        }

        public static async Task HitsLater()
        {
            Action later = () => Hit(3);
            await Hit(6);
            later();
        }

        public static async Task Guarded(object? target)
        {
            if (target is null)
                throw new InvalidOperationException();

            await Hit(6);
            GC.KeepAlive(target);
        }

        public static async Task WithFinally()
        {
            try
            {
                await Hit(6);
            }
            finally
            {
                await Hit(1);
            }
        }

        private static int Helper()
        {
            return 4;
        }

        private static void Unread()
        {
            Dealt++;
        }
    }
}
