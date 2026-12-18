using System;
using UnityEngine;
using Motion = DemonsWithin.DuelFootwork.Motion;

namespace DemonsWithin
{
    // Only completed simulation steps feed this observer. A round never inherits permission to attack.
    internal sealed class DuelMirror
    {
        [Serializable]
        internal sealed class Summary
        {
            public int playerOpeners, playerStarts, demonOpeners, demonStarts, gapMs, chainLimit;
            public int firstPlayerStep, firstDemonStep, lastPlayerStep, lastDemonStep;
            public string motion, state;
            public Summary Copy() => (Summary)MemberwiseClone();
        }

        private readonly DuelFootwork feet = new();
        private Motion motion => feet.Confirmed;
        internal int GuardObservedAt => feet.GuardObservedAt;
        internal int GuardConfirmedAt => feet.GuardConfirmedAt;
        private float blockedTime;
        private int orbitSide;
        private bool retreating;
        private float silence, sinceOpener, sinceReply, typicalGap, delay, replyInterval;
        private StringDepth depth;

        // One observed string contributes one sample. Seeing its first move
        // says nothing yet about whether the player chose to stop there.
        internal struct StringDepth
        {
            private float estimate, previous;
            private int inProgress;

            internal int Limit => Mathf.Clamp(Mathf.RoundToInt(estimate), 1, 5);

            internal void Begin()
            {
                End(false);
                previous = estimate;
                inProgress = 1;
            }

            internal void Continue(int length)
            {
                if (inProgress == 0 || length <= inProgress) return;
                inProgress = length;
                estimate = Sample(length);
            }

            internal void End(bool interrupted)
            {
                if (inProgress == 0) return;
                if (!interrupted || inProgress > 1) estimate = Sample(inProgress);
                inProgress = 0;
            }

            private float Sample(int length) =>
                previous <= 0 ? length : Mathf.Lerp(previous, length, .55f);
        }
        internal int PendingSince { get; private set; }
        private bool pending;
        internal bool AnswerPending => pending;
        private int committedDepth;
        private Summary stats = new();
        internal DuelPersonality Personality;
        internal readonly DuelCadence Cadence = new();
        internal readonly DuelAirMemory Air = new();
        internal readonly DuelSequenceMemory Sequences = new();
        internal const float QuietSeconds = 2.8f;
        internal bool Engaged => stats.playerOpeners > 0 && silence < QuietSeconds;
        internal bool Holding { get; private set; }
        internal int Limit => depth.Limit;
        internal string Label => stats.playerOpeners == 0 ? "等你先出手" :
            !Engaged ? "收手对峙" : pending ? "观察起手节奏" : "跟随你的步法";
        internal string Detail => motion switch
        {
            Motion.Guard => "看到你架起防御，跟着守住。",
            Motion.Left or Motion.Right => "顺着你的横移节奏绕步。",
            Motion.Out => "你拉开距离，它也收步。",
            Motion.In => "你靠近试探，它侧移观察。",
            _ => stats.playerOpeners == 0 ? "本局还没看到你起招，先保持距离。" :
                $"已看过 {stats.playerOpeners} 次起手，等你再次出招。"
        };

        internal Summary Snapshot()
        {
            stats.gapMs = Mathf.RoundToInt(typicalGap * 1000);
            stats.chainLimit = Limit;
            stats.motion = motion.ToString();
            stats.state = !Engaged ? "watch" : pending ? "respond" : "settle";
            return stats.Copy();
        }

        internal void Reset()
        {
            stats = new Summary();
            Personality = null;
            Cadence.Clear();
            Air.Clear();
            Sequences.Clear();
            feet.Clear();
            replyInterval = blockedTime = PendingSince = 0;
            orbitSide = 0;
            retreating = false;
            silence = sinceOpener = sinceReply = typicalGap = delay = 0f;
            depth = default;
            committedDepth = 0;
            pending = Holding = false;
        }

