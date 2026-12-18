using System;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelMoveReport
    {
        // A contact is an event, not a combo segment. Two different uses of
        // the same move must have shown the same spacing. Do not inspect the
        // asset's strike list or count frames towards a future active window.
        internal readonly struct ImpactHistory
        {
            internal readonly Row Earlier, Recent;
            internal readonly int Gap;
            internal bool Learned => Gap > 0;
            internal string Description
            {
                get
                {
                    if (!Learned) return null;
                    string last = (Recent.firstResult, Recent.secondResult) switch {
                        ("Dodged", "Hit") => "上次闪开头一下，后一下挨打。",
                        ("Guarded", "Hit") => "上次挡住头一下，后一下挨打。",
                        ("Hit", "Hit") => "上次两下都挨打。",
                        ("Guarded", "Guarded") => "上次两下都挡住。",
                        ("Hit", _) => "上次只有头一下挨打。",
                        _ => "上次两下都没被直接打中。"
                    };
                    return "同招两次都有两下接触。" + last;
                }
            }
            internal ImpactHistory(Row earlier, Row recent, int gap)
            {
                Earlier = earlier;
                Recent = recent;
                Gap = gap;
            }
        }

        internal ImpactHistory SeenImpacts(string asset, int segment, int step, int since, float delta)
        {
            if (delta <= 0 || segment < 1 || string.IsNullOrEmpty(asset)) return default;
            Row recent = null;
            for (int i = moves.Count - 1; i >= 0; --i)
            {
                var prior = moves[i];
                if (prior.step < since || (step - prior.step) * delta > 24f) break;
                if (!prior.player || !prior.attack || prior.segment != segment || prior.asset != asset) continue;
                if (prior.step >= step) continue;
                // Being interrupted before any impact cannot teach a rhythm.
                if (prior.impacts == 0) continue;
                int span = prior.secondImpact - prior.firstImpact;
                if (prior.impacts != 2 || prior.step > prior.firstImpact ||
                    prior.secondImpact >= step || span * delta < .079f || span * delta > .361f)
                    break;
                if (recent == null)
                {
                    recent = prior;
                    continue;
                }
                int last = recent.secondImpact - recent.firstImpact;
                if (prior.actorVersion == recent.actorVersion || prior.secondImpact >= recent.step ||
                    prior.openingNumber == recent.openingNumber || Math.Abs(span - last) * delta > .061f)
                    break;
                return new ImpactHistory(prior, recent, (span + last + 1) / 2);
            }
            return default;
        }

        internal static void AttachHistory(Row row, ImpactHistory history)
        {
            if (!history.Learned) return;
            row.priorImpact = history.Earlier.id;
            row.latestImpact = history.Recent.id;
            row.expectedGap = history.Gap;
        }

        internal Row VisibleDouble(int start, int version, int step, float latency)
        {
            var row = playerStrike;
            if (row == null || !row.player || !row.attack || row.step != start ||
                row.actorVersion != version || row.impacts != 0 || row.expectedGap <= 0 ||
                row.latestImpact <= 0 || row.latestImpact >= row.id ||
                row.receivedAt <= start || row.receivedAt > step || row.answer?.complete != true ||
                (step - start) * Time.fixedDeltaTime + .0001f < latency) return null;
            return row;
        }

        // A single painful second contact may justify keeping a guard which
        // already blocked the first hit. Never use it to predict an opener,
        // start a defense, or tell the model a beat has repeated twice.
        private bool KeepAfterLoss(Row row, int step, float dt, out int evidence)
        {
            evidence = 0;
            if (row.segment < 2 || string.IsNullOrEmpty(row.asset) ||
                row.defenseSeen <= row.step || row.usedAt != row.defenseSeen || row.usedAt > row.firstImpact ||
                row.used != LlmTacticsPlanner.CoverString || row.defenseVersion != row.actorVersion ||
                row.postureAtDefense >= .72f) return false;

            if (row.repeatGuardSource == 0)
            {
                if (step != row.firstImpact + 1) return false;
                for (int i = row.id - 2; i >= 0; --i)
                {
                    var prior = moves[i];
                    if ((row.step - prior.step) * dt > 24f) return false;
                    if (!prior.player || !prior.attack || prior.asset != row.asset ||
                        prior.segment != row.segment || prior.impacts == 0) continue;

                    // Only the latest completed use can be recalled. A single
                    // touch or a different first contact invalidates the read.
                    float gap = (prior.secondImpact - prior.firstImpact) * dt;
                    if (prior.actorVersion == row.actorVersion || prior.openingNumber >= row.openingNumber ||
                        prior.impacts != 2 || prior.firstImpact < prior.step || prior.secondImpact >= row.step ||
                        prior.firstResult is not ("Guarded" or "Dodged") || prior.secondResult != "Hit" ||
                        prior.secondDamage <= 0 || gap is < .079f or > .361f ||
                        Math.Abs((prior.firstImpact - prior.step) - (row.firstImpact - row.step)) * dt > .061f)
                        return false;
                    row.repeatGuardSource = prior.id;
                    row.repeatGuardFrom = step;
                    break;
                }
                if (row.repeatGuardSource == 0) return false;
            }
            else if (step != row.repeatGuardLast + 1) return false;

            var sample = moves[row.repeatGuardSource - 1];
            if (step - row.firstImpact > sample.secondImpact - sample.firstImpact) return false;
            row.repeatGuardLast = step;
            evidence = sample.secondImpact;
            return true;
        }

        // Continue an existing guard only. A held block can still be broken.
        // The extra time is bounded and a wrong read can cost an opening.
        internal bool ContinueGuard(int version, int step, float dt, out int evidence)
        {
            evidence = 0;
            var row = playerStrike;
            if (row == null || row.actorVersion != version || !(dt > 0) ||
                row.impacts != 1 || row.firstResult != "Guarded" || row.firstImpact >= step ||
                (step - row.firstImpact) * dt > .401f) return false;
            if (row.expectedGap == 0) return KeepAfterLoss(row, step, dt, out evidence);
            if (row.expectedGap < 0 || row.latestImpact <= 0 || row.latestImpact >= row.id ||
                (step - row.firstImpact - row.expectedGap) * dt > .041f) return false;
            if (row.guardReadFrom == 0) row.guardReadFrom = step;
            row.guardReadLast = step;
            evidence = moves[row.latestImpact - 1].secondImpact;
            return true;
        }
    }

    public sealed partial class LlmTacticsPlanner
    {
        internal bool KeepLearnedGuard(int version, int step, float dt, out int evidence)
        {
            evidence = 0;
            return PerMove && moveReport != null && moveReport.ContinueGuard(version, step, dt, out evidence);
        }

        // The fighter can respond to what it can now see, never to a buffered
        // command. Only the current defensive answer can use this earlier gate.
        internal void RecognizedPressure(int step, DuelFighter player, DuelFighter self)
        {
            if (!PerMove || turns.Count == 0) return;
            var turn = turns.Peek();
            var row = turn.Row;
            if (!row.player || !row.attack || row.step >= step || row.actorVersion != player.ActionVersion ||
                row.answer == null || row.selection?.tactic is not (CoverString or LeaveString)) return;
            turns.Dequeue();
            measuring = row;
            AcceptMove(turn, step, player, self);
            measuring = null;
        }

        internal int LiveDefense(int start, int version, int priorContact, int step, float latency)
        {
            int id = StringOrder(priorContact);
            if (id == 0 || moveReport == null || id > moveReport.moves.Count) return 0;
            var row = moveReport.moves[id - 1];
            if (!row.player || !row.attack || row.actorVersion != version || row.step != start ||
                (priorContact == 0 ? row.segment != 1 || row.expectedGap <= 0 : row.segment <= 1) ||
                row.receivedAt == 0 || row.receivedAt > step || row.appliedAt == 0 ||
                row.appliedAt > step || row.usedAt != 0 || row.impacts != 0 ||
                (step - start) * Time.fixedDeltaTime + .0001f < latency) return 0;
            return id;
        }

        // Preparing a reply is a local guard. It does not activate a pending
        // attack, charge it to the model, or bypass the normal release time.
        internal bool PrepareAfterBlock(int start, int version, int step, float latency)
        {
            if (!PerMove) return false;
            var row = moveReport?.VisibleDouble(start, version, step, latency);
            if (row == null || row.segment != 1 || row.usedAt != 0 || row.prepareAt != 0 ||
                row.selection?.tactic is not (PairEcho or "mirror_opener" or "punish_recovery")) return false;
            bool current = row.appliedAt > 0 ? plan?.Id == row.id :
                turns.Count > 0 && turns.Peek().Row == row && row.Ticket.Age < DuelLocalInference.MaxAgeMs;
            var last = moveReport.moves[row.latestImpact - 1];
            if (!current || last.firstResult != "Guarded" || last.secondResult != "Guarded") return false;
            row.prepareAt = step;
            row.prepareDelayMs = Mathf.RoundToInt(1000 * latency);
            return true;
        }

        internal bool RecognizedDouble(int start, int version, int step, float latency) =>
            PerMove && moveReport?.VisibleDouble(start, version, step, latency) != null;

        internal void MarkVisibleDefense(int id, int step, int version, int prior, float latency, string basis,
            bool wide, float posture)
        {
            var row = moveReport.moves[id-1];
            row.defenseSeen = step;
            row.defenseDelayMs = Mathf.RoundToInt(1000 * latency);
            row.defenseVersion = version;
            row.defensePrior = prior;
            row.defenseBasis = basis;
            row.wideDefense = wide;
            row.postureAtDefense = posture;
        }
    }
}
