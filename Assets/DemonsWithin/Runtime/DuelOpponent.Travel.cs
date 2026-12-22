using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelOpponent
    {
        private Vector3 travelAxis;
        private int priorDetours;
        private bool priorLocomotion;

        // Called only after confirmed defense, learned beats, committed
        // strings and probes. A movement order cannot cancel any of them.
        private bool PlannedTravel(DuelFighter player, float distance, bool threat, bool ready,
            bool holding, bool echoGuard, int step, out OpponentIntent result)
        {
            result = default;
            var travel = Tactics.Travel;
            if (travel == null || Tactics.PauseReason != null || Tactics.StrategyRemaining <= 0f) return false;
            string name = travel.tactic;
            bool orbit = name == DuelApproach.Orbit;
            if (threat) return Wait("entry_reacting");
            if (!ready || fighter.Move != null || fighter.IsAirborne || player.IsAirborne)
                return Wait("fighter_committed");
            if (Mirror?.Engaged != true) return Finish("Player disengaged");
            if (echoGuard || guardRelease > 0 && fighter.Phase == FighterPhase.Guard ||
                orbit && holding && !fighter.WantsMovement && mirror.CheckingGuard)
                return Wait("entry_observe");
            // A lateral read may accompany a quiet beat, never spend an
            // attack the mirror doesn't owe. No closing, feint or blink then.
            if (holding && !orbit) return Wait("entry_mirror");
            if (armedRoute.PlanId != 0 || pendingBranch.BranchTarget != null) return Wait("entry_occupied");
            if (travel.Stall >= .32f) return Finish("entry_blocked");
            var style = Imitating ? Mirror.Strides : default;
            float elapsed = travel.Elapsed;
            if (name is DuelApproach.Cut or DuelApproach.Close)
            {
                // A learned opener can have more reach than today's attack.
                // Keep steering through the last few centimetres in that case.
                float stop = Mathf.Clamp(style.OpenerRange, 1.34f, 1.84f);
                bool strike = false;
                if (distance <= 2.08f)
                {
                    var approach = Baseline(distance, player);
                    var move = AttackAsset(approach);
                    if (move != null) stop = Mathf.Min(stop, Mathf.Max(1.34f, StrikeLimit(move)));
                    strike = wait <= 0f && CanStrike(approach, distance);
                }
                if (elapsed >= 1.65f) return Finish("entry_timeout");
                if (distance <= stop || strike)
                {
                    // Copy a demonstrated hesitation only after actually
                    // arriving. An incoming threat has already taken priority.
                    float rest = Mathf.Min(style.PreAttackRest, steering.SetupPause);
                    if (!strike || travel.moved < .10f || style.EntryWeight < .66f || rest < .08f ||
                        travel.setupSeconds + .0001f >= rest || travel.pauses > 0 ||
                        player.Phase != FighterPhase.Ready || player.ObservedWalk.sqrMagnitude > 1.44f)
                        return Finish("entry_arrived");
                    result = new OpponentIntent(DuelTacticMove.Chase);
                }
                else
                {
                    if (!DuelApproach.Fits(name, distance, stop)) return Finish("entry_changed");
                    DuelGait gait = distance > 3.35f ? DuelGait.Sprint : distance > 2.10f ? DuelGait.Run : DuelGait.Walk;
                    result = new OpponentIntent(DuelTacticMove.Chase, Vector2.up, gait: gait);
                }
            }
            else if (orbit)
            {
                if (!DuelApproach.Fits(name, distance)) return Finish("entry_changed");
                float duration = Mathf.Clamp(style.Stride + style.Pause * .40f - .25f * style.Advance, .62f, 2.95f);
                if (elapsed >= duration) return Finish("entry_orbited");
                float left = Mathf.Min(duration - elapsed, Tactics.StrategyRemaining);
                float ease = Mathf.SmoothStep(.44f, 1f, left / Mathf.Clamp(.16f + style.Pause * .30f, .15f, .34f));
                result = new OpponentIntent(DuelTacticMove.Circle, Vector2.right * ease, gait:
                    style.Runs > .73f && style.Pace > .72f ? DuelGait.Run : DuelGait.Walk);
            }
            else if (name == DuelApproach.Draw)
            {
                if (elapsed >= .64f || travel.backward >= .52f) return Finish("entry_drawn");
                if (distance > 3.15f) return Finish("entry_changed");
                // A short press, a release, then an actual backstep. The
                // release spends combat time but earns no travelled distance.
                if (travel.DrawBack <= 0f && (distance < 1.53f || elapsed >= .16f || travel.forward >= .26f))
                    travel.DrawBack = elapsed + Mathf.Clamp(style.Pause * .45f, .04f, .12f);
                if (travel.DrawBack > 0f && elapsed < travel.DrawBack)
                    result = new OpponentIntent(DuelTacticMove.Retreat);
                else if (travel.DrawBack > 0f)
                    result = new OpponentIntent(DuelTacticMove.Retreat, Vector2.down * .68f);
                else
                    result = new OpponentIntent(DuelTacticMove.Chase, Vector2.up * .58f);
            }
            else return false;
            result = result.WithPlan(travel.planId, name);
            if (TraceEnabled) Decision.tactic = name;
            travelAxis = Vector3.ProjectOnPlane(player.transform.position - fighter.transform.position, Vector3.up).normalized;
            priorDetours = Thumb.Detours;
            priorLocomotion = fighter.WantsMovement && fighter.ActualVelocity.sqrMagnitude > .04f;
            return true;

            bool Wait(string reason)
            {
                Tactics.WaitForTravel(step, reason);
                return false;
            }
            bool Finish(string reason)
            {
                Tactics.FinishTravel(travel.planId, step, reason);
                return false;
            }
        }

        internal void MeasureTravel(DuelFighter player, OpponentIntent intent, int step, float dt)
        {
            var travel = Tactics.Travel;
            if (travel == null) return;
            if (intent.PlanId != travel.planId || intent.PlanTactic != travel.tactic)
            {
                if (Tactics.PauseReason == null && travel.wait == null)
                    Tactics.WaitForTravel(step, LiveTree.Threat ? "entry_reacting" : "entry_occupied");
                return;
            }
            Vector3 actual = fighter.WantsMovement ? fighter.ActualVelocity : Vector3.zero;
            Vector2 velocity = new(Vector3.Dot(actual, Vector3.Cross(Vector3.up, travelAxis)),
                Vector3.Dot(actual, travelAxis));
            float gap = Vector3.ProjectOnPlane(player.transform.position - fighter.transform.position, Vector3.up).magnitude;
            int turns = Mathf.Max(0, Thumb.Detours - priorDetours);
            if (turns > 0 && travel.side != 0) Thumb.Outcome(travel.side, -.65f);
            bool moved = travel.Sample(step, dt, intent.Movement, velocity, LiveTree.Distance, gap, priorLocomotion, turns);
            if (moved) travel.wait = null;
            else if (intent.Movement.sqrMagnitude > .01f)
                travel.wait = travel.Stall >= .14f ? "entry_blocked" : "entry_turn";
        }
    }
}
