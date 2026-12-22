using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelOpponent
    {
        [SerializeField, InspectorName("强攻模式")]
        [Tooltip("玩家出手后主动保持压力。开启后仍保留识别延迟、动作硬直和真实命中判定。")]
        private bool pressureDuel;
        internal bool PressureDuel { get => pressureDuel; set => pressureDuel = value; }
        private bool Pressing => pressureDuel && TakesInitiative && challenged;

        // A round owns one invitation. Switching the brain or turning imitation
        // off and on must never replenish it. Actual attacks close it on either side.
        private bool exchanged, invitationEnded, challenged;
        private int riposteVersion = -1;
        private float liftTime;
        private float watching, approaching;
        internal const string Invitation = "opening_probe";
        internal const string Riposte = "perfect_reply";
        internal const string RiposteLift = "riposte_launch";
        internal bool Offering => !exchanged && !invitationEnded && approaching > 0f && TakesInitiative;
        private bool TakesInitiative => Imitating && Mirror != null
#if UNITY_EDITOR_WIN
            && !PreviousDefense
#endif
            ;

        internal void RecordOpening(DuelFighter player, StrikeResult contact)
        {
            if (contact == StrikeResult.None || Mirror == null) return;
            float gap = TakesInitiative ? Vector3.ProjectOnPlane(
                player.transform.position - fighter.transform.position, Vector3.up).magnitude : float.PositiveInfinity;
            mirror.Cadence.Contact(player.ActionVersion, contact, gap);
        }

        private void ResetInitiative()
        {
            exchanged = invitationEnded = challenged = false;
            riposteVersion = -1;
            liftTime = 0f;
            watching = approaching = 0f;
        }

        private void ObserveExchange(DuelFighter player, float delta, StrikeResult contact, StrikeResult reply)
        {
            if (fighter.Move != null || player.Move != null) exchanged = true;
            if (!TakesInitiative) return;
            // A confirmed attack is needed to leave the quiet opening.
            // No trigger on a button press, queued move or predicted contact.
            if (contact != StrikeResult.None && player.Move != null) challenged = true;
            if (Pressing)
            {
                liftTime = Mathf.Max(0f, liftTime - delta);
                if (reply == StrikeResult.Hit && LastChoice.PlanTactic == Riposte &&
                    fighter.Move?.Action == DuelAction.Quick)
                {
                    riposteVersion = fighter.ActionVersion;
                    liftTime = .94f;
                }
                if (contact == StrikeResult.Hit || fighter.Phase is FighterPhase.Stagger or FighterPhase.Broken ||
                    fighter.IsAirborne || fighter.Move != null && fighter.ActionVersion != riposteVersion)
                    liftTime = 0f;
            }
            // Once a blow has actually landed or met our defense, the previous
            // voluntary pause shouldn't consume the opening after hit recovery.
            if (contact is StrikeResult.Hit or StrikeResult.Guarded or StrikeResult.Dodged &&
                player.Move is { Space: ActionSpace.Ground, IsThrust: false } && !fighter.IsAirborne)
                wait = Mathf.Min(wait, .14f);
            if (!exchanged)
            {
                watching += delta;
                if (approaching > 0f) approaching += delta;
            }
        }

        // A late read leaves room for a spot dodge only if that existing clip
        // would already protect us at the estimated contact. Otherwise cover up.
        private bool ReadEvasion(DuelFighter player, float distance, out OpponentIntent intent)
        {
            intent = default;
            if (!TakesInitiative || !Perception.ReadImpact(player, out float lead, out bool follow)) return false;
            var moves = fighter.Loadout.Dodges;
            bool back = Perception.Thrust && distance < 1.6f;
            bool wide = follow || back;
            var direction = back ? (Side + Vector2.down).normalized : Side;
            Vector2 side = Thumb.OpenSide(fighter, player, direction, wide);
            var set = wide ? moves?.Long : moves?.Fight;
            int heading = DuelAnimationProfile.Heading(side);
            int i = wide ? (heading + 1) / 2 % 4 : heading;
            var clip = set != null && i < set.Length ? set[i] : null;
            if (Covers(clip))
            {
                intent = new OpponentIntent(wide ? DuelTacticMove.Dodge : DuelTacticMove.FightAvoid,
                    side, DuelAction.Dodge);
                return true;
            }
            if (!follow && Covers(moves?.Neutral))
            {
                intent = new OpponentIntent(DuelTacticMove.FightAvoid, action: DuelAction.Dodge);
                return true;
            }
            // Changing from a failed dodge read to a fresh guard takes at
            // least one input step. Holding an earlier block costs no new read.
            if (fighter.CanAct && !Perception.Thrust &&
                (fighter.Phase == FighterPhase.Guard || lead + .0001f >= Time.fixedDeltaTime))
                intent = new OpponentIntent(DuelTacticMove.Guard);
            return true;

            bool Covers(DuelActionAsset dodge)
            {
                if (dodge == null || footworkCooldown > 0f) return false;
                float frame = (lead + Time.fixedDeltaTime) * dodge.Rate;
                return frame + .0001f >= dodge.DefenseStart && frame < dodge.DefenseEnd;
            }
        }

        // A confirmed quick riposte may have one more opening. Use only an
        // ordinary recovery cancel or a free turn. The opponent can escape.
        private bool TryLiftAfterReply(DuelFighter player, float distance, bool threat, out OpponentIntent intent)
        {
            intent = default;
            if (!Pressing || liftTime <= 0f || threat || player.IsAirborne || fighter.IsAirborne ||
                player.Phase is FighterPhase.Down or FighterPhase.Dodge or FighterPhase.Guard ||
                fighter.QueuedCombo != null || armedRoute.PlanId != 0 || pendingBranch.BranchTarget != null ||
                distance > 1.84f) return false;
            if (!fighter.CanAct && (fighter.Phase != FighterPhase.Recovery ||
                fighter.ActionVersion != riposteVersion || fighter.Move?.CanCancelRecovery(fighter.ActionFrame) != true))
                return false;
            var lift = Attack(DuelTacticMove.AirChain, distance);
            if (!CanStrike(lift, distance)) return false;
            var nodes = TreeNodes;
            for (int i = 0; i < nodes.Count; ++i)
            {
                if (!nodes[i].Enabled || nodes[i].Type != DuelBehavior.Strike) continue;
                liftTime = 0f;
                intent = lift.WithPlan(0, RiposteLift);
                RegisterAttack(intent, lift, OpponentTactic.Baseline, OpponentModel.Band(distance), false, nodes[i]);
                ActiveNode = i;
                LiveTree.Candidate = lift.Move;
                LiveTree.InRange = true;
                if (TraceEnabled) Decision.tactic = intent.PlanTactic;
                trace[i] = DuelNodeState.Success;
                return true;
            }
            return false;
        }

        // Release a normal quick attack only when the motor would actually take it.
        // If the sidestep carried us out of reach, don't queue a blind counter.
        private bool TryInitiative(DuelFighter player, float distance, bool threat, float delta,
            out OpponentIntent intent)
        {
            intent = default;
            if (!TakesInitiative || fighter.IsAirborne || player.Phase == FighterPhase.Down) return false;
            bool counter = fighter.Phase == FighterPhase.Dodge && !fighter.IsSliding && fighter.DodgeCounterOpen;
            if (!counter)
            {
                if (exchanged || invitationEnded || watching < 5.4f || !fighter.CanAct || wait > 0f) return false;
                if (approaching >= 1.75f || player.IsAirborne || threat || retreatPressure >= .08f ||
                    !mirror.OpenToProbe || distance > 6.4f)
                {
                    if (approaching > 0f) invitationEnded = true;
                    return false;
                }
            }
            else if (threat || player.IsAirborne || player.Phase == FighterPhase.Guard) return false;

            var quick = Attack(DuelTacticMove.FastStrike);
            if (AttackAsset(quick) == null) return false;
            bool strike = CanStrike(quick, distance);
            if (!strike && counter) return false;
            var nodes = TreeNodes;
            int approach = -1, attack = -1;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (!nodes[i].Enabled) continue;
                if (nodes[i].Type == DuelBehavior.Strike) attack = i;
                if (nodes[i].Type == DuelBehavior.Approach) approach = i;
            }
            if (attack < 0 || !strike && approach < 0) return false;
            LiveTree.Candidate = quick.Move;
            LiveTree.InRange = strike;
            string reason = counter ? Riposte : Invitation;
            if (TraceEnabled)
            {
                Decision.tactic = reason;
                Decision.probe = !counter;
                Decision.candidate = quick.Move.ToString();
                Decision.inRange = strike;
            }
            if (!strike)
            {
                if (approaching <= 0f) approaching = delta;
                ActiveNode = approach;
                trace[approach] = DuelNodeState.Running;
                var pace = distance > 2.28f ? DuelGait.Run : DuelGait.Walk;
                intent = new OpponentIntent(DuelTacticMove.Chase, Vector2.up, gait: pace);
                return true;
            }
            ActiveNode = attack;
            trace[attack] = DuelNodeState.Success;
            intent = quick.WithPlan(0, reason);
            RegisterAttack(intent, quick, OpponentTactic.Baseline, OpponentModel.Band(distance), !counter, nodes[attack]);
            return true;
        }
    }
}
