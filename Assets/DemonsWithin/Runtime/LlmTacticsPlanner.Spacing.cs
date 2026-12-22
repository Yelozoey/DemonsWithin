using UnityEngine;
using Motion = DemonsWithin.DuelFootwork.Motion;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        private struct SpacingRead
        {
            internal int attack, requested, drewAgainst;
            internal Motion current;
            internal float sustained, next;
        }

        private SpacingRead spacing;

        // The attack snapshot is often taken metres before a lunge finishes.
        // Spend at most one additional read on a visible change after the
        // exchange. A prolonged run, idle motion or an existing reply earns none.
        private void ObserveSpacing(int step, float dt, DuelFighter player, DuelFighter demon)
        {
            var h = moveReport.History;
            int attack = h.LastAttackStep;
            if (attack <= 0 || h.LastGroundStep != attack || spacing.requested == attack) return;
            if (spacing.attack != attack)
            {
                spacing.attack = attack;
                spacing.sustained = 0f;
            }
            var direction = DuelFootwork.Measure(player, demon);
            if (direction != spacing.current)
            {
                spacing.current = direction;
                spacing.sustained = 0f;
            }
            if (direction is Motion.Still or Motion.In || windows.Threat || !Mirror.Engaged ||
                !Mirror.AnswerPending || player.Move != null || demon.Move != null || player.IsAirborne || demon.IsAirborne)
            {
                spacing.sustained = 0f;
                return;
            }
            spacing.sustained += dt;
            if (h.Pending.Count != 0 || turns.Count != 0 || fightTime < spacing.next || !CanReadSpacing() ||
                !demon.CanAct || !HasSpace(direction, windows.Approaches)) return;
            float hold = direction == Motion.Guard ? .28f : direction == Motion.Out ? .12f : .16f;
            if (spacing.sustained + .0001f < hold) return;
            h.Pending.Add(new DuelMoveHistory.Start(player, step, attack, direction,
                Mathf.RoundToInt(1000f * spacing.sustained)));
            spacing.requested = attack;
            spacing.next = fightTime + .6f;
        }

        private static bool HasSpace(Motion motion, DuelApproaches options)
        {
            bool backed = motion == Motion.Out;
            if (backed && (options & (DuelApproaches.Blink | DuelApproaches.Close)) == 0) return false;
            // A guard can also be met with a delayed attack. Otherwise
            // present at least two real routes, no forced single-option pick.
            if (motion == Motion.Guard) return (options & DuelApproaches.Draw) != 0;
            if (!backed && (options & (DuelApproaches.Cut | DuelApproaches.Orbit)) == 0) return false;
            int routes = (int)(options & ~DuelApproaches.Draw);
            return (routes & (routes - 1)) != 0;
        }

        private bool CanReadSpacing() =>
            queuedPlan == null && !Mirror.Cadence.Committed && !OwnsReturn &&
            (plan == null || !plan.SequenceReserved && plan.PauseReason == null &&
                plan.Names[0] is not (SequenceEcho or PairEcho or GuardEcho or BeatStep or
                    CoverString or LeaveString or "bait_step" or DuelApproach.Blink or DuelApproach.Draw));

        private bool SpacingCurrent(DuelMoveReport.Row row, DuelFighter player, DuelFighter demon, float sent) =>
            fightTime - sent <= .5f && row.Ticket.Age <= 500 && Mirror.AnswerPending &&
            row.spacingOf == moveReport.History.LastAttackStep && player.ActionVersion == row.actorVersion &&
            !windows.Threat && !demon.IsAirborne && demon.CanAct && demon.Move == null &&
            DuelFootwork.Measure(player, demon) == row.motion && CanReadSpacing();
    }
}
