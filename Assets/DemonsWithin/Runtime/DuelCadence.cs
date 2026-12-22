using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // A wager on the next beat. Samples only become evidence on a resolved opener.
    // The decision entry point has deliberately no reference to the opponent or its input.
    internal sealed class DuelCadence
    {
        [Serializable]
        internal sealed class Wager
        {
            public int first, second, third, expected, committed, applied, actual, contact, plan, pose, examples;
            public int side, scheduled;
            public string clip, choice, outcome, result, trigger, leadIn;
            public int answer, answerContact;
            public int reserved, answerPlan, airExample;
            public string answerClip, answerResult;
            [NonSerialized] internal DuelActionAsset anticipated;
            [NonSerialized] internal FighterPhase phase;
            public float distance;
        }

        private struct Sample
        {
            internal int Step, Version, Impact;
            internal DuelActionAsset Clip;
            internal float Gap;
            internal bool Closed;
        }

        private Sample first, second, third, candidate;
        internal readonly DuelReturnRead Returns = new();
        private readonly Queue<Wager> wagers = new(16);
        private Wager open, recent;
        private Wager answering;
        private int answerVersion, answerAt;
        private int consecutive;
        internal bool ObservingAgain => consecutive >= 2;
        private int due, release, doubt, period, lastTick, startLead, expiry, retry;
        private float dt, demonstratedRange;
        internal int Streak { get; private set; }
        internal int Predictions { get; private set; }
        internal int Correct { get; private set; }
        internal int Tricked { get; private set; }
        private bool Regular => due > 0 && open == null && !ObservingAgain && lastTick > retry;
        internal bool ReturnLesson => !Regular && open == null && !ObservingAgain && lastTick > retry && Returns.Known;
        internal int Revision => ReturnLesson ? Returns.Revision * 2 + 1 : third.Step * 2;
        internal int PeriodMs => Mathf.RoundToInt(period * dt * 1000);
        internal bool Forecast => Regular || ReturnLesson && Returns.Forecast;
        // Both an on-time model and the offline guard must commit before a new
        // opener has been observed, and within the same range and timing gate.
        internal bool CanPrepare(float distance)
        {
            if (!Forecast || candidate.Clip != null || UntilMs is <= 0 or > 240) return false;
            return InRange(distance);
        }

        private bool InRange(float distance) =>
            distance <= (Regular && demonstratedRange > 0f ? demonstratedRange :
                Mathf.Min(2.55f, (ReturnLesson ? Returns.Latest.Gap : third.Gap) + .46f));

        internal DuelActionAsset Expected => Regular ? third.Clip : ReturnLesson ? Returns.Latest.Clip : null;
        internal int UntilMs => Forecast ? Mathf.RoundToInt(((Regular ? due : Returns.Due) - lastTick) * dt * 1000) : -1;
        internal bool Committed => open != null && open.committed > 0 && lastTick < release;
        internal bool Recovering => lastTick < doubt;
        internal string Last { get; private set; }
        internal bool RecentFailure => lastTick <= retry && Last is "changed" or "no_contact" or "beaten";
        internal Wager Recent => recent;
        internal bool Showing => recent != null && lastTick - recent.committed <= Ticks(1.35f);
        internal bool OnBeat => Forecast && UntilMs <= 720;
        internal bool TimedOpening => Regular && first.Impact > 0 && second.Impact > 0 && third.Impact > 0 &&
            third.Clip.Space == ActionSpace.Ground && third.Impact <= Ticks(.30f) &&
            Mathf.Abs(first.Impact - third.Impact) <= Ticks(.04f) &&
            Mathf.Abs(second.Impact - third.Impact) <= Ticks(.04f) &&
            Mathf.Abs(third.Step - second.Step - period) <= Ticks(.08f);
        internal bool ReserveBeat(float distance) => Regular && UntilMs is > 0 and <= 640 &&
            third.Impact > 0 && third.Impact <= Ticks(.30f) && InRange(distance);
        internal int ModelSteps { get; private set; }
        internal Wager[] Events() => wagers.ToArray();
        internal int Dropped { get; private set; }

        internal void Clear()
        {
            first = second = third = candidate = default;
            demonstratedRange = 0f;
            Returns.Clear();
            due = release = doubt = period = lastTick = startLead = expiry = retry = 0;
            Streak = Predictions = Correct = Tricked = 0;
            open = recent = answering = null;
            answerAt = answerVersion = consecutive = 0;
            ModelSteps = 0;
            Last = null;
            wagers.Clear();
            Dropped = 0;
        }

        private int Ticks(float seconds) => Mathf.Max(1, Mathf.RoundToInt(seconds / dt));

        internal void BeginStep(int step, float delta)
        {
            dt = delta;
            lastTick = step;
            if (answerAt > 0 && step - answerAt > Ticks(.08f)) answerAt = 0;
            if (open != null && step > expiry) Settle("no_contact", StrikeResult.None, 0);
            if (due > 0 && step > due)
            {
                due = 0;
                if (step - third.Step > Ticks(4.8f)) Streak = 0;
            }
            if (candidate.Clip != null && step - candidate.Step > Ticks(1.05f)) candidate = default;
        }

        internal void Observe(int step, DuelActionAsset clip, int version, float distance)
        {
            candidate = default;
            if (clip == null || clip.Space == ActionSpace.Air || clip.Action == DuelAction.AirDive) return;
            Returns.Observe(step, clip, version, distance);
            candidate = new Sample { Step = step, Clip = clip, Version = version, Gap = distance };
        }

        internal void Contact(int version, StrikeResult result, float atContact = float.PositiveInfinity)
        {
            if (result == StrikeResult.None || candidate.Clip == null || version != candidate.Version) return;
            Sample sample = candidate;
            if (result is StrikeResult.Hit or StrikeResult.Dodged or StrikeResult.Guarded)
            {
                sample.Impact = lastTick - sample.Step;
                sample.Closed = sample.Clip.Space == ActionSpace.Ground &&
                    (sample.Clip.Action == DuelAction.Quick || sample.Clip.IsThrust) && sample.Impact > 0 &&
                    sample.Impact <= Ticks(.30f) && atContact <= 2.1f;
            }
            candidate = default;
            // Don't repeat a solved exchange indefinitely. After two successful bets,
            // watch one independently resolved opener without a pre-emptive choice.
            if (open == null) consecutive = 0;
            if (sample.Clip.Space == ActionSpace.GroundLaunch) Returns.LaunchContact(result);
            Returns.Contact(version, result, lastTick);
            if (open != null)
            {
                open.actual = sample.Step;
                bool matched = sample.Clip == open.anticipated && Mathf.Abs(sample.Step - open.expected) <= Ticks(.16f);
                Settle(!matched ? "changed" :
                    result is StrikeResult.Guarded or StrikeResult.Dodged ? "covered" :
                    result == StrikeResult.Miss ? "whiff" : "beaten", result, lastTick);
            }

            int interval = sample.Step - third.Step;
            int previous = third.Step - second.Step;
            bool same = sample.Clip == third.Clip && interval >= Ticks(.65f) && interval <= Ticks(4.8f);
            // Three connected lunges may start at different ranges but finish
            // at the same close distance. A miss or a late impact breaks this
            // exception. Never extend a strike's reach or infer a dash on sight.
            bool closing = same && second.Clip == third.Clip && previous >= Ticks(.65f) && previous <= Ticks(4.8f) &&
                sample.Closed && third.Closed && second.Closed && Mathf.Abs(interval - previous) <= Ticks(.14f) &&
                Mathf.Abs(sample.Impact - third.Impact) <= Ticks(.04f) &&
                Mathf.Abs(sample.Impact - second.Impact) <= Ticks(.04f);
            same &= Mathf.Abs(sample.Gap - third.Gap) <= .52f;
            bool stable = closing || same && Streak >= 2 && Mathf.Abs(interval - previous) <= Ticks(.24f) &&
                          Mathf.Abs(sample.Gap - second.Gap) <= .58f;
            first = second;
            second = third;
            third = sample;
            Streak = stable ? Mathf.Clamp(Streak + 1, 3, 9) : same ? 2 : 1;
            due = 0;
            demonstratedRange = 0f;
            if (!stable || !closing && third.Gap > 2.3f || lastTick <= retry) return;
            if (closing)
                demonstratedRange = Mathf.Min(5.6f, Mathf.Max(first.Gap, Mathf.Max(second.Gap, third.Gap)) + .46f);
            period = Mathf.RoundToInt((third.Step - first.Step) * .5f);
            due = third.Step + period;
            startLead = Ticks(.12f);
        }

        internal bool TryCommit(float distance, bool ready, bool canStep, Vector2 side, int modelPlan,
            out OpponentIntent intent, bool landing = false, bool timeStep = false)
        {
            intent = default;
            if ((!ready && !landing) || !Forecast || candidate.Clip != null) return false;
            bool recovering = ReturnLesson;
            int next = recovering ? Returns.Due : due;
            int lead = recovering ? Ticks(.10f) : startLead;
            if (lastTick < next - lead || lastTick > next || !InRange(distance)) return false;
            if (recovering && Returns.Latest.Phase == FighterPhase.Guard &&
                (lastTick - Returns.SeenAt < Ticks(DuelReturnRead.NoticeSeconds) || lastTick >= next)) return false;
            var anticipated = Expected;
            // Fast, evenly spaced single openers can outrun visual recognition.
            // Require three matching resolved contacts, including their windup.
            // This wager can be baited. Never move the deadline after commitment.
            bool timed = timeStep && canStep && !landing && TimedOpening;
            bool evade = (timed || anticipated.IsThrust || modelPlan != 0) && canStep && (ready || landing && modelPlan > 0);
            if (anticipated.IsThrust && !evade) return false;
            // Lock in the choice before the predicted opener. A repeated beat
            // or learned guard release can schedule the footstep separately.
            if (evade && !timed && !landing && lastTick < next - Ticks(modelPlan > 0 ? .08f : .04f)) return false;
            int plan = evade ? modelPlan : 0;
            open = new Wager {
                first = recovering ? 0 : first.Step,
                second = recovering ? Returns.Earlier.Start : second.Step,
                third = recovering ? Returns.Latest.Start : third.Step,
                trigger = recovering ? Returns.Latest.Phase.ToString() : "interval",
                leadIn = recovering ? Returns.Latest.LeadIn.ToString() : "",
                phase = recovering ? Returns.Latest.Phase : FighterPhase.Ready,
                pose = recovering ? Returns.SeenAt : 0, examples = recovering ? Returns.Count : Streak,
                expected = next, committed = lastTick, clip = anticipated.name, anticipated = anticipated,
                distance = distance, choice = evade ? "step" : "guard", plan = plan, outcome = "committed",
                side = evade ? (side.x > 0f ? 1 : -1) : 0
            };
            Returns.Consume();
            release = next + Ticks(evade ? .14f : .25f);
            if (timed)
            {
                open.scheduled = Mathf.Max(lastTick, next + third.Impact - Ticks(.10f));
                release = Mathf.Max(release, open.scheduled + Ticks(.08f));
            }
            if (recovering && Returns.Latest.Phase == FighterPhase.Guard)
            {
                int a = Returns.Earlier.DelayToImpact, b = Returns.Latest.DelayToImpact;
                if (!evade)
                    release = next + Mathf.Clamp(Mathf.Max(a, b) + Ticks(.04f), Ticks(.25f), Ticks(.35f));
                else if (plan > 0 && a > 0 && b > 0)
                {
                    // Decide now, including which side and when to move. Use
                    // only the previous contacts, even if the player switches
                    // to a faster attack, changes direction, or waits instead.
                    int impact = next + Mathf.Min(Ticks(.32f), (a + b) / 2);
                    open.scheduled = Mathf.Max(lastTick, impact - Ticks(.14f));
                    release = Mathf.Max(release, open.scheduled + Ticks(.08f));
                }
            }
            expiry = next + Ticks(.38f);
            due = 0;
            if (wagers.Count >= DuelRecording.ExchangeLimit) { wagers.Dequeue(); Dropped++; }
            wagers.Enqueue(open);
            recent = open;
            Predictions++;
            if (open.scheduled <= lastTick)
                intent = evade ? Footwork() : new OpponentIntent(DuelTacticMove.Guard);
            return true;
        }

        private OpponentIntent Footwork() => new(DuelTacticMove.Avoid, Vector2.right * open.side, DuelAction.Dodge,
            planId: open.plan, planTactic: open.plan != 0 ? LlmTacticsPlanner.BeatStep : null);

        internal bool WaitingForStep => open is { choice: "step", applied: 0 } && (open.plan > 0 || open.scheduled > 0);

        // The side is locked when the wager is made. A delayed landing can
        // suppress it, never turn it into a threat dodge or choose another side.
        internal bool ReleaseStep(int activePlan, out OpponentIntent intent)
        {
            intent = default;
            if (!WaitingForStep) return false;
            if (!Committed || open.plan > 0 && activePlan != open.plan)
            {
                Unavailable();
                return false;
            }
            if (lastTick >= open.scheduled) intent = Footwork();
            return true;
        }

        internal bool KeepGuard => Committed && open.choice == "guard";

        // A block earns one short reply window. It still requires a legal, fresh lesson,
        // normal movement readiness and normal range. No additional chase is granted.
        internal bool AnswerReady => answerAt > 0 && lastTick >= answerAt && open == null;
        internal bool Preparing => answerAt > lastTick && open == null;
        internal void AnswerStarted(DuelFighter fighter, int step, int planId = 0, int airExample = 0)
        {
            if (!AnswerReady || fighter.Move == null || recent.anticipated != fighter.Move) return;
            answerAt = 0;
            answering = recent;
            answerVersion = fighter.ActionVersion;
            answering.answer = step;
            answering.answerPlan = planId;
            answering.airExample = airExample;
            answering.answerClip = fighter.Move.name;
        }

        internal void AnswerContact(int version, StrikeResult result)
        {
            if (answering == null || version != answerVersion || result == StrikeResult.None) return;
            answering.answerContact = lastTick;
            answering.answerResult = result.ToString();
            answering = null;
        }

        internal void RecordExecution(int step, DuelFighter fighter, bool started, int issuedPlan = 0)
        {
            if (open == null || open.applied != 0 || step < open.committed) return;
            if (step < open.scheduled && !started && (fighter.Phase is FighterPhase.Ready or FighterPhase.Guard ||
                open.trigger == "interval" && fighter.Phase == FighterPhase.Recovery))
                return;
            if (fighter.Phase == FighterPhase.Landing && step < release) return;
            if (fighter.Phase == FighterPhase.Ready && !started && step < release &&
                (WaitingForStep || open.choice == "guard" && step > open.committed)) return;
            if (open.choice == "guard" ? fighter.Phase == FighterPhase.Guard :
                started && fighter.Phase == FighterPhase.Dodge && fighter.DirectionalDodgeMove == DuelTacticMove.Avoid &&
                open.plan == issuedPlan)
            {
                open.applied = step;
                if (open.plan > 0) ModelSteps++;
                return;
            }
            Unavailable();
        }

        private void Unavailable()
        {
            open.outcome = "unavailable";
            open = null;
            Predictions--;
        }

        private void Settle(string reason, StrikeResult result, int contact)
        {
            if (open.applied == 0)
            {
                Predictions--;
                reason = "unavailable";
            }
            open.outcome = Last = reason;
            open.contact = contact;
            open.result = result.ToString();
            if (reason == "covered")
            {
                Correct++;
                consecutive++;
                if (open.choice == "guard" && result == StrikeResult.Guarded)
                    answerAt = lastTick + Ticks(.12f + (Correct % 3) * .02f);
            }
            else consecutive = 0;
            if (reason is "changed" or "no_contact" or "beaten")
            {
                Tricked++;
                Returns.Disprove(open.anticipated);
                // The next confirmed opener can be evidence number one. Do
                // not pair it with the last example from a disproved rhythm.
                first = second = third = default;
                due = Streak = period = 0;
                doubt = lastTick + Ticks(.30f);
                retry = lastTick + Ticks(2.5f);
            }
            open = null;
        }
    }
}
