using System;
using System.Collections.Generic;

namespace DemonsWithin
{
    // One record per actionable miss, identified by the combat step, even if the
    // planner sees it in several windows. Never consulted by the decision code.
    internal sealed class DuelReplyLog
    {
        [Serializable]
        internal sealed class Entry
        {
            public int miss, observed, previous, latencyMs, streak;
            public bool rechecking, eligible, parryLock;
            public bool originalInRange, fistInRange, stepIn, committed;
            public string sample, status;
            public int decision, planId, start, buffer, second, parentPlanId, end;
            public float metres;
            public string original, candidate, gate, actual, source, follow, firstResult, secondResult;
            public int dealt, taken;
        }

        private readonly Queue<Entry> rows = new();
        private Entry pending, current, exchange;
        private int version, hp, ownHp;
        internal int Dropped { get; private set; }
        internal Entry[] Snapshot() => rows.ToArray();

        internal void Reset()
        {
            rows.Clear();
            pending = current = exchange = null;
            Dropped = 0;
        }

        internal void Observe(int step, DuelMissReplies history)
        {
            if (pending != null && pending.miss != history.PendingStep)
            {
                if (history.LastMiss == pending.miss)
                {
                    if (current != null) current.status = "superseded";
                    pending.observed = step;
                    pending.previous = history.PreviousMiss;
                    pending.latencyMs = history.LastStartMs;
                    pending.streak = history.ConsecutiveRush;
                    pending.sample = pending.streak > 0 ? "rush" : "no_early_attack";
                    pending.rechecking = history.Rechecking;
                    pending.parryLock = history.ParryLock;
                    pending.eligible = history.CanPredict;
                    current = history.Read == DuelMissReplies.Pattern.Rush ? pending : null;
                    pending.status = current == null ? "observed" : "open";
                }
                else pending.status = "cancelled";
                pending = null;
            }
            if (current != null && history.LastMiss != current.miss)
            {
                current.status = "expired_or_reset";
                current = null;
            }
            if (pending == null && history.Pending)
            {
                pending = new Entry { miss = history.PendingStep, status = "pending" };
            if (rows.Count >= DuelRecording.ExchangeLimit) { rows.Dequeue(); Dropped++; }
                rows.Enqueue(pending);
            }
        }

        internal void Candidate(int step, float distance, OpponentIntent original, OpponentIntent selected,
            bool inRange, bool originalInRange, bool fistInRange, bool stepIn, bool predicted)
        {
            if (current == null || current.decision != 0 && !predicted) return;
            current.decision = step;
            current.metres = distance;
            current.originalInRange = originalInRange;
            current.fistInRange = fistInRange;
            current.stepIn = stepIn;
            current.original = original.Move.ToString();
            current.candidate = selected.Move.ToString();
            current.gate = predicted ? "double_fist" : current.rechecking ? "recheck" :
                inRange ? "other_in_range" : "approach";
        }

        // Called after RecordStep and before either side applies damage.
        internal void Track(int step, DuelFighter demon, DuelFighter player, int priorVersion,
            OpponentChoice choice, DuelBehaviorExecution behavior, bool threat)
        {
            bool started = priorVersion != demon.ActionVersion && demon.Move?.Attack == true;
            if (exchange != null)
            {
                if (started && exchange.second == 0 && demon.ComboLength == 2 &&
                    behavior.parentPlanId == exchange.planId && demon.Move.name == "Lucy_Fist05_2_Root")
                {
                    exchange.second = step;
                    exchange.parentPlanId = behavior.parentPlanId;
                    version = demon.ActionVersion;
                }
                else if (started) Close(step - 1, "next_attack");
                else if (exchange.second == 0)
                {
                    if (exchange.buffer == 0 && demon.QueuedCombo != null) exchange.buffer = step;
                    if (step == exchange.start + 4)
                        exchange.follow = exchange.buffer > 0 ? "queued" : threat ? "threat" : "not_queued";
                }
            }
            if (!started || current == null || demon.ComboLength > 1) return;
            bool predicted = choice.Tactic == OpponentTactic.ExpectRush ||
                choice.PlanTactic == LlmTacticsPlanner.ReplyBranch;
            if (!predicted && current.actual != null) return;
            current.actual = demon.Move.name;
            current.source = choice.Tactic.ToString();
            current.start = step;
            current.planId = choice.PlanId;
            if (!predicted) return;
            exchange = current;
            current = null;
            exchange.committed = true;
            exchange.status = "executing";
            version = demon.ActionVersion;
            hp = player.Health;
            ownHp = demon.Health;
        }

        internal void Result(int step, DuelFighter demon, DuelFighter player, int strikeVersion,
            StrikeResult strike, bool finished)
        {
            if (exchange == null) return;
            if (strikeVersion == version && strike != StrikeResult.None)
            {
                if (exchange.second == 0) exchange.firstResult = strike.ToString();
                else exchange.secondResult = strike.ToString();
            }
            exchange.dealt = hp - player.Health;
            exchange.taken = ownHp - demon.Health;
            if (finished) Close(step, "finished");
            else if (exchange.taken > 0) Close(step, "hit");
            else if (strike is StrikeResult.Parried or StrikeResult.Mikiri) exchange.status = "countered";
            else if (step - exchange.start >= 64) Close(step, "window_end");
        }

        private void Close(int step, string status)
        {
            if (exchange.status != "countered") exchange.status = status;
            exchange.end = step;
            exchange = null;
        }
    }
}