        internal void Observe(DuelFighter player, DuelFighter demon, int playerBefore, int demonBefore,
            int step, float delta, bool threat)
        {
            // Count the player's decision to stop. Time spent unable to act after our
            // own hit or posture break cannot be evidence that they backed off.
            // A second matching approach can only be confirmed at the end of
            // recovery. Keep that pending response through the connected move.
            // Ordinary attacks retain the original quiet deadline.
            bool finishing = Sequences.ConfirmingLead && player.Move != null && !player.CanAct &&
                (player.CurrentStrikeResult is StrikeResult.Hit or StrikeResult.Guarded);
            if (!finishing && player.Phase is not (FighterPhase.Stagger or FighterPhase.Broken)) silence += delta;
            Air.Observe(player, playerBefore, step);
            sinceOpener += delta;
            sinceReply += delta;
            delay -= delta;
            blockedTime = demon.WantsMovement && demon.ActualVelocity.sqrMagnitude < .04f
                ? blockedTime + delta : 0f;
            if (blockedTime >= .16f && orbitSide != 0)
            {
                orbitSide = -orbitSide;
                blockedTime = 0f;
            }
            if (threat || !demon.CanAct || demon.IsAirborne)
                orbitSide = 0;
            if (!Engaged) pending = false;
            bool reply = demon.ActionVersion != demonBefore && demon.Move != null;
            if (reply)
            {
                stats.demonStarts++;
                stats.lastDemonStep = step;
                if (demon.IsGroundOpener)
                {
                    // A new player windup initially looks like a single strike. It must
                    // not shorten an answer that was already under way on the previous beat.
                    committedDepth = Limit;
                    if (++stats.demonOpeners == 1) stats.firstDemonStep = step;
                    sinceReply = 0f;
                    pending = false;
                }
            }

            if (player.ActionVersion != playerBefore && player.Move != null)
            {
                stats.playerStarts++;
                stats.lastPlayerStep = step;
                if (player.IsGroundOpener)
                {
                    Cadence.Observe(step, player.Move, player.ActionVersion,
                        Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude);
                    if (++stats.playerOpeners == 1) stats.firstPlayerStep = step;
                    else if (sinceOpener <= 5f)
                        typicalGap = typicalGap == 0f ? sinceOpener : Mathf.Lerp(typicalGap, sinceOpener, .45f);
                    // Collapse a burst into one opportunity. A late response cannot build up a queue.
                    if (!pending)
                    {
                        // An extra opener can teach us the next tempo. It must not release an
                        // earlier decision while the new animation has yet to be recognised.
                        PendingSince = step;
                        replyInterval = Mathf.Min(1.9f, .8f * typicalGap);
                        delay = typicalGap == 0f ? .32f : Mathf.Clamp(typicalGap * .22f, .18f, .55f);
                        delay += Personality?.Hesitation ?? 0f;
                    }
                    pending = true;
                    sinceOpener = 0f;
                    depth.Begin();
                }
                else if (player.ComboLength > 1) depth.Continue(player.ComboLength);
                silence = 0f;
            }
            if (player.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
                depth.End(true);
            else if (player.Move == null && !player.IsAirborne && (player.CanAct || player.Phase == FighterPhase.Dodge))
                depth.End(false);

            var previous = motion;
            var lead = feet.Observe(player, demon, step, delta, threat,
                player.ActionVersion != playerBefore && player.IsGroundOpener);
            if (Personality != null)
                Sequences.Observe(player, playerBefore, step, delta, lead,
                    Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude, Air,
                    stats.playerOpeners);
            if (motion != previous) orbitSide = 0;
            if (motion != Motion.Out) retreating = false;
        }

#if UNITY_EDITOR
        // Rejected experiment, suite 80 only. A new segment already resets silence.
        internal void TrialExtendContact() => silence = Mathf.Min(silence, QuietSeconds - .70f);
#endif

        internal void RecoverTurn(int step)
        {
            if (!Engaged) return;
            if (!pending) PendingSince = step;
            pending = true;
            delay = Mathf.Min(delay, .08f);
            replyInterval = Mathf.Min(replyInterval, .44f);
        }

        internal bool Hold(DuelFighter fighter, float distance, bool learnedCounter, out OpponentIntent intent,
            bool retry = false)
        {
            intent = default;
            bool continuing = fighter.Move != null || fighter.IsAirborne;
            bool allow = continuing ? fighter.ComboLength < Mathf.Max(committedDepth, learnedCounter ? 2 : 1) :
                retry || pending && delay <= 0 && (stats.demonOpeners == 0 || sinceReply >= replyInterval);
            Holding = !Engaged || !allow;
            if (!Holding) orbitSide = 0;
            if (!Holding || !fighter.CanAct || fighter.IsAirborne) return Holding;
            if (motion is Motion.Left or Motion.Right)
            {
                if (orbitSide == 0) orbitSide = motion == Motion.Left ? -1 : 1;
                intent = new OpponentIntent(DuelTacticMove.Circle, Vector2.right * (.9f * orbitSide), gait: feet.Gait);
                return true;
            }
            retreating = motion == Motion.Out && distance < (retreating ? 4.2f : 3.8f);
            intent = motion switch
            {
                Motion.Guard => new OpponentIntent(DuelTacticMove.Guard),
                Motion.Out when retreating => new OpponentIntent(DuelTacticMove.Retreat, Vector2.down * .48f),
                Motion.In when distance > 2f && feet.Sustained < .54f =>
                    new OpponentIntent(DuelTacticMove.Circle, Vector2.right * (Personality?.Side == -1 ? -.42f : .42f)),
                _ => default
            };
            return true;
        }
    }
}
