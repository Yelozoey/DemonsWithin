using UnityEngine;

namespace DemonsWithin
{
    // Only completed movement is evidence. No raw keys, attack root motion,
    // knockback, jump or running against a wall in the movement averages.
    internal struct DuelStrideProfile
    {
        private float samples, stride, rest, side, pressure, diagonal, pace, runs;
        private float typicalStride, typicalRest, range, movingOpeners;
        private float openingPause, entrySide, entryAngle, approachStrength, lastSide, lastApproach;
        private int strides, pauses, openers, entries;
        internal float EntryWeight => Mathf.Clamp01(entries / 3f);
        internal float EntrySide => entrySide * EntryWeight;
        internal float EntryAngle => entryAngle * EntryWeight;
        internal float EntryPace => Mathf.Lerp(.70f, approachStrength, EntryWeight);
        internal float PreAttackRest => openingPause * EntryWeight;
        internal float Confidence => Mathf.Clamp01(samples / 1.6f);
        internal float Side => side * Confidence;
        internal float Advance => pressure * Confidence;
        internal float Diagonal => Mathf.Lerp(.32f, diagonal, Confidence);
        internal float Pace => Mathf.Lerp(.82f, pace, Confidence);
        internal float Runs => Mathf.Lerp(.35f, runs, Confidence);
        internal float Stride => Mathf.Lerp(1.12f, typicalStride, Mathf.Clamp01(strides / 3f));
        internal float Pause => Mathf.Lerp(.18f, typicalRest, Mathf.Clamp01(pauses / 3f));
        internal float OpenerRange => Mathf.Lerp(1.72f, range, Mathf.Clamp01(openers / 3f));
        internal float MovingAttack => Mathf.Lerp(.5f, movingOpeners, Mathf.Clamp01(openers / 3f));

        internal void Observe(DuelFighter actor, DuelFighter rival, bool opened, float dt)
        {
            Vector3 line = Vector3.ProjectOnPlane(rival.transform.position - actor.transform.position, Vector3.up);
            if (opened && !actor.IsAirborne && actor.Move?.Action != DuelAction.BlinkStrike)
            {
                float weight = 1f / Mathf.Min(++openers, 6);
                range = Mathf.Lerp(range, Mathf.Clamp(line.magnitude, 1.15f, 2.7f), weight);
                movingOpeners = Mathf.Lerp(movingOpeners, stride > .10f ? 1f : 0f, weight);
                if (stride > .10f || rest is > .04f and <= 1.20f)
                {
                    float entryWeight = 1f / Mathf.Min(++entries, 6);
                    openingPause = Mathf.Lerp(openingPause, Mathf.Min(.55f, rest), entryWeight);
                    entrySide = Mathf.Lerp(entrySide, lastSide, entryWeight);
                    entryAngle = Mathf.Lerp(entryAngle, Mathf.Abs(lastSide), entryWeight);
                    approachStrength = Mathf.Lerp(approachStrength, lastApproach, entryWeight);
                    RecordRest(rest);
                    if (stride >= .14f) RecordStride();
                }
            }
            if (!actor.CanAct || actor.IsAirborne || actor.Phase == FighterPhase.Guard || line.sqrMagnitude < .01f)
            {
                stride = rest = 0f;
                return;
            }
            if (!actor.WantsMovement)
            {
                if (stride >= .14f)
                {
                    RecordStride();
                    rest = dt;
                }
                else if (rest > 0f) rest += dt;
                stride = 0f;
                return;
            }
            float speed = actor.ActualVelocity.magnitude;
            if (speed < .52f)
            {
                stride = rest = 0f;
                return;
            }
            if (rest is >= .06f and <= 1.2f) RecordRest(rest);
            rest = 0f;
            stride += dt;
            if (stride < .10f) return;
            Vector3 unit = actor.ActualVelocity / speed;
            line.Normalize();
            float x = Vector3.Dot(unit, Vector3.Cross(Vector3.up, line));
            float forward = Vector3.Dot(unit, line);
            float strength = Mathf.Clamp01(speed / actor.GaitSpeed(actor.Gait));
            float blend = stride - dt < .10f ? 1f : 1f - Mathf.Exp(-dt * 15f);
            lastSide = Mathf.Lerp(lastSide, x, blend);
            lastApproach = Mathf.Lerp(lastApproach, strength, blend);
            Measure(x, forward, strength, actor.Running, dt);
        }

        internal void Measure(float x, float y, float strength, bool running, float dt)
        {
            if (dt <= 0f) return;
            samples = Mathf.Min(3f, samples + dt);
            float weight = dt / samples;
            side = Mathf.Lerp(side, x, weight);
            pressure = Mathf.Lerp(pressure, y, weight);
            diagonal = Mathf.Lerp(diagonal, 2f * Mathf.Abs(x * y), weight);
            pace = Mathf.Lerp(pace, Mathf.Clamp(strength, .22f, 1f), weight);
            runs = Mathf.Lerp(runs, running ? 1f : 0f, weight);
        }

        private void RecordStride() =>
            typicalStride = Mathf.Lerp(typicalStride, Mathf.Min(2.6f, stride), 1f / Mathf.Min(++strides, 6));

        private void RecordRest(float seconds)
        {
            typicalRest = Mathf.Lerp(typicalRest, Mathf.Min(.65f, seconds), 1f / Mathf.Min(++pauses, 6));
        }
    }
}
