using UnityEngine;

namespace DemonsWithin
{
    // A sample lives for one combat step. Its basis belongs to the caller:
    // camera for the player, line to the rival for the opponent.
    internal readonly struct DuelStick
    {
        internal readonly Vector2 Axis;
        internal readonly DuelGait Gait;
        internal bool Moving => Axis.sqrMagnitude > .01f;

        internal DuelStick(Vector2 axis, DuelGait gait)
        {
            Axis = Vector2.ClampMagnitude(axis, 1f);
            Gait = gait;
        }

        // Small variations around a threshold must not keep restarting a gait.
        // Use one speed curve across gait changes, expressed in the chosen
        // gait's units. Walk, run and sprint still use the fighter's own limits.
        internal static DuelStick Analog(Vector2 raw, DuelStick previous, DuelFighter actor)
        {
            float length = Mathf.Min(1f, raw.magnitude);
            if (length < (previous.Moving ? .10f : .15f)) return default;
            float walk = actor.GaitSpeed(DuelGait.Walk);
            float run = actor.GaitSpeed(DuelGait.Run);
            float sprint = actor.GaitSpeed(DuelGait.Sprint);
            float speed = length <= .56f ? Mathf.Lerp(.14f * walk, walk, Mathf.InverseLerp(.10f, .56f, length)) :
                length <= .92f ? Mathf.Lerp(walk, run, Mathf.InverseLerp(.56f, .92f, length)) :
                Mathf.Lerp(run, sprint, Mathf.InverseLerp(.92f, 1f, length));
            DuelGait gait = length >= (previous.Moving && previous.Gait == DuelGait.Sprint ? .84f : .92f)
                ? DuelGait.Sprint : length >= (previous.Moving && previous.Gait != DuelGait.Walk ? .48f : .56f)
                ? DuelGait.Run : DuelGait.Walk;
            return new DuelStick(raw.normalized * (speed / actor.GaitSpeed(gait)), gait);
        }
    }

    public sealed partial class DuelFighter
    {
        internal float GaitSpeed(DuelGait gait) => gait == DuelGait.Sprint ? sprintSpeed :
            gait == DuelGait.Run ? runSpeed : moveSpeed;

        // Animancer's root speed naturally dips at foot contact. Read a few
        // completed steps of displacement, never an axis or an intended speed.
        private Vector3 observedWalk;
        internal Vector3 ObservedWalk => WantsMovement && Phase == FighterPhase.Ready && !IsAirborne ?
            observedWalk : Vector3.zero;

        private void SampleWalk(float dt)
        {
            Vector3 sample = ActualVelocity;
            if (!WantsMovement || sample.sqrMagnitude < .01f || Vector3.Dot(sample, observedWalk) <= 0f)
                observedWalk = sample;
            else
                observedWalk = Vector3.Lerp(observedWalk, sample, 1f - Mathf.Exp(-dt * 13f));
        }
    }
}
