using System;
using UnityEngine;

namespace DemonsWithin
{
    [Serializable]
    internal sealed class DuelSteeringSettings
    {
        [Header("Thumb speed · stick lengths per second")]
        [Min(.1f)] public float Push = 5.6f;
        [Min(.1f)] public float EaseOff = 7.2f;
        [Min(.1f)] public float Reverse = 22.5f;
        [Min(45f)] public float TurnDegrees = 490f;
        [Header("Spacing · metres")]
        [Min(.5f)] public float Near = 1.52f;
        [Min(.5f)] public float Far = 2.54f;
        [Min(.1f)] public float BrakeDistance = 1.38f;
        [Min(.1f)] public float EdgeClearance = .72f;
        [Header("Commitments · seconds")]
        [Min(.05f)] public float SideHold = .62f;
        [Min(.02f)] public float LookAhead = .16f;
        [Min(.02f)] public float ProbeInterval = .10f;
        [Range(0f, .25f)] public float SetupPause = .16f;
        [Range(0f, .25f)] public float MinSideStep = .12f;
        [Range(0f, .8f)] public float ApproachAngle = .52f;
    }

    // The steering layer owns the thumb, never the transform, hit boxes or
    // action timers. It advances on combat time only, including in headless QA.
    internal sealed class DuelStickDriver
    {
        private readonly RaycastHit[] hits = new RaycastHit[8];
        private DuelStick stick;
        private DuelTacticMove last;
        private float held, changeIn, ahead, shiftIn, left, right, checkIn, stall;
        private int side, echoSign;
        private bool lastMirror, lastCut;
        internal DuelStick Current => stick;
        internal int Side => side;
        internal int Detours { get; private set; }
        internal float SteeringTime => held;
        internal float SideBias { get; private set; }

        internal void Reset()
        {
            Release();
            Detours = 0;
            SideBias = 0f;
        }

        internal void Release()
        {
            stick = default;
            last = DuelTacticMove.None;
            held = changeIn = checkIn = stall = shiftIn = 0f;
            side = echoSign = 0;
            lastMirror = lastCut = false;
        }

        internal void Outcome(int direction, float reward)
        {
            if (direction != 0)
                SideBias = Mathf.Clamp(SideBias * .72f + Mathf.Sign(direction) * reward * .48f, -.95f, .95f);
        }

