using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal const string BeatStep = "step_on_beat";
        internal int BeatPlanId => StepReservation(false);

        internal int StepReservation(bool landing) =>
            CanUseStyle && StrategyRemaining > 0f && AllowsForecast(plan.PauseReason, landing) &&
            Mirror?.Cadence.Forecast == true && plan.BeatRevision == Mirror.Cadence.Revision &&
            plan.Lesson.Asset == Mirror.Cadence.Expected && plan.Lesson.FromRound == 0 &&
            plan.Names[0] == BeatStep ? plan.Id : 0;

        // The visible opener may change the current preference between deciding
        // and touching down. A committed footstep cannot be cancelled by that
        // new example. Expiry, a lost plan and a physical interruption still win.
        private bool OwnsPendingStep => plan?.Goal == "read_style" && plan.Names[0] == BeatStep &&
            Mirror?.Cadence.WaitingForStep == true && Mirror.Cadence.Recent.plan == plan.Id;

        internal int PendingStepOwner =>
            OwnsPendingStep && StrategyRemaining > 0f && plan.PauseReason == null ? plan.Id : 0;
        private const string StylePrompt =
            " playerStyle describes actual player openers. Prior is history only. " +
            "openerCm is typical attack distance (-1 unknown). followup is the preferred ground link after favorite, followupVotes counts examples. " +
            "When read_style is offered, prefer it for a stable favorite. Under repeated attacks prioritize punish_recovery. " +
            "airHits includes the lift. mirror_opener also imitates a completed aerial sequence, including when the player stops. " +
            "Order branches by intent: " +
            "mirror_opener copies the available favorite, punish_recovery counters a committed attack, " +
            "bait_step briefly backs away to invite a whiff. baitLast is the previous result, only Miss is a whiff. " +
            "periodMs is a repeated tempo. returnFrom means an opener right after landing, recovery, hit stun or guard release. " +
            "With either pattern, step_on_beat risks a sidestep BEFORE the predicted attack; avoid it after changed or no_contact. " +
            "Respect baitRestMs and use only branches in the chosen goal.";

        [Serializable]
        private sealed class StyleSnapshot
        {
            public string favorite, prior;
            public int matches, recent, restMs, priorRound, priorRestMs, slides;
            public bool priorAvailable;
            public int openerCm, followupVotes;
            public string followup;
            public string baitLast;
            public int baitRestMs;
            public int periodMs, repeats;
            public string previousRead, returnFrom;
            public int airHits;
            public bool dive;
            public int airExample;
            [NonSerialized] public int beatRevision, firstReleaseMs, lastReleaseMs;
        }

        private DuelImitation style;
        private DuelActionAsset lastPreference;
        private bool changedPreference;
        private float previousSeal;
        internal void BindStyle(DuelImitation value)
        {
            if (value == null && style != null) ResetBait();
            style = value;
        }

        private bool CheckStyleEvent()
        {
            if (style == null || sharedSpectatorModel) return false;
            if (style.GroundPair.Learned && style.Candidate.Asset == style.GroundPair.From &&
                sealedWindow?.groundPair.FirstExample != style.GroundPair.FirstExample &&
                fightTime - previousSeal >= 1.25f) return true;
            if (Mirror?.Cadence.Expected != null && Mirror.Cadence.Expected == style.Candidate.Asset &&
                sealedWindow?.style?.beatRevision != Mirror.Cadence.Revision && fightTime - previousSeal >= .75f)
                return true;
            var current = style.Candidate.Asset;
            if (current != null && current != lastPreference)
            {
                changedPreference = true;
                lastPreference = current;
            }
            if (current == null) return false;
            float minTime = sealedWindow == null && style.Candidate.FromRound > 0 ? .35f : 1.25f;
            return changedPreference && fightTime - previousSeal >= minTime;
        }

        private void CaptureStyle(Window window, DuelFighter player)
        {
            if (style == null) return;
            var prior = style.History;
            var favorite = style.Favorite;
            var next = style.Followup(favorite.Asset);
            if (prior.Asset == null && style.Count == 0 && style.Slides == 0) return;
            window.style = new StyleSnapshot {
                favorite = Name(favorite), prior = Name(prior), recent = Math.Min(style.Count, 6),
                matches = favorite.Matches, restMs = Rest(favorite), priorRound = prior.FromRound,
                priorRestMs = Rest(prior), priorAvailable = style.Remembered.Asset != null, slides = style.Slides,
                openerCm = favorite.Distance > 0 ? Mathf.RoundToInt(favorite.Distance * 100f) : -1,
                followup = next.Input.ToString(), followupVotes = next.Votes,
                baitLast = lastBait, baitRestMs = Mathf.CeilToInt(BaitRest * 1000)
            };
            window.lesson = style.Candidate;
            if (style.GroundPair.Learned && style.GroundPair.From == favorite.Asset && favorite.Matches >= 2)
            {
                for (int index = 0; index < Math.Min(player.StyleCount, StyleNames.Length); ++index)
                {
                    if (player.Loadout.Styles[index]?.Ground != favorite.Asset) continue;
                    window.groundPair = style.GroundPair;
                    window.form = StyleNames[index];
                    break;
                }
            }
            if (Mirror != null)
            {
                var cadence = Mirror.Cadence;
                window.style.airHits = Mirror.Air.Known(window.lesson.Asset, out window.style.dive);
                window.style.airExample = Mirror.Air.Example(window.lesson.Asset);
                window.style.previousRead = cadence.Last;
                if (window.groundPair.Learned && !cadence.RecentFailure &&
                    cadence.Last is "changed" or "no_contact" or "beaten")
                    window.style.previousRead = null;
                if (cadence.ReturnLesson && cadence.Expected == window.lesson.Asset)
                {
                    window.style.returnFrom = cadence.Returns.Latest.Origin;
                    window.style.beatRevision = cadence.Revision;
                    window.style.repeats = cadence.Returns.Count;
                    if (cadence.Returns.Latest.Phase == FighterPhase.Guard)
                    {
                        window.style.firstReleaseMs = Mathf.RoundToInt(cadence.Returns.Earlier.Offset * Time.fixedDeltaTime * 1000);
                        window.style.lastReleaseMs = Mathf.RoundToInt(cadence.Returns.Latest.Offset * Time.fixedDeltaTime * 1000);
                    }
                }
                else if (cadence.Forecast && cadence.Expected == window.lesson.Asset && cadence.UntilMs > 250)
                {
                    window.style.periodMs = cadence.PeriodMs;
                    window.style.beatRevision = cadence.Revision;
                    window.style.repeats = cadence.Streak;
                }
            }
            string Name(DuelImitation.Lesson item) =>
                DuelStyleMemory.Identify(player, item.Asset).ToString();
            int Rest(DuelImitation.Lesson item) =>
                item.Asset == null || item.Rest < 0 ? -1 : Mathf.RoundToInt(item.Rest * 1000);
        }

        private bool StillValid(DuelImitation.Lesson lesson) =>
            style != null && lesson.Asset != null && style.Candidate.Asset == lesson.Asset &&
            style.Candidate.FromRound == lesson.FromRound;

        internal bool CanUseStyle => plan?.Goal == "read_style" && (StillValid(plan.Lesson) || OwnsReturn);
        private int dryBaits;
        private string lastBait;
        private float baitRestUntil;
        internal float BaitRest => Mathf.Max(0, baitRestUntil - fightTime);
        private void ResetBait()
        {
            baitId = dryBaits = 0;
            lastProbeOpener = -1;
            lastBait = null;
            baitRestUntil = 0;
        }

        // A switch forecast is owned by a particular visible ground opener.
        // A queued answer cannot become a second retreat for that same opener.
        private DuelMoveReport.Row Probe(Strategy candidate)
        {
            if (candidate == null || !candidate.LiveMove || moveReport == null ||
                candidate.Id <= 0 || candidate.Id > moveReport.moves.Count) return null;
            var row = moveReport.moves[candidate.Id - 1];
            return IsProbeLabel(row.selection?.label) ? row : null;
        }

        private bool FreshProbe(Strategy candidate)
        {
            var row = Probe(candidate);
            return row == null || row.openingNumber == moveReport.History.Openers &&
                row.openingNumber != lastProbeOpener;
        }

        private int lastProbeOpener = -1;
        internal const string ChangeProbe = "防换试探";
        internal const string ChangeReturn = "防换反击";
        internal const string RecoveryBranch = "punish_recovery";
        private static bool IsProbeLabel(string label) => label is ChangeProbe or ChangeReturn;

        private DuelMoveReport.Row ReturnChoice =>
            Probe(plan) is { selection: { label: ChangeReturn, follow: RecoveryBranch } } row ? row : null;

        // A committed retreat may observe one response. It cannot own a new
        // attack if the target stopped, hit us or started a different move.
        private bool OwnsReturn => ReturnChoice is { used: "bait_step", usedAt: > 0, baitSteps: > 0,
            baitCounterAt: 0 } row && row.baitCounterReason == null && StrategyRemaining > 0f;

        // A defensive answer may protect a retreat already in progress. Hand
        // its original plan back only on a real, perceived guard/dodge for
        // the exact segment. This is not a second adoption or a new deadline.
        private bool ReserveForDefense(Strategy defense, DuelMoveReport.Row incoming, int step)
        {
            if (!OwnsReturn || defense?.LiveMove != true || defense.Names == null ||
                defense.Names.Length != 1 || defense.Names[0] is not (CoverString or LeaveString) ||
                !incoming.player || !incoming.attack || incoming.id != defense.Id ||
                incoming.id <= plan.Id || incoming.step >= step || incoming.impacts != 0 ||
                incoming.usedAt != 0 || incoming.receivedAt <= 0 || incoming.receivedAt > step) return false;
            var owner = ReturnChoice;
            if (owner.baitReplyStep <= owner.usedAt || owner.baitWatchStep != incoming.step ||
                owner.baitWatchVersion != incoming.actorVersion || owner.baitWatchSegment != incoming.segment ||
                owner.baitWatchResult != null || owner.baitOutcome == "Hit" ||
                owner.baitReplyLast == "Hit" || Time.realtimeSinceStartupAsDouble - plan.Requested >= WindowSeconds)
                return false;
            defense.BeforeCover = plan;
            Log("style_cover_pending", step, plan.Id, plan.Window, tactic: defense.Names[0], goal: plan.Goal,
                evidence: new[] { incoming.id, incoming.step, incoming.actorVersion });
            plan = null;
            return true;
        }

        private void DropCoveredAnswer(int step, string reason)
        {
            var prior = plan?.BeforeCover;
            if (prior == null) return;
            plan.BeforeCover = null;
            if (Probe(prior) is { } row) row.baitCounterReason = reason;
            Log("ended", step, prior.Id, prior.Window, reason: reason, goal: prior.Goal);
        }

        private void RestoreAfterDefense(int step, double now, string tactic)
        {
            var prior = plan.BeforeCover;
            var row = Probe(prior);
            var guard = moveReport.moves[plan.Id - 1];
            if (prior.Expires <= fightTime || now - prior.Requested >= WindowSeconds)
            {
                DropCoveredAnswer(step, "cover_expired");
                return;
            }
            if (tactic != plan.Names[0] || guard.usedAt != step || guard.used != tactic ||
                guard.defenseSeen != step || guard.defenseVersion != guard.actorVersion ||
                guard.defenseDelayMs < 155 || (step - guard.step) * Time.fixedDeltaTime * 1000 + .51f < guard.defenseDelayMs ||
                guard.impacts != 0 || row == null || row.baitCounterReason != null || row.baitCounterAt != 0 ||
                row.baitWatchVersion != guard.actorVersion || row.baitWatchStep != guard.step ||
                row.baitWatchResult != null || row.baitReplyLast == "Hit" || row.baitOutcome == "Hit")
            {
                DropCoveredAnswer(step, "cover_not_seen");
                return;
            }
            plan.BeforeCover = null;
            EndPlan(step, "Defense committed");
            plan = prior;
            ++row.baitDefenses;
            guard.protectedProbe = row.id;
            Status = "Strategy active";
            Log("style_cover", step, row.id, prior.Window, tactic: tactic, goal: prior.Goal,
                evidence: new[] { guard.id, guard.step, guard.actorVersion });
        }

        // A visibly started continuation is still the same attack string.
        // Never examine a queued link. Each new segment must be recognized
        // again, and it must finish safely before it can earn the riposte.
        private void ObserveReturn(DuelFighter player, int before, int step, StrikeResult result)
        {
            if (!OwnsReturn) return;
            var row = ReturnChoice;
            if (row.baitReplyStep <= row.usedAt) return;
            if (step == row.baitReplyStep)
            {
                row.baitWatchVersion = player.ActionVersion;
                row.baitWatchStep = step;
                row.baitWatchSegment = player.ComboLength;
                row.WatchedStyle = player.ActiveAttackStyle;
            }
            else if (player.ActionVersion != row.baitWatchVersion)
            {
                if (player.ActionVersion == before || before != row.baitWatchVersion ||
                    player.Move?.Space != ActionSpace.Ground || row.WatchedStyle == null ||
                    row.WatchedStyle != player.ActiveAttackStyle || player.ComboLength != row.baitWatchSegment + 1 ||
                    row.baitWatchResult is not ("Miss" or "Dodged" or "Guarded")) return;
                int previous = row.baitWatchStep;
                row.baitWatchVersion = player.ActionVersion;
                row.baitWatchStep = step;
                row.baitWatchSegment = player.ComboLength;
                row.baitWatchResult = null;
                Log("style_wait_link", step, row.id, plan.Window, tactic: RecoveryBranch, goal: plan.Goal,
                    evidence: new[] { previous, player.ActionVersion, player.ComboLength });
            }
            if (result != StrikeResult.None && row.baitWatchResult != "Hit")
                row.baitWatchResult = result.ToString();
        }

        private void ReviewReturn(int step, DuelFighter player, DuelFighter demon)
        {
            if (!OwnsReturn) return;
            var row = ReturnChoice;
            string stop = null;
            if (player.IsAirborne || demon.IsAirborne) stop = "off_ground";
            else if (demon.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down ||
                     row.baitOutcome == "Hit" || row.baitReplyLast == "Hit" || row.baitWatchResult == "Hit") stop = "counter_interrupted";
            else if (demon.Move != null) stop = "other_attack";
            else if (row.baitReplyStep == row.usedAt) stop = "simultaneous";
            else if (row.baitReplyStep > 0 && player.ActionVersion != row.baitWatchVersion) stop = "new_swing";
            else if (row.baitReplyStep > 0 && player.Move == null) stop = "counter_expired";
            else if (baitId != row.id && row.baitOutcome is not ("Miss" or "Guarded" or "Dodged"))
                stop = "no_opening";
            if (stop != null) EndPlan(step, stop);
        }

        internal bool MayPunish(DuelFighter player, DuelPerception perception)
        {
            if (ReturnChoice is not { } row) return true; // The ordinary direct counter.
            return OwnsReturn && row.baitReplyStep > row.usedAt &&
                row.baitOutcome is "Miss" or "Guarded" or "Dodged" && row.baitReplyLast != "Hit" &&
                player.Phase == FighterPhase.Recovery && player.Move?.Space == ActionSpace.Ground &&
                player.ActionVersion == row.baitWatchVersion && row.baitWatchResult is "Miss" or "Guarded" or "Dodged" &&
                perception.Recognized && perception.Start == row.baitWatchStep;
        }

        private const float RetreatSeconds = .60f;

        // Once the fighter has begun moving, completing the same short step
        // no longer requires a forecast about an opponent who is now moving.
        // Only a measured, uninterrupted retreat can own the following tick.
        internal int OngoingProbe(int step, float delta, float distance)
        {
            if (!active || baitId <= 0 || moveReport == null || baitId > moveReport.moves.Count ||
                step <= baitStep || (step - baitStep) * delta >= RetreatSeconds - .0001f ||
                distance >= 3.6f) return 0;
#if UNITY_EDITOR
            if (ProbeTrial == "brief" && (step - baitStep) * delta >= .38f - .0001f ||
                ProbeTrial == "shallow" && (step - baitStep) * delta >= .46f - .0001f) return 0;
#endif
            var row = moveReport.moves[baitId-1];
            return IsProbeLabel(row.selection?.label) && row.usedAt == baitStep &&
                row.baitLastStep == step-1 ? baitId : 0;
        }

        internal string BaitWindow(DuelFighter player, float distance, float untilHit)
        {
            if (!CanUseStyle) return "style_changed";
            if (BaitRest > 0f) return "bait_rest";
            if (player.IsAirborne || player.Phase == FighterPhase.Guard) return "not_grounded_ready";
            if (untilHit <= .15f) return "incoming_threat";
            bool moving = plan.StartedActions.Contains("bait_step");
            var probe = Probe(plan);
            if (moving && probe != null) return "retreat_ended";
            if (!moving)
            {
                if (!FreshProbe(plan)) return "opener_changed";
                if (baitId != 0) return "previous_probe";
                if (distance < (probe == null ? 1.25f : .72f)) return "too_close";
                if (distance >= 2.55f) return "too_far";
            }
            if (plan.BaitUntil != 0f && fightTime >= plan.BaitUntil ||
                distance >= 3.6f || moving && baitId != plan.Id) return "retreat_ended";
            // No peek at buffered cancels. A visible ground recovery is an
            // opportunity to move, not to cancel our own animation or guard.
            bool settling = probe != null && player.Phase == FighterPhase.Recovery &&
                player.Move?.Space == ActionSpace.Ground;
            bool spacing = moving && replyStep > 0 && player.ActionVersion == replyVersion &&
                player.Move != null && float.IsFinite(untilHit);
            return player.CanAct || settling || spacing ? "ready" : "wait_player";
        }

        internal bool TryBait(DuelFighter player, float distance, float untilHit)
        {
            if (BaitWindow(player, distance, untilHit) != "ready") return false;
            if (plan.BaitUntil == 0) plan.BaitUntil = fightTime + RetreatSeconds;
            return true;
        }

        internal void TravelledBack(int id, int step, float metres)
        {
            if (id <= 0 || baitId != id && (plan?.Id != id || !plan.LiveMove) || moveReport == null ||
                id > moveReport.moves.Count || !(metres > 0f) || !float.IsFinite(metres)) return;
            var row = moveReport.moves[id-1];
            if (row.baitLastStep >= step || row.selection?.tactic != "bait_step") return;
            row.baitSteps++;
            row.baitLastStep = step;
            row.baitMetres += metres;
        }

        internal void RecordStyleAction(int id, int step, string tactic, string clip)
        {
            if (id == 0 || plan?.Id != id || plan.Goal != "read_style") return;
            if (tactic == "bait_step" && !plan.StartedActions.Add(tactic)) return;
            if (tactic == "bait_step")
            {
                if (baitId != 0) EndBait(step, "superseded");
                if (Probe(plan) is { } row) lastProbeOpener = row.openingNumber;
                baitId = id;
                baitStep = step;
                replyStep = 0;
                defendedDuringBait = false;
                replyTime = .85f;
            }
            Log("style_executed", step, id, plan.Window, goal: plan.Goal, tactic: tactic,
                basis: plan.Lesson.FromRound > 0 ? "history" : "live",
                pattern: new Sample { clip = clip }, evidence: new[] { plan.Lesson.FromRound, plan.Lesson.Step });
        }

        private int baitId, baitStep, replyVersion, replyStep;
        private float replyTime;
        private bool defendedDuringBait;

        // Track the first visible ground attack after actual backward travel.
        // A follow-up is a reply to the movement but never a new style sample.
        internal void ObserveBait(DuelFighter player, DuelFighter demon, int before, int step, float delta, StrikeResult result)
        {
            if (baitId == 0 || step < baitStep)
            {
                ObserveReturn(player, before, step, result);
                return;
            }
            defendedDuringBait |= demon.Phase is FighterPhase.Guard or FighterPhase.Dodge;
            if (replyStep == 0)
            {
                if (step > baitStep) replyTime -= delta;
                if (replyTime < -.00001f)
                {
                    EndBait(step, "no_response");
                    return;
                }
                bool follow = player.ComboLength > 1 && player.Move?.Space == ActionSpace.Ground;
                if (player.ActionVersion == before || !player.IsGroundOpener && !follow) return;
                replyStep = step;
                replyVersion = player.ActionVersion;
                moveReport?.BaitReply(baitId, step, player.ComboLength, replyVersion);
            }
            ObserveReturn(player, before, step, result);
            if (player.ActionVersion != replyVersion || player.Move == null)
                EndBait(step, "interrupted");
            else if (result != StrikeResult.None)
                EndBait(step, result.ToString());
        }

        private void EndBait(int step, string reason)
        {
            Log("bait_outcome", step, baitId, tactic: "bait_step", reason: reason,
                basis: defendedDuringBait ? "with_defense" : "no_defense",
                evidence: new[] { baitStep, replyStep });
            if ((replyStep == 0 || replyStep != baitStep) && reason is not ("interrupted" or "superseded"))
            {
                lastBait = defendedDuringBait && reason == "Miss" ? "MissWithDefense" : reason;
                dryBaits = lastBait == "Miss" ? 0 : dryBaits + 1;
                if (dryBaits >= 2)
                {
                    dryBaits = 0;
                    baitRestUntil = fightTime + 4.5f;
                    Log("bait_rest", step, baitId, tactic: "bait_step", reason: reason,
                        evidence: new[] { baitStep, replyStep });
                }
            }
            baitId = 0;
        }
    }
}
