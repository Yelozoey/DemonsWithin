using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal bool GroundReplyAvailable(int id, int step, out DuelGroundPair pair, out int window)
        {
            window = plan?.Window ?? 0;
            pair = plan?.GroundPair ?? default;
            return id != 0 && plan?.Id == id && CanUseStyle && plan.PauseReason == null &&
                StrategyRemaining >= (pair.Gap + 1) * Time.fixedDeltaTime && Array.IndexOf(plan.Names, PairEcho) >= 0 &&
                pair.From == plan.Lesson.Asset && pair.Current(style.GroundPair, step);
        }

        internal bool GroundReplyActive(int id) => plan?.Id == id && CanUseStyle &&
            plan.PauseReason == null && StrategyRemaining > 0 && plan.GroundPair.Learned;

        internal DuelImitation.Lesson PairLesson => plan?.Lesson ?? default;
        internal bool TrackingPair => plan != null && plan.GroundPair.Learned &&
            !plan.StartedActions.Contains(PairEcho) && Array.IndexOf(plan.Names, PairEcho) >= 0;
        internal DuelGroundPair PairExample => plan?.GroundPair ?? default;

        internal bool WaitingForPairBeat(int step, DuelGroundPair pair) =>
            PerMove && plan?.LiveMove == true && plan.Lesson.Asset == pair.From &&
            moveReport?.WaitForPairBeat(plan.Id, plan.Lesson.Step, pair.Previous, pair.Opener,
                pair.Second, step, Time.fixedDeltaTime) == true;

        internal void NoteGroundReply(int id, int window, int step, DuelGroundPair pair, string stage, string reason = null,
            bool sameOpener = false) =>
            Log(stage, step, id, window, PairEcho, reason, "read_style",
                pattern: new Sample { opener = pair.From.name, clip = pair.To.name },
                evidence: new[] { pair.Previous, pair.Opener, pair.Second }, basis: "two_ground_links",
                before: stage == "pair_opened" ? sameOpener ? "same_opener" : "changed_opener" : null);
    }

    public sealed partial class DuelFighter
    {
        // Recheck the live action graph now. There is no stored command waiting to fire
        // after a defense, stagger or interrupted opener. The normal Step still executes it.
        internal bool ResolvePair(DuelGroundPair pair, float distance, out float window)
        {
            window = 0;
            if (!styleChain || ActiveAttackStyle?.Ground != pair.From || Move != pair.From ||
                comboInput != DuelAction.None || PrimaryCombo == null || ComboLength != 1 ||
                Phase is not (FighterPhase.Active or FighterPhase.Recovery) ||
                strikeResult != pair.Contact || distance > pair.To.Reach + .12f) return false;
            int frame = Mathf.FloorToInt(ActionFrame);
            var link = PrimaryCombo.Resolve(Move, pair.Route, frame, frame, strikeResult, out _,
                roundRules.GroundComboWindowScale);
            if (link == null || link.To != pair.To || !CanBeginInSpace(pair.To)) return false;
            window = (link.RuntimeCloseFrame(roundRules.GroundComboWindowScale) - ActionFrame) / Move.Rate;
            return window > 0;
        }
    }

    public sealed partial class DuelOpponent
    {
        private DuelGroundPair pairCandidate, pendingPair;
        private bool sameCandidate;
        internal bool SamePairOpener { get; private set; }
        private int nextPairWindow, pairWindow, pairOwner, pairStarted, pairVersion, spentExample;
        internal DuelGroundPair PlayedPair { get; private set; }
        internal int PlayedPairAt { get; private set; }

        private void ResetPairs()
        {
            pairCandidate = pendingPair = PlayedPair = default;
            sameCandidate = SamePairOpener = false;
            nextPairWindow = pairWindow = pairOwner = pairStarted = pairVersion = spentExample = PlayedPairAt = 0;
        }

        private bool TryPair(int planId, int step, DuelFighter player, float distance, OpponentIntent original,
            out OpponentIntent attack)
        {
            attack = default;
            if (!Imitating || !CopyOpeners || Mirror == null || Mirror.Limit < 2 ||
                !Tactics.GroundReplyAvailable(planId, step, out var pair, out int window) ||
                pair.Second <= spentExample || player.IsAirborne ||
                player.Phase == FighterPhase.Guard) return false;
            var opener = MatchingProbe(pair.From);
            if (opener.Move != DuelTacticMove.GroundChain || AttackAsset(opener) != pair.From ||
                !CanStrike(opener, distance)) return false;
            if (Tactics.WaitingForPairBeat(step, pair))
            {
                // This can be just one simulation tick, too short to start
                // walking. Keep the current step together. A feint can still
                // spend this whole unprotected opportunity.
                Tactics.NoteActionCheck(step, LlmTacticsPlanner.PairEcho, "waiting_for_demonstrated_beat");
                attack = KeepBeatMotion(fighter.WantsMovement, fighter.Movement, fighter.Gait);
                return true;
            }
            sameCandidate = AttackAsset(original) == pair.From;
            Tactics.NoteActionCheck(step, LlmTacticsPlanner.PairEcho, sameCandidate ? "same_opener_timed_link" : "changed_opener");
            pairCandidate = pair;
            nextPairWindow = window;
            attack = opener.WithPlan(planId, LlmTacticsPlanner.PairEcho);
            return true;
        }

        internal static OpponentIntent KeepBeatMotion(bool moving, Vector2 velocity, DuelGait gait) =>
            !moving || velocity.sqrMagnitude <= .01f ? default :
                new OpponentIntent(DuelTacticMove.Circle, Vector2.ClampMagnitude(velocity, 1f), gait: gait);

        private void CheckPairOpportunity(int step, DuelFighter player, float distance, bool threat, bool holding)
        {
            if (!llmMode || !Tactics.TrackingPair) return;
            var pair = Tactics.PairExample;
            string state = !Imitating || !CopyOpeners ? "disabled" :
                spentExample >= pair.Second ? "already_played" :
                !pair.Current(Imitation.GroundPair, step) ? "lesson_changed" :
                Tactics.StrategyRemaining < (pair.Gap + 1) * Time.fixedDeltaTime ? "short_window" :
                Tactics.PauseReason != null ? "paused" :
                !fighter.CanAct || fighter.IsAirborne ? "already_committed" :
                threat ? "visible_threat" : holding ? "no_response_due" :
                Mirror == null || Mirror.Limit < 2 ? "single_opener" :
                wait > 0f ? "cooldown" : player.IsAirborne ? "airborne" :
                player.Phase == FighterPhase.Guard ? "guarding" :
                !CanStrike(MatchingProbe(pair.From), distance) ? "out_of_reach" : "available";
            Tactics.NoteActionCheck(step, LlmTacticsPlanner.PairEcho, state);
        }

        internal void CancelPair(int step, string reason)
        {
            if (pairOwner == 0) return;
            Tactics.NoteGroundReply(pairOwner, pairWindow, step, pendingPair, "pair_cancelled", reason);
            Tactics.ReserveFollowup(pairOwner, false);
            pairOwner = 0;
            pendingPair = default;
        }

        private bool PlayPair(int step, DuelFighter target, float distance, bool threat, bool holding,
            out OpponentIntent intent)
        {
            intent = default;
            if (pairOwner == 0) return false;
            int age = step - pairStarted;
            // Emergency defense has already had its chance. A transient windup while the
            // fighter is locked in the first swing may itself be interrupted by that swing.
            // Recheck it when it would actually be time to start the second move.
            string block = fighter.Move != pendingPair.From || fighter.ActionVersion != pairVersion ? "opener_interrupted" :
                !llmMode || !Tactics.GroundReplyActive(pairOwner) ? "plan_changed" :
                !Imitating || !pendingPair.Current(Imitation.GroundPair, step) ? "lesson_changed" :
                threat && age >= pendingPair.Gap ? "visible_threat" : holding ? "waiting" :
                target.IsAirborne || target.Phase is FighterPhase.Dodge or FighterPhase.Down ? "lost_target" :
                fighter.CurrentStrikeResult != StrikeResult.None && fighter.CurrentStrikeResult != pendingPair.Contact
                    ? "different_contact" : null;
            if (block != null)
            {
                CancelPair(step, block);
                return false;
            }
            if (age < pendingPair.Gap) return true;
            if (age != pendingPair.Gap || !fighter.ResolvePair(pendingPair, distance, out float window))
            {
                CancelPair(step, "link_unavailable");
                return false;
            }
            intent = new OpponentIntent(DuelTacticMove.GroundChain, action: pendingPair.Route,
                planId: pairOwner, planTactic: LlmTacticsPlanner.PairEcho, branchTarget: pendingPair.To,
                branchReason: "demonstrated_pair", branchDistance: distance, branchWindow: window,
                exampleStep: pendingPair.Second);
            return true;
        }

        private void RecordPair(OpponentIntent intent, int step, bool started, bool branchStarted)
        {
            if (started) SamePairOpener = false;
            if (pairOwner != 0 && (started || intent.BranchReason == "demonstrated_pair"))
            {
                if (branchStarted && intent.PlanId == pairOwner && intent.BranchReason == "demonstrated_pair" &&
                    fighter.Move == pendingPair.To && fighter.ComboLength == 2 && ContinuationExample == pendingPair.Second)
                {
                    Tactics.NoteGroundReply(pairOwner, pairWindow, step, pendingPair, "pair_completed");
                    Tactics.ReserveFollowup(pairOwner, false);
                    PlayedPair = pendingPair;
                    PlayedPairAt = step;
                    pendingPair = default;
                    pairOwner = 0;
                }
                else CancelPair(step, "execution_changed");
            }
            if (!started || !pairCandidate.Learned || intent.PlanTactic != LlmTacticsPlanner.PairEcho ||
                !fighter.IsGroundOpener || fighter.Move != pairCandidate.From || LastChoice.PlanId != intent.PlanId) return;
            pendingPair = pairCandidate;
            pairOwner = intent.PlanId;
            Tactics.ReserveFollowup(pairOwner, true);
            pairWindow = nextPairWindow;
            pairStarted = step;
            pairVersion = fighter.ActionVersion;
            spentExample = pendingPair.Second;
            SamePairOpener = sameCandidate;
            Tactics.NoteGroundReply(pairOwner, pairWindow, step, pendingPair, "pair_opened", sameOpener: sameCandidate);
        }
    }
}