        internal DuelStick Drive(DuelFighter actor, DuelFighter target, OpponentIntent intent, bool mirror,
            DuelStrideProfile style, DuelSteeringSettings cfg, float dt)
        {
            Vector3 aim = Vector3.ProjectOnPlane(target.transform.position - actor.transform.position, Vector3.up);
            float distance = aim.magnitude;
            Vector3 forward = distance > .01f ? aim / distance : actor.transform.forward;
            Vector3 lateral = Vector3.Cross(Vector3.up, forward);
            float theirSide = Vector3.Dot(target.ObservedWalk, lateral);
            float away = Vector3.Dot(target.ObservedWalk, forward);
            float ourSide = Vector3.Dot(actor.ObservedWalk, lateral);
            bool orbit = intent.Move == DuelTacticMove.Circle;
            bool cut = intent.PlanTactic == DuelApproach.Cut;
            bool first = last != intent.Move || mirror != lastMirror || cut != lastCut;
            held = first ? dt : held + dt;
            changeIn -= dt;
            checkIn -= dt;
            shiftIn -= dt;
            stall = !first && stick.Moving && actor.WantsMovement && actor.ActualVelocity.sqrMagnitude < .045f ?
                stall + dt : 0f;
            int requested = Math.Sign(intent.Movement.x);
            bool reversed = mirror && orbit && requested != 0 && requested != echoSign;
            if (first || reversed || checkIn <= 0f || stall >= .14f)
            {
                float see = Mathf.Max(cfg.EdgeClearance + .45f, Mathf.Max(1.35f, actor.ActualVelocity.magnitude * .38f));
                left = Room(actor, target, -lateral, see);
                right = Room(actor, target, lateral, see);
                ahead = Room(actor, target, intent.Move == DuelTacticMove.Retreat ? -forward : forward, see);
                checkIn = cfg.ProbeInterval;
                float momentum = Mathf.Clamp(ourSide * .42f, -1f, 1f);
                // A cut should meet a moving target. A stationary target
                // leaves room to copy which side usually precedes an attack.
                float cross = cut ? Mathf.Clamp(theirSide * .68f, -2f, 2f) : 0f;
                float preference = cut ? style.EntrySide * .85f + style.Side * .35f : style.Side * 1.35f;
                float score = (right - left) * 2.4f + momentum + preference + SideBias + cross;
                if (Mathf.Abs(score) < .04f)
                {
                    // Near a tie, keep the turn or the rival's visible heading.
                    float facing = Vector3.Dot(lateral, target.transform.forward);
                    score = side != 0 ? side : Mathf.Abs(facing) > .06f ? facing : 1f;
                }
                int preferred = mirror && orbit && requested != 0 ? requested : score < 0f ? -1 : 1;
                if (side == 0 || reversed || first && (changeIn <= 0f || cut))
                {
                    side = preferred;
                    changeIn = cfg.SideHold;
                }
                float room = side > 0 ? right : left, other = side > 0 ? left : right;
                if ((orbit || cut || ahead < cfg.EdgeClearance) &&
                    (room < cfg.EdgeClearance || stall >= .14f) && other > room + .25f)
                {
                    side = -side;
                    changeIn = cfg.SideHold;
                    stall = 0f;
                    Detours++;
                }
                else if (mirror && orbit && changeIn <= 0f && side != preferred && other > cfg.EdgeClearance + .45f)
                {
                    side = preferred;
                    changeIn = cfg.SideHold;
                }
                echoSign = requested;
            }

            Vector2 wish = intent.Movement;
            DuelGait gait = intent.Gait;
            float barrier = Mathf.InverseLerp(.12f, cfg.EdgeClearance, ahead);
            if (orbit)
            {
                float lead = Mathf.Clamp(away * cfg.LookAhead, -.48f, .48f);
                float comfort = Mathf.Clamp(style.OpenerRange + .30f - style.Advance * .20f, cfg.Near, cfg.Far);
                float correction = Mathf.Clamp((distance + lead - comfort) * .63f, -.60f, .58f);
                if (mirror)
                {
                    // Passive matching never closes on a player who has not
                    // attacked. No scripted pauses during their long stride.
                    correction = Mathf.Clamp((distance - cfg.Near) * .45f, -.35f, 0f);
                }
                else if (intent.PlanId == 0 && wish.y < 0f) correction = Mathf.Min(correction, wish.y);
                if (correction > 0f) correction *= barrier;
                float length = mirror ? Mathf.Lerp(wish.magnitude, style.Pace, style.Confidence * .48f) :
                    Mathf.Clamp(.32f + .55f * style.Pace + .10f * Mathf.Abs(correction) -
                        .11f * Mathf.Clamp01(held / Mathf.Max(.25f, style.Stride)), .45f, .98f);
                if (intent.PlanId != 0) length *= Mathf.Clamp(wish.magnitude, .38f, 1f);
                wish = new Vector2(side, correction).normalized * length;
            }
            else if (intent.Move == DuelTacticMove.Chase)
            {
                float lead = Mathf.Clamp(theirSide * cfg.LookAhead / Mathf.Max(1f, distance), -.45f, .45f);
                float mix = Mathf.InverseLerp(4.7f, 1.7f, distance);
                float angle = cut ? side * (.45f + mix * .50f + style.Diagonal * .20f + style.EntryAngle * .22f) :
                    Mathf.Abs(wish.x) > .01f ? wish.x : lead * .60f;
                if (!cut && !mirror && intent.PlanId == 0 && Mathf.Abs(wish.x) < .01f && barrier >= 1f)
                    angle += style.EntrySide * mix * cfg.ApproachAngle;
                float slow = Mathf.InverseLerp(1.18f, 1.18f + cfg.BrakeDistance, distance + away * .10f);
                float entry = Mathf.Lerp(.44f, .75f, style.MovingAttack);
                entry = Mathf.Lerp(entry, Mathf.Clamp(style.EntryPace, .34f, .95f), style.EntryWeight * .65f);
                float speed = Mathf.Lerp(entry, 1f, slow) * wish.magnitude;
                if (barrier < 1f) angle = Mathf.Lerp(side * 1.4f, angle, barrier);
                wish = new Vector2(angle, Mathf.Lerp(.18f, 1f, barrier)).normalized * speed;
                // A target hovering around 2.1 / 3.35 metres must not toggle
                // walk-run or run-sprint with every small range correction.
                if (!first && stick.Moving && stick.Gait != gait &&
                    (shiftIn > 0f || Mathf.Abs(distance - (gait == DuelGait.Sprint ||
                        stick.Gait == DuelGait.Sprint ? 3.35f : 2.1f)) < .14f))
                    gait = stick.Gait;
            }
            else if (intent.Move == DuelTacticMove.Retreat && barrier < 1f)
                wish = new Vector2(side * (1f - barrier), -barrier).normalized * wish.magnitude;
            if (gait != stick.Gait || !stick.Moving) shiftIn = .22f;
            stick = Refine(stick, wish, gait, actor, cfg, dt);
            last = intent.Move;
            lastMirror = mirror;
            lastCut = cut;
            return stick;
        }

