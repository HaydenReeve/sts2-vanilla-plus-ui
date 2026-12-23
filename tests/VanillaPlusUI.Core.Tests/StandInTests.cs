using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public sealed class StandInTests
{
    /// <summary>
    ///     A Buffer stack takes one whole hit, so with 1 Buffer the first hit of 10 costs 0 HP and spends
    ///     the stack, and the second costs all 10. The method that runs the hit belongs to the game, and
    ///     another mod has made it add 1 to whatever gets through, so the second hit costs 11.
    /// </summary>
    [Fact]
    public void TheGamesOwnMethodSeesTheSpentStackAndKeepsAnotherModsChange()
    {
        FakeRun run = new(new Buffer(1));
        IRun spent = StandIn.For<IRun>(run, nameof(IRun.Listeners), new List<Buffer>());

        Assert.Equal(0m, HpLostToOneHit(run, 10m));
        Assert.Equal(11m, HpLostToOneHit(spent, 10m));
    }

    [Fact]
    public void EveryOtherMemberReachesTheRealObject()
    {
        FakeRun run = new(new Buffer(1));
        IRun standIn = StandIn.For<IRun>(run, nameof(IRun.Listeners), new List<Buffer>());

        standIn.Floor = 7;

        Assert.Equal(7, run.Floor);
        Assert.Equal(8, standIn.NextFloor);
        Assert.Equal("Buffer", standIn.NameOf<Buffer>());
        Assert.True(standIn.TryFind(1, out Buffer? found));
        Assert.Same(run.Listeners(null).Single(), found);
    }

    [Fact]
    public void TheRealObjectsExceptionArrivesUnchanged()
    {
        IRun standIn = StandIn.For<IRun>(new FakeRun(), nameof(IRun.Listeners), new List<Buffer>());

        Assert.Throws<InvalidOperationException>(() => standIn.Fail());
    }

    private static decimal HpLostToOneHit(IRun run, decimal amount)
    {
        decimal lost = run.Listeners(run).Any(b => b.Amount > 0) ? 0m : amount;
        return lost > 0m ? lost + 1m : lost;
    }

    public sealed record Buffer(int Amount);

    public interface IFloors
    {
        int Floor { get; set; }
    }

    public interface IRun : IFloors
    {
        int NextFloor => Floor + 1;

        IEnumerable<Buffer> Listeners(IRun? combat);

        string NameOf<T>();

        bool TryFind(int amount, out Buffer? found);

        void Fail();
    }

    private sealed class FakeRun(params Buffer[] buffers) : IRun
    {
        public int Floor { get; set; }

        public IEnumerable<Buffer> Listeners(IRun? combat)
        {
            return buffers;
        }

        public string NameOf<T>()
        {
            return typeof(T).Name;
        }

        public bool TryFind(int amount, out Buffer? found)
        {
            found = buffers.FirstOrDefault(b => b.Amount == amount);
            return found is not null;
        }

        public void Fail()
        {
            throw new InvalidOperationException();
        }
    }
}
