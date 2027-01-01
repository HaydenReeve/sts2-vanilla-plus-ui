using System;
using System.Reflection;
using System.Threading.Tasks;

using VanillaPlusUI.Core.Code;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class OverrideFinderTests
{
    private readonly OverrideFinder finder = new(typeof(Model).Assembly, [nameof(Model.TurnEnd)], IsHurt);

    [Theory]
    [InlineData(typeof(Hurts))]
    [InlineData(typeof(HurtsLater))]
    [InlineData(typeof(HurtsThroughAHelper))]
    [InlineData(typeof(HurtsInALambda))]
    [InlineData(typeof(HurtsThroughItsBase))]
    [InlineData(typeof(HurtsThroughReflection))]
    public void ATypeWhoseOverrideReachesTheCallMatches(Type type)
    {
        Assert.True(finder.Matches(type));
    }

    [Theory]
    [InlineData(typeof(Model))]
    [InlineData(typeof(OnlyDraws))]
    [InlineData(typeof(HurtsAtAnotherTime))]
    [InlineData(typeof(CallsAStranger))]
    [InlineData(typeof(StopsListening))]
    public void ATypeWhoseOverrideDoesNotReachItDoesNotMatch(Type type)
    {
        Assert.False(finder.Matches(type));
    }

    [Fact]
    public void AModsHelpersInOtherClassesAreFollowed()
    {
        // Seen from the game's side, ToString is the hook, and this assembly is the mod's.
        OverrideFinder mods = new(typeof(object).Assembly, [nameof(ToString)], IsHurt);

        Assert.True(mods.Matches(typeof(ModThatHurts)));
    }

    private static bool IsHurt(MethodBase method)
    {
        return method.DeclaringType == typeof(Command) && method.Name == nameof(Command.Hurt);
    }

    private static class Command
    {
        public static Task Hurt()
        {
            return Task.CompletedTask;
        }

        public static Task Draw()
        {
            return Task.CompletedTask;
        }
    }

    private class Model
    {
        public virtual Task TurnEnd()
        {
            return Task.CompletedTask;
        }

        public virtual Task TurnStart()
        {
            return Task.CompletedTask;
        }
    }

    /// <summary>
    ///     A mod does this to run on more than one version of the game.
    /// </summary>
    private sealed class HurtsThroughReflection : Model
    {
        private static readonly MethodInfo[] found =
            Array.FindAll(typeof(Command).GetMethods(), m => m.Name == nameof(Command.Hurt));

        public override Task TurnEnd()
        {
            return (Task)Array.Find(found, m => m.GetParameters().Length == 0)!.Invoke(null, null)!;
        }
    }

    private sealed class StopsListening : Model
    {
        private static event Func<Task>? Rang;

        public override Task TurnEnd()
        {
            Rang -= OnRang;
            return Task.CompletedTask;
        }

        public override Task TurnStart()
        {
            Rang += OnRang;
            return Rang();
        }

        private Task OnRang()
        {
            return Command.Hurt();
        }
    }

    private sealed class Hurts : Model
    {
        public override Task TurnEnd()
        {
            return Command.Hurt();
        }
    }

    private sealed class HurtsLater : Model
    {
        public override async Task TurnEnd()
        {
            await Command.Draw();
            await Command.Hurt();
        }
    }

    private sealed class HurtsThroughAHelper : Model
    {
        public override Task TurnEnd()
        {
            return Helper();
        }

        private static async Task Helper()
        {
            await Command.Hurt();
        }
    }

    private sealed class HurtsInALambda : Model
    {
        public override Task TurnEnd()
        {
            Func<Task> later = () => Command.Hurt();
            return later();
        }
    }

    private abstract class ModBase : Model
    {
        public sealed override Task TurnEnd()
        {
            return OnTurnEnd();
        }

        protected virtual Task OnTurnEnd()
        {
            return Task.CompletedTask;
        }
    }

    private sealed class HurtsThroughItsBase : ModBase
    {
        protected override Task OnTurnEnd()
        {
            return Command.Hurt();
        }
    }

    private sealed class OnlyDraws : Model
    {
        public override Task TurnEnd()
        {
            return Command.Draw();
        }
    }

    private sealed class HurtsAtAnotherTime : Model
    {
        public override Task TurnStart()
        {
            return Command.Hurt();
        }
    }

    private sealed class CallsAStranger : Model
    {
        public override Task TurnEnd()
        {
            return Stranger.HurtsToo();
        }
    }

    private static class Stranger
    {
        public static Task HurtsToo()
        {
            return Command.Hurt();
        }
    }

    private sealed class ModThatHurts
    {
        public override string ToString()
        {
            _ = Stranger.HurtsToo();
            return "";
        }
    }
}
