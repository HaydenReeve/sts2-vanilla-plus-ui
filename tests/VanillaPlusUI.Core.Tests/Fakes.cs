using System;
using System.Collections.Generic;
using System.Linq;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Tests
{
    /// <summary>
    /// Plain damage stages: Weak on the dealer cuts damage by a quarter, Slippery caps HP loss at one,
    /// Buffer cancels a hit's HP loss, a summon with "Wall" takes its owner's hits ahead of block, and a summon with "Guard" takes its
    /// owner's unblocked damage.
    /// </summary>
    internal sealed class FakeStages : IDamageStages
    {
        public const string Weak = "Weak";
        public const string Slippery = "Slippery";
        public const string Guard = "Guard";
        public const string Wall = "Wall";
        public const string Buffer = "Buffer";

        public decimal ModifyDamage(DamageRequest request, Ledger ledger)
        {
            bool weak = request.Dealer is { } dealer && ledger[dealer].PowerAmount(Weak) > 0;
            return weak ? Math.Floor(request.Amount * 0.75m) : request.Amount;
        }

        public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger) =>
            ledger.Creatures.FirstOrDefault(c => c.OwnerId == request.Target && c.IsAlive && c.PowerAmount(Wall) > 0)?.Id;

        public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
        {
            CreatureState? guard = ledger.Creatures.FirstOrDefault(c => c.OwnerId == request.Target && c.IsAlive && c.PowerAmount(Guard) > 0);
            return amount > 0m && guard is not null ? guard.Id : request.Target;
        }

        public decimal ModifyHpLost(DamageRequest request, CreatureId receiver, decimal amount, HpLossPhase phase, Ledger ledger, out IReadOnlyList<PowerRef> modifiers)
        {
            modifiers = [];
            if (phase != HpLossPhase.AfterUnblockedRedirect || amount <= 0m)
            {
                return amount;
            }

            if (ledger[receiver].PowerAmount(Buffer) > 0)
            {
                modifiers = [new PowerRef(receiver, Buffer)];
                return 0m;
            }

            return ledger[receiver].PowerAmount(Slippery) > 0 ? Math.Min(amount, 1m) : amount;
        }
    }

    /// <summary>A reader that returns effects for one creature at one step.</summary>
    internal sealed class StepReader : IEffectReader
    {
        private readonly RoundStep _step;
        private readonly CreatureId _actor;
        private readonly Func<Ledger, IEnumerable<ForecastEffect>> _effects;

        public StepReader(RoundStep step, CreatureId actor, Func<Ledger, IEnumerable<ForecastEffect>> effects)
        {
            _step = step;
            _actor = actor;
            _effects = effects;
        }

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger) =>
            step == _step && actor == _actor ? _effects(ledger) : Enumerable.Empty<ForecastEffect>();
    }

    /// <summary>A reactive reader built from a function.</summary>
    internal sealed class LambdaReactor : IReactiveReader
    {
        private readonly Func<LedgerEvent, Ledger, IEnumerable<ForecastEffect>> _react;

        public LambdaReactor(Func<LedgerEvent, Ledger, IEnumerable<ForecastEffect>> react)
        {
            _react = react;
        }

        public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger) => _react(change, ledger);
    }
}
