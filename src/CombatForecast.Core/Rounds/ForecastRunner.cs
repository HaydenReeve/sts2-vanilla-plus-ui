using System.Collections.Generic;
using System.Linq;
using CombatForecast.Core.Damage;
using CombatForecast.Core.Ledgers;
using CombatForecast.Core.Odds;

namespace CombatForecast.Core.Rounds
{
    /// <summary>
    /// Replays one round step by step over every branch of the forecast, asking the readers what happens at each step.
    /// </summary>
    public sealed class ForecastRunner
    {
        private const int MaxReactionDepth = 8;

        private readonly DamageResolver _resolver;
        private readonly IReadOnlyList<IEffectReader> _readers;
        private readonly IReadOnlyList<IReactiveReader> _reactors;
        private readonly int _maxBranches;

        /// <summary>Creates a runner over the game's damage resolution and the registered readers.</summary>
        public ForecastRunner(DamageResolver resolver, IReadOnlyList<IEffectReader> readers, IReadOnlyList<IReactiveReader> reactors, int maxBranches = 4096)
        {
            _resolver = resolver;
            _readers = readers;
            _reactors = reactors;
            _maxBranches = maxBranches;
        }

        /// <summary>Runs <paramref name="steps"/> from <paramref name="start"/> and returns every outcome with its chance.</summary>
        public ForecastResult Run(Ledger start, IEnumerable<RoundStep> steps)
        {
            var branches = new List<Branch> { new(start, 1d) };
            bool truncated = false;
            foreach (RoundStep step in steps)
            {
                var next = new List<Branch>();
                foreach (Branch branch in branches)
                {
                    List<ForecastEffect> effects = _readers.SelectMany(r => r.Read(step, branch.Ledger)).ToList();
                    next.AddRange(ApplyAll(new List<Branch> { branch }, effects, step, 0));
                }

                branches = Merge(next);
                if (branches.Count > _maxBranches)
                {
                    truncated = true;
                    branches = branches.OrderByDescending(b => b.Probability).Take(_maxBranches).ToList();
                }
            }

            return new ForecastResult(start, branches, truncated);
        }

        private List<Branch> ApplyAll(List<Branch> branches, IEnumerable<ForecastEffect> effects, RoundStep step, int depth)
        {
            List<Branch> current = branches;
            foreach (ForecastEffect effect in effects)
            {
                current = Merge(current.SelectMany(b => Apply(b, effect, step, depth)));
            }

            return current;
        }

        private List<Branch> Apply(Branch branch, ForecastEffect effect, RoundStep step, int depth)
        {
            Ledger ledger = branch.Ledger;
            switch (effect)
            {
                case RandomChoice choice:
                    IReadOnlyList<CreatureId> candidates = choice.Candidates(ledger);
                    if (candidates.Count == 0)
                    {
                        return new List<Branch> { branch };
                    }

                    double share = branch.Probability / candidates.Count;
                    return candidates
                        .SelectMany(c => ApplyAll(new List<Branch> { branch with { Probability = share } }, choice.Then(c), step, depth))
                        .ToList();

                case Deferred deferred:
                    return ApplyAll(new List<Branch> { branch }, deferred.Resolve(ledger), step, depth);
            }

            var events = new List<LedgerEvent>();
            switch (effect)
            {
                case Hit hit:
                    (ledger, IReadOnlyList<LedgerEvent> hitEvents) = _resolver.Resolve(ledger, hit.Request);
                    events.AddRange(hitEvents);
                    break;

                case GainBlock gain when gain.Amount > 0 && ledger[gain.Target].IsAlive:
                    ledger = ledger.With(ledger[gain.Target] with { Block = ledger[gain.Target].Block + gain.Amount });
                    events.Add(new BlockGained(gain.Target, gain.Amount));
                    break;

                case ClearBlock clear when ledger[clear.Target].Block > 0:
                    events.Add(new BlockLost(clear.Target, ledger[clear.Target].Block));
                    ledger = ledger.With(ledger[clear.Target] with { Block = 0 });
                    break;

                case ChangePower change when change.Delta != 0 && ledger[change.Target].IsAlive:
                    ledger = ledger.With(ledger[change.Target].WithPowerDelta(change.PowerId, change.Delta));
                    events.Add(new PowerChanged(change.Target, change.PowerId, change.Delta));
                    break;

                case Kill kill when ledger[kill.Target].IsAlive:
                    (ledger, _) = DamageResolver.LoseHp(ledger, kill.Target, ledger[kill.Target].Hp, null, events);
                    break;
            }

            var applied = new List<Branch> { branch with { Ledger = ledger } };
            if (depth >= MaxReactionDepth || events.Count == 0)
            {
                return applied;
            }

            List<ForecastEffect> reactions = events
                .SelectMany(change => _reactors.SelectMany(r => r.React(change, step, ledger)))
                .ToList();
            return reactions.Count == 0 ? applied : ApplyAll(applied, reactions, step, depth + 1);
        }

        private static List<Branch> Merge(IEnumerable<Branch> branches) =>
            branches
                .GroupBy(b => b.Ledger)
                .Select(g => new Branch(g.Key, g.Sum(b => b.Probability)))
                .ToList();
    }
}