        private static DuelStick Refine(DuelStick old, Vector2 wish, DuelGait gait, DuelFighter actor,
            DuelSteeringSettings cfg, float dt)
        {
            float target = Mathf.Clamp01(wish.magnitude);
            if (target <= .10f) return default;
            float from = old.Axis.magnitude * actor.GaitSpeed(old.Gait) / actor.GaitSpeed(gait);
            bool flip = old.Moving && Vector2.Dot(old.Axis.normalized, wish.normalized) < -.65f;
            if (flip)
            {
                // Sweep back through a light hold before pushing the opposite
                // way. Crossing the centre must not repeatedly restart a walk.
                float remaining = old.Axis.magnitude - cfg.Reverse * dt;
                if (remaining >= .115f) return new DuelStick(old.Axis.normalized * remaining, old.Gait);
            }
            float rate = target > from ? cfg.Push : cfg.EaseOff;
            float amount = Mathf.MoveTowards(flip ? 0f : from, target, rate * dt);
            Vector2 heading = wish.normalized;
            if (old.Moving && !flip)
            {
                float radians = cfg.TurnDegrees * Mathf.Deg2Rad * dt;
                Vector2 turned = Vector3.RotateTowards(old.Axis.normalized, heading, radians, 0f);
                heading = turned.normalized;
            }
            // A deliberate reversal passes through zero physical speed in
            // DuelFighter.Walk. Do not insert a false "released" input frame.
            return new DuelStick(heading * Mathf.Max(.115f, amount), gait);
        }

        internal Vector2 OpenSide(DuelFighter actor, DuelFighter rival, Vector2 preferred, bool wide)
        {
            Vector3 axis = Vector3.ProjectOnPlane(rival.transform.position - actor.transform.position, Vector3.up).normalized;
            Vector3 across = Vector3.Cross(Vector3.up, axis) * preferred.x;
            Vector3 along = axis * preferred.y;
            float reach = wide ? 2.15f : 1.08f;
            float room = Room(actor, rival, along + across, reach);
            return room < reach - .12f && Room(actor, rival, along - across, reach) > room + .22f
                ? new Vector2(-preferred.x, preferred.y) : preferred;
        }

        private float Room(DuelFighter actor, DuelFighter rival, Vector3 axis, float reach)
        {
            float radius = actor.SteeringRadius;
            int count = Physics.SphereCastNonAlloc(actor.transform.position + Vector3.up * (radius + .28f),
                radius * .86f, axis, hits, reach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float free = reach;
            for (int i = 0; i < count; i++)
            {
                ref RaycastHit hit = ref hits[i];
                Transform obstacle = hit.collider.transform;
                if (obstacle.IsChildOf(actor.transform) || obstacle.IsChildOf(rival.transform) ||
                    Mathf.Abs(hit.normal.y) > .7f) continue;
                free = Mathf.Min(free, hit.distance);
            }
            return free;
        }
    }

    public sealed partial class DuelFighter
    {
        internal float SteeringRadius => CapsuleRadius;
    }

    public sealed partial class DuelOpponent
    {
        [SerializeField] private DuelSteeringSettings steering = new();
        internal readonly DuelStickDriver Thumb = new();

        private OpponentIntent Steer(OpponentIntent intent, DuelFighter player, float dt)
        {
            bool match = intent.PlanId == 0 && Mirror?.Holding == true;
            bool preserve = intent.ExampleStep != 0 || intent.PlanTactic == "bait_step" ||
                intent.Action != DuelAction.None || fighter.IsAirborne || player.Phase == FighterPhase.Down ||
                intent.Move is not (DuelTacticMove.Chase or DuelTacticMove.Retreat or DuelTacticMove.Circle) ||
                intent.Movement.sqrMagnitude <= .01f || LiveTree.Threat ||
                intent.PlanId != 0 && intent.PlanTactic is not (DuelApproach.Orbit or DuelApproach.Cut or
                    DuelApproach.Draw or DuelApproach.Close);
#if UNITY_EDITOR
            preserve |= ExperimentIntent.HasValue || ExperimentMove.HasValue;
#endif
            if (preserve)
            {
                Thumb.Release();
                return intent;
            }
            DuelStrideProfile learned = Imitating && Mirror != null ? Mirror.Strides : default;
            var sample = Thumb.Drive(fighter, player, intent, match, learned, steering, dt);
            return intent.WithStick(sample);
        }
    }
}
