using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelMoveReport
    {
        // An attack that was interrupted after a block can teach a short hold.
        // The evidence is the most recent matched segment AND its actual next
        // contact, never the combo asset, queued button, or a future frame.
        private Row CounterLoss(Row current, float dt, out int gap)
        {
            gap = 0;
            if (current == null || current.segment < 2 || string.IsNullOrEmpty(current.asset) ||
                current.firstResult != "Guarded" || current.impacts != 1 || dt <= 0f) return null;
            Row next = null, reply = null;
            for (int i = current.id - 2; i >= 0; --i)
            {
                var old = moves[i];
                if ((current.step - old.step) * dt > 24f) break;
                if (!old.attack) continue;
                if (!old.player)
                {
                    if (old.step < current.step && old.interruptedBy > 0)
                        reply = old;
                    continue;
                }
                if (old.segment == current.segment && old.asset == current.asset)
                {
                    if (old.openingNumber >= current.openingNumber || old.actorVersion == current.actorVersion ||
                        old.firstResult != "Guarded" || old.impacts != 1 || old.firstImpact < old.step ||
                        next == null || next.openingNumber != old.openingNumber || next.segment != old.segment + 1 ||
                        next.firstResult != "Hit" || next.firstDamage <= 0 || next.firstImpact >= current.step ||
                        reply == null || reply.interruptedBy != next.id || reply.step <= old.firstImpact ||
                        reply.step >= next.firstImpact || reply.resolvedAt != next.firstImpact) break;
                    float beat = (next.firstImpact - old.firstImpact) * dt;
                    if (beat is < .18f or > .62f) break;
                    gap = next.firstImpact - old.firstImpact;
                    return next;
                }
                next = old;
            }
            return null;
        }

        private struct BlockRead
        {
            internal Row Row, Evidence;
            internal int Version, Until;
        }

        [System.NonSerialized] private BlockRead blockRead;

        internal void RememberBlock(int step, int guardVersion, int attackerVersion, float dt)
        {
            blockRead = default;
            var block = playerStrike;
            if (block == null || block.actorVersion != attackerVersion || block.firstImpact != step) return;
            var loss = CounterLoss(block, dt, out int gap);
            if (loss == null) return;
            blockRead = new BlockRead { Row = block, Evidence = loss, Version = guardVersion,
                Until = step + gap + Mathf.RoundToInt(.04f / dt) };
        }

        internal bool MaintainBlock(int step, int planId, int contact, int guardVersion, out int reason)
        {
            reason = 0;
            var row = blockRead.Row;
            if (row == null || contact != row.firstImpact || row.impacts != 1 || step > blockRead.Until ||
                guardVersion != blockRead.Version || planId <= 0 || planId > row.id ||
                row.coverLast > 0 && row.coverLast + 1 != step) return false;
            var guard = moves[planId - 1];
            if (guard.used != LlmTacticsPlanner.CoverString || guard.usedAt <= 0 || guard.usedAt > contact ||
                guard.openingNumber != row.openingNumber) return false;
            row.coverLoss = blockRead.Evidence.id;
            row.coverPlan = planId;
            if (row.coverStart == 0) row.coverStart = step;
            row.coverLast = step;
            reason = blockRead.Evidence.firstImpact;
            return true;
        }
    }

    public sealed partial class LlmTacticsPlanner
    {
        internal void RememberBlock(int step, int guardVersion, int attackerVersion, float dt)
        {
            if (PerMove) moveReport?.RememberBlock(step, guardVersion, attackerVersion, dt);
        }

        internal bool MaintainBlock(int step, int planId, int contact, int guardVersion, out int reason)
        {
            reason = 0;
            return PerMove && moveReport != null && moveReport.MaintainBlock(step, planId, contact, guardVersion, out reason);
        }
    }
}
