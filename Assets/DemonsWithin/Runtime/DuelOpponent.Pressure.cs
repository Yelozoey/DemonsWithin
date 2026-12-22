using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelMoveReport
    {
        // Observation only. These counters are never read by the policy or
        // included in a prompt. A later impact supersedes the previous one.
        [System.Serializable]
        internal sealed class ContactWindow
        {
            public int contact, version, segment, demonVersion;
            public string result;
            public int sampled, locked, airborne, unsafePose, far, close;
            public int freeAt, closeAt, closeCm, firstGuard, firstIntent;
            public int retryFirst, retryHit, retryAt, retryLast, retryTaken;
            public int retryHeldAt, retryMissAt;
            public int waiting, spent, timing, guarding, moving, still, trying;
            public string pose, firstChoice;
        }

        public System.Collections.Generic.List<ContactWindow> contactWindows = new(12);
    }

    public sealed partial class LlmTacticsPlanner
    {
        internal DuelMoveReport.ContactWindow RecentContact =>
            moveReport?.contactWindows.Count > 0 ? moveReport.contactWindows[^1] : null;

        internal void MeasurePressure(DuelFighter player, DuelFighter demon, int step, StrikeResult result)
        {
            if (moveReport == null || !PerMove || result is not (StrikeResult.Hit or StrikeResult.Guarded) ||
                player.Move?.Space != ActionSpace.Ground || player.IsAirborne || demon.IsAirborne) return;
            moveReport.contactWindows.Add(new DuelMoveReport.ContactWindow {
                contact = step, version = player.ActionVersion, segment = player.ComboLength,
                demonVersion = demon.ActionVersion, result = result.ToString()
            });
        }
    }

    public sealed partial class DuelOpponent
    {
        // This memory is driven by resolved contacts, never by a queued input.
        // A multi-hit animation counts once. One confirmed string earns one
        // defensive commitment and can recover at most one interrupted answer.
        private sealed class GroundPressure
        {
            internal int Version = -1, First, Last, Contacts, Hits, Plan, Committed, Release;
            internal bool Granted, Resolved;

            internal void Clear()
            {
                Version = -1;
                First = Last = Contacts = Hits = Plan = Committed = Release = 0;
                Granted = Resolved = false;
            }

            internal bool Record(int step, float dt, int version, StrikeResult result)
            {
                if (result is not (StrikeResult.Hit or StrikeResult.Guarded) || Version == version) return false;
                if (Last == 0 || (step - Last) * dt > .75f) Clear();
                Version = version;
                if (Contacts++ == 0) First = step;
                Last = step;
                if (result == StrikeResult.Hit) Hits++;
                if (Granted || Contacts < 2 || Hits == 0) return false;
                return Granted = true;
            }
        }

        // Previously a stopped opener had already spent the mirror's one
        // reply. Keep evidence of the interruption, not its obsolete plan.
        // The current policy can take a fresh turn only inside a visible
        // ground opening. There is no accumulated or delayed attack order.
        private struct StoppedAnswer
        {
            internal int First, Segment, Version, HitAt, LostVersion, Contact, Offered, Used;
            internal bool Cancelled;
            private int replacement;
            private DuelStyle style;
            internal DuelStyle Style => style;

            internal void Observe(DuelFighter player, DuelFighter self, int step, StrikeResult hit,
                StrikeResult reply, bool trackReplacement)
            {
                if (player.IsAirborne || self.IsAirborne || player.Move != null &&
                    player.Move.Space != ActionSpace.Ground)
                {
                    this = default;
                    return;
                }
                if (player.Move != null && Version != player.ActionVersion)
                {
                    if (player.IsGroundOpener)
                    {
                        this = default;
                        First = step;
                        style = player.ActiveAttackStyle;
                    }
                    else if (First == 0 || player.ComboLength != Segment + 1 ||
                             player.ActiveAttackStyle != style)
                    {
                        this = default;
                        return;
                    }
                    Version = player.ActionVersion;
                    Segment = player.ComboLength;
                    Contact = 0;
                }
                if (First == 0 || Cancelled || Used != 0) return;
                if (replacement != 0 && (self.Move == null || self.ActionVersion != replacement ||
                    reply != StrikeResult.None))
                {
                    Cancelled = true;
                    return;
                }
                if (HitAt > 0 && self.Move != null && self.ActionVersion != LostVersion)
                {
                    if (Offered == step) Used = step;
                    if (!trackReplacement || Used != 0 || self.Move.Space != ActionSpace.Ground ||
                        self.CurrentStrikeResult != StrikeResult.None || reply != StrikeResult.None)
                    {
                        Cancelled = true;
                        return;
                    }
                    // A regular action pre-empted the optional retry. Throw
                    // the old reason away. Only a *new physical interruption*
                    // of that action can ever allow another decision.
                    replacement = self.ActionVersion;
                    HitAt = LostVersion = Offered = 0;
                }
                if (reply == StrikeResult.Hit || HitAt != 0 && reply != StrikeResult.None ||
                    player.Phase is FighterPhase.Stagger or FighterPhase.Down or FighterPhase.Guard
                    or FighterPhase.Dodge or FighterPhase.Broken)
                {
                    Cancelled = true;
                    return;
                }
                if (hit is StrikeResult.Hit or StrikeResult.Guarded) Contact = step;
                if (hit == StrikeResult.Hit && self.Move?.Space == ActionSpace.Ground &&
                    self.CurrentStrikeResult == StrikeResult.None)
                {
                    HitAt = step;
                    LostVersion = self.ActionVersion;
                    replacement = 0;
                }
            }

            internal bool Opening(int step, float dt, DuelFighter player, DuelPerception view)
            {
                if (Cancelled || HitAt == 0 || Contact < HitAt || Segment < 2 ||
                    (step - Contact) * dt is < .1599f or > .6801f ||
                    (step - HitAt) * dt > 4.2f) return false;
                return player.Phase == FighterPhase.Ready ||
                       player.Phase == FighterPhase.Recovery && view.Recognized &&
                       Version == player.ActionVersion && player.Move?.Space == ActionSpace.Ground;
            }
        }

        // This applies only to an optional second try after a real interruption.
        // A retreating player can draw the first swing. Learn its cost only when
        // the retry actually misses and the target moved out under its own power.
        private struct AnswerRetreat
        {
            internal int Learned, Withheld, Checking, Released;
            private int tracking, segment, lastAway;
            private DuelStyle form;
            private Vector3 origin, radial;
            private float retreating, onFeet;

            internal void Watch(bool ready, bool visibleBackstep, int step, float dt)
            {
                if (ready && visibleBackstep) lastAway = step;
                onFeet = ready ? onFeet + dt : 0f;
                retreating = ready && visibleBackstep ? retreating + dt : 0f;
            }

            internal bool WaitForStop(StoppedAnswer retry, int step, float dt)
            {
                if (Learned <= 0 || Learned >= retry.First || (step - Learned) * dt > 12f ||
                    retry.Style != form || retry.Segment != segment || onFeet <= 0f) return false;
                // This pause is predicted from a *previous* whiff. It is the
                // same for a player standing still and a player stepping out.
                Checking = step;
                if (onFeet < .1399f) return true;
                if (retreating < .0599f)
                {
                    Checking = 0;
                    if (lastAway >= retry.Contact && step > lastAway + 1 && retreating == 0f)
                        Released = step;
                    return false;
                }
                Withheld = step;
                return true;
            }

            internal void Observe(StoppedAnswer retry, int step, DuelFighter player, DuelFighter self,
                StrikeResult result)
            {
                if (retry.Used == step && self.Move?.Space == ActionSpace.Ground && retry.Style != null &&
                    retreating >= .0599f && player.Phase == FighterPhase.Ready && !player.IsAirborne)
                {
                    origin = player.transform.position;
                    radial = Vector3.ProjectOnPlane(origin - self.transform.position, Vector3.up).normalized;
                    tracking = self.ActionVersion;
                }
                if (tracking == 0) return;
                if (self.ActionVersion != tracking || player.Phase != FighterPhase.Ready || player.IsAirborne ||
                    self.IsAirborne || retry.Used == 0 || retreating == 0f)
                {
                    tracking = 0;
                    return;
                }
                if (result == StrikeResult.None) return;
                if (result == StrikeResult.Miss && Vector3.Dot(player.transform.position - origin, radial) >= .24f)
                {
                    Learned = step;
                    form = retry.Style;
                    segment = retry.Segment;
                }
                tracking = 0;
            }
        }

        private AnswerRetreat answerRetreat;
        private StoppedAnswer stopped;
#if UNITY_EDITOR
        internal bool LegacyStoppedAnswer;
        internal int TrialChainMode = 1; // track replacement only; bit 2 is a rejected timing experiment
        internal int TrialOffer => stopped.Offered;
        internal int TrialLost => stopped.HitAt;
        internal int TrialUsed => stopped.Used;
        internal int TrialWithheld => answerRetreat.Withheld;
        internal int TrialMiss => answerRetreat.Learned;
        internal void ForgetRetryMiss() => answerRetreat = default;
#endif
        private bool ReconsiderStopped(DuelFighter player, int step, float dt, float gap, bool ready, bool threat,
            bool backingAway)
        {
            answerRetreat.Watch(player.Phase == FighterPhase.Ready && !player.IsAirborne, backingAway, step, dt);
#if UNITY_EDITOR
            if (LegacyStoppedAnswer) return false;
#endif
            if (!ready || threat || !Imitating || !mirror.Engaged || mirror.AnswerPending ||
                fighter.IsAirborne || player.IsAirborne || gap > 1.95f ||
                !stopped.Opening(step, dt, player, Perception) ||
                !(CanStrike(Attack(DuelTacticMove.FastStrike), gap) ||
                  CanStrike(Attack(DuelTacticMove.Thrust), gap))) return false;

            if (answerRetreat.WaitForStop(stopped, step, dt)) return false;
            stopped.Offered = step;
            wait = Mathf.Min(wait, .08f);
            LiveTree.Wait = wait;
            return true;
        }

        private readonly GroundPressure pressure = new();

        internal void ObservePressure(DuelFighter player, int step, float delta, StrikeResult hit, StrikeResult reply)
        {
            ObserveExchange(player, delta, hit, reply);
            if (!Imitating || Mirror == null)
            {
                stopped = default;
                answerRetreat = default;
                return;
            }
#if UNITY_EDITOR
            bool renew = !LegacyStoppedAnswer && (TrialChainMode & 1) != 0;
#else
            const bool renew = true;
#endif
            stopped.Observe(player, fighter, step, hit, reply, renew);
#if UNITY_EDITOR
            if (!LegacyStoppedAnswer && (TrialChainMode & 2) != 0 && stopped.Contact == step &&
                stopped.Segment >= 2 && stopped.HitAt > 0 && stopped.Used == 0 && !stopped.Cancelled)
                mirror.TrialExtendContact();
#endif
            answerRetreat.Observe(stopped, step, player, fighter, reply);
            Tactics.MeasurePressure(player, fighter, step, hit);
            if (stopped.Used == step && Tactics.RecentContact is { retryAt: > 0 } action &&
                action.retryLast == step && action.retryHit == stopped.HitAt)
                action.retryTaken = step;
            if (pressure.Committed > 0 && !pressure.Resolved && hit != StrikeResult.None &&
                (step - pressure.Committed) * delta <= .65f)
            {
                Tactics.ResolvedDefense(pressure.Plan, step, hit.ToString());
                pressure.Resolved = true;
            }
            if (reply == StrikeResult.Hit || fighter.IsAirborne || player.IsAirborne ||
                hit != StrikeResult.None && player.Move?.Space != ActionSpace.Ground)
            {
                pressure.Clear();
                return;
            }
            if (pressure.Record(step, delta, player.ActionVersion, hit))
            {
                mirror.RecoverTurn(step);
                // Drop the AI's voluntary rest after a failed exchange. Step,
                // hit stun, posture and recovery locks remain authoritative.
                wait = Mathf.Min(wait, .08f);
            }
        }

        // Sample the state used to make the decision, before either fighter
        // advances. The move report (not the intent) proves an actual attack.
        internal void TracePressure(DuelFighter player, OpponentIntent intent, int step, float dt)
        {
            var sample = Tactics.RecentContact;
            if (sample == null || sample.contact + sample.sampled + 1 != step ||
                (step - sample.contact) * dt > .8001f ||
                (player.Move != null && player.ActionVersion != sample.version) ||
                (fighter.Move != null && fighter.ActionVersion != sample.demonVersion)) return;

            sample.sampled++;
            if (answerRetreat.Withheld == step && sample.contact == stopped.Contact)
            {
                if (sample.retryHeldAt == 0) sample.retryHeldAt = step;
                sample.retryMissAt = answerRetreat.Learned;
            }
            if (stopped.Offered == step && sample.contact == stopped.Contact)
            {
                if (sample.retryAt == 0) sample.retryAt = step;
                sample.retryFirst = stopped.First;
                sample.retryHit = stopped.HitAt;
                sample.retryLast = step;
            }
            if (fighter.IsAirborne || player.IsAirborne) { sample.airborne++; return; }
            if (!LiveTree.Ready) { sample.locked++; return; }
            if (sample.freeAt == 0) sample.freeAt = step;
            if (LiveTree.Threat || player.Phase != FighterPhase.Ready &&
                !(player.Phase == FighterPhase.Recovery && Perception.Recognized &&
                  player.ActionVersion == sample.version)) { sample.unsafePose++; return; }
            float gap = LiveTree.Distance;
            if (!CanStrike(Attack(DuelTacticMove.FastStrike), gap) &&
                !CanStrike(Attack(DuelTacticMove.Thrust), gap)) { sample.far++; return; }

            if (sample.close++ == 0)
            {
                sample.closeAt = step;
                sample.closeCm = Mathf.RoundToInt(gap * 100);
                sample.pose = player.Phase.ToString();
                sample.firstChoice = intent.Move.ToString();
            }
            if (mirror.Holding)
            {
                if (mirror.AnswerPending) sample.timing++;
                else sample.spent++;
            }
            if (LiveTree.Wait > 0) sample.waiting++;
            if (intent.IsAttack)
            {
                if (sample.firstIntent == 0) sample.firstIntent = step;
                sample.trying++;
            }
            else if (intent.Guard)
            {
                if (sample.firstGuard == 0) sample.firstGuard = step;
                sample.guarding++;
            }
            else if (intent.Movement.sqrMagnitude > 0 || intent.Action != DuelAction.None) sample.moving++;
            else sample.still++;
        }

        private bool TryVisibleDefense(DuelFighter player, int step, float delta, float distance,
            out OpponentIntent intent)
        {
            intent = default;
            if (!llmMode || !Tactics.PerMove || !Imitating || Mirror == null || !mirror.Engaged ||
                !fighter.CanAct || fighter.IsAirborne || fighter.Phase == FighterPhase.Guard ||
                player.IsAirborne || player.Move?.Space != ActionSpace.Ground || Perception.Thrust ||
                !Perception.Recognized || distance > 2.18f ||
                lastReactedVersion == player.ActionVersion) return false;
            bool repeated = player.ComboLength == 1;
            int prior = repeated ? 0 : pressure.Last;
            if (!repeated && (prior <= 0 || prior >= Perception.Start ||
                (Perception.Start - prior) * delta > .75f)) return false;
            Tactics.RecognizedPressure(step, player, fighter);
            int owner = Tactics.LiveDefense(Perception.Start, player.ActionVersion, prior, step, Perception.Latency);
            float posture = fighter.Posture / Mathf.Max(1f, fighter.CurrentMaxPosture);
            if (owner == 0)
            {
                if (!repeated || posture >= .72f ||
                    !Tactics.PrepareAfterBlock(Perception.Start, player.ActionVersion, step, Perception.Latency))
                    return false;
                lastReactedVersion = player.ActionVersion;
                reads++;
                if (TraceEnabled) Decision.tactic = "guard_before_reply";
                intent = FromCue(new OpponentIntent(DuelTacticMove.Guard), "recognized", Perception.Start, step);
                return true;
            }
            bool leave = Tactics.StrategyBranches[0] == LlmTacticsPlanner.LeaveString;
            bool escape = footworkCooldown <= 0f && HasSideStep();
            if (leave && !escape || !leave && escape && posture >= .72f) return false;
            // Use the existing long lateral clip only when a repeat is known
            // and another guard is expensive. Its full recovery is retained.
            int heading = Side.x > 0f ? 1 : 3;
            var clips = fighter.Loadout?.Dodges?.Long;
            bool wide = leave && posture >= .72f && clips?.Length > heading && clips[heading] != null &&
                Tactics.RecognizedDouble(Perception.Start, player.ActionVersion, step, Perception.Latency);
            lastReactedVersion = player.ActionVersion;
            reads++;
            string branch = leave ? LlmTacticsPlanner.LeaveString : LlmTacticsPlanner.CoverString;
            Tactics.MarkVisibleDefense(owner, step, player.ActionVersion, prior, Perception.Latency,
                repeated ? "repeat" : "string", wide, posture);
            pressure.Plan = owner;
            pressure.Committed = step;
            pressure.Resolved = false;
            pressure.Release = step + Mathf.RoundToInt(.32f / delta);
            if (TraceEnabled) Decision.tactic = "model_" + branch;
            var choice = leave ? new OpponentIntent(wide ? DuelTacticMove.Dodge : DuelTacticMove.Avoid,
                Side, DuelAction.Dodge) :
                new OpponentIntent(DuelTacticMove.Guard);
            intent = FromCue(choice.WithPlan(owner, branch), "recognized", Perception.Start, step);
            return true;
        }

        private bool RespondToString(int step, float delta, float distance, bool ready, out OpponentIntent intent)
        {
            intent = default;
            if (!Imitating || Mirror == null || !mirror.Engaged || !ready || fighter.IsAirborne ||
                Perception.Thrust || distance > 2.18f || !pressure.Granted) return false;
            if (pressure.Committed != 0)
            {
                if (fighter.Phase != FighterPhase.Guard) return false;
                if (step >= pressure.Release)
                {
                    if (!llmMode || fighter.Posture >= .72f * fighter.CurrentMaxPosture ||
                        !Tactics.MaintainBlock(step, pressure.Plan, pressure.Last, fighter.ActionVersion, out int example))
                        return false;
                    if (TraceEnabled) Decision.tactic = "hold_after_counter_loss";
                    intent = FromCue(new OpponentIntent(DuelTacticMove.Guard), "confirmed_chain", example, pressure.Committed);
                    return true;
                }
                intent = FromCue(new OpponentIntent(DuelTacticMove.Guard), "confirmed_chain",
                    pressure.First, pressure.Committed);
                return true;
            }
            if ((step - pressure.Last) * delta > .55f) return false;
            // The choice must still concern this specific block of contacts.
            int owner = llmMode ? Tactics.StringOrder(pressure.First) : 0;
            bool escape = footworkCooldown <= 0 && HasSideStep();
            bool high = fighter.Posture >= .72f * fighter.CurrentMaxPosture;
            bool stepAway = escape && high;
            if (owner != 0)
            {
                bool leave = Tactics.StrategyBranches[0] == LlmTacticsPlanner.LeaveString;
                if (leave && !escape || !leave && stepAway) owner = 0;
                else stepAway = leave;
            }
            else if (llmMode && Tactics.PerMove && Tactics.ActivePlanId != 0 &&
                Tactics.PauseReason == null && pressure.Hits < 3 && !high)
                return false;
            if (!stepAway && fighter.Phase == FighterPhase.Guard) return false;
            pressure.Plan = owner;
            pressure.Committed = step;
            pressure.Release = step + Mathf.RoundToInt(.32f / delta);
            plannedOrbit = 0;
            string code = stepAway ? LlmTacticsPlanner.LeaveString : LlmTacticsPlanner.CoverString;
            var action = stepAway ? new OpponentIntent(DuelTacticMove.Avoid, Side, DuelAction.Dodge)
                : new OpponentIntent(DuelTacticMove.Guard);
            if (TraceEnabled) Decision.tactic = (owner == 0 ? "learned_" : "model_") + code;
            intent = FromCue(owner == 0 ? action : action.WithPlan(owner, code), "confirmed_chain",
                pressure.First, pressure.Last);
            return true;
        }
    }
}
