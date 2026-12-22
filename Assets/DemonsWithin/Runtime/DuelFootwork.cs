using UnityEngine;

namespace DemonsWithin
{
    // All headings are relative to the actor facing the rival, never the camera.
    // A sample is taken after movement has gone through the character controller.
    internal sealed class DuelFootwork
    {
        internal enum Motion { Still, Guard, Left, Right, In, Out }

        internal readonly struct Lead
        {
            internal readonly Motion Direction;
            internal readonly DuelGait Gait;
            internal readonly int Begin, Stop, End;
            internal int Moving => Stop - Begin;
            internal int Pause => End - Stop;
            internal bool Valid => Moving > 0;
            internal int Side => Direction == Motion.Left ? -1 : Direction == Motion.Right ? 1 : 0;

            internal Lead(Motion direction, DuelGait gait, int begin, int stop, int end)
            {
                Direction = direction;
                Gait = gait;
                Begin = begin;
                Stop = stop;
                End = end;
            }

            internal bool Similar(Lead other, float delta) => Valid && other.Valid &&
                Direction == other.Direction && Gait == other.Gait &&
                Mathf.Abs(Moving - other.Moving) * delta <= .12f + Mathf.Min(Moving, other.Moving) * delta * .45f &&
                Mathf.Abs(Pause - other.Pause) * delta <= .14f + Mathf.Min(Pause, other.Pause) * delta * .4f;
        }

        private Motion candidate, lastStride;
        private DuelGait pace, lastGait;
        private int since, first, last;
        private float lastGap;
        internal float GapRate { get; private set; }
        internal Motion Confirmed { get; private set; }
        internal DuelGait Gait { get; private set; }
        internal float Sustained { get; private set; }
        internal float ConfirmedFor { get; private set; }
        internal bool Changing => candidate != Confirmed;
        internal bool CheckingGuard => Changing && candidate == Motion.Guard && Sustained + .0001f >= .06f;
        internal int GuardObservedAt { get; private set; }
        internal int GuardConfirmedAt { get; private set; }

        internal void Clear()
        {
            candidate = Confirmed = lastStride = Motion.Still;
            Gait = pace = lastGait = DuelGait.Walk;
            first = last = since = GuardObservedAt = GuardConfirmedAt = 0;
            ConfirmedFor = Sustained = 0f;
            GapRate = lastGap = 0f;
        }

        internal static Motion Measure(DuelFighter actor, DuelFighter other)
        {
            if (!actor.CanAct || actor.IsAirborne) return Motion.Still;
            if (actor.Phase == FighterPhase.Guard) return Motion.Guard;
            if (!actor.WantsMovement) return Motion.Still;
            var axis = Vector3.ProjectOnPlane(other.transform.position - actor.transform.position, Vector3.up).normalized;
            float forward = Vector3.Dot(axis, actor.ActualVelocity);
            float side = Vector3.Dot(Vector3.Cross(Vector3.up, axis), actor.ActualVelocity);
            if (Mathf.Abs(side) > Mathf.Max(.55f, Mathf.Abs(forward))) return side > 0f ? Motion.Right : Motion.Left;
            if (Mathf.Abs(forward) > .55f) return forward > 0f ? Motion.In : Motion.Out;
            return Motion.Still;
        }

        // A sustained strafe can survive one short hitch. Stun, guard, a jump,
        // or a collision that prevents travel can never teach a deliberate pause.
        internal Lead Observe(DuelFighter actor, DuelFighter other, int step, float delta, bool threat, bool opened)
        {
            Motion next = Measure(actor, other);
            if (next is Motion.In or Motion.Out)
            {
                float gap = Vector3.ProjectOnPlane(actor.transform.position - other.transform.position, Vector3.up).magnitude;
                float metresPerSecond = (gap - lastGap) / Mathf.Max(.0001f, delta);
                // Only completed, continuous strides. A blink or a new
                // direction cannot provide the speed for this estimate.
                GapRate = next != candidate || Mathf.Abs(metresPerSecond) > 16f ? 0f :
                    Mathf.Lerp(GapRate, metresPerSecond, 1f - Mathf.Exp(-delta * 22f));
                lastGap = gap;
            }
            else GapRate = 0f;
            DuelGait gait = next is Motion.Still or Motion.Guard ? DuelGait.Walk : actor.Gait;
            if (next != candidate || pace != gait)
            {
                candidate = next;
                pace = gait;
                since = step;
                Sustained = 0f;
            }
            Sustained += delta;
            // Both actors have to brake through zero. A sustained reversal of
            // actual travel is already strong evidence, even before a full stride.
            bool turned = candidate == Motion.Right && Confirmed == Motion.Left ||
                candidate == Motion.Left && Confirmed == Motion.Right;
            float settle = turned ? .10f : .18f;
            var before = Confirmed;
            if (threat) Confirmed = Motion.Still;
            else if (Sustained + .0001f >= settle)
            {
                if (candidate == Motion.Guard && GuardObservedAt != since)
                {
                    GuardObservedAt = since;
                    GuardConfirmedAt = step;
                }
                Confirmed = candidate;
                Gait = pace;
            }
            // A newly observed pose resets Sustained before it is confirmed.
            // It must not restart the lifetime of the previous approach.
            ConfirmedFor = before == Confirmed ? ConfirmedFor + delta : Sustained;

            if (opened)
            {
                var lead = new Lead(lastStride, lastGait, first, last + 1, step);
                bool valid = first > 0 && lead.Moving * delta is >= .16f and <= 1.28f &&
                    lead.Pause * delta is >= 0f and <= .68f &&
                    (lead.Side != 0 || lead.Pause * delta >= .12f);
                first = 0;
                return valid ? lead : default;
            }
            if (!actor.CanAct || actor.Phase != FighterPhase.Ready || actor.IsAirborne)
                first = 0;
            else if (next != Motion.Still)
            {
                if (first == 0 || lastStride != next || lastGait != gait || (step - last - 1) * delta > .06f)
                    first = step;
                last = step;
                lastStride = next;
                lastGait = gait;
            }
            else if (actor.WantsMovement && (step - last) * delta > .06f) first = 0;
            return default;
        }
    }
}
