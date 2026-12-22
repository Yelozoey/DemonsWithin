using System;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelMoveReport
    {
        // Per decision, not per frame. A replacement can inherit the trajectory,
        // but never its predecessor's distance, combat time or attack outcome.
        [Serializable]
        internal sealed class Travel
        {
            public int planId, continuedFrom, firstInput, lastInput, firstStep, lastStep, endedAt;
            public int inputSteps, movedSteps, blockedSteps, directionChanges, pauses, resumes;
            public int side, detours, afterHit, afterAttack;
            public int followedBy, followDamage, receivedDamage;
            public string followResult;
            public float commanded, moved, path, sideways, forward, backward, angle, initialRange, endRange;
            public float minPower, maxPower, setupSeconds;
            public bool movingAtStart;
            public string tactic, result, wait, pause;
            [NonSerialized] internal float Carried, Stall, DrawBack;
            [NonSerialized] private bool interrupted;
            [NonSerialized] private float arc;
            internal float Elapsed => Carried + commanded;
            internal string Caption => tactic switch
            {
                DuelApproach.Cut => side < 0 ? "向左斜切" : "向右斜切",
                DuelApproach.Orbit => side < 0 ? "向左绕步" : "向右绕步",
                DuelApproach.Draw => DrawBack > 0f ? "撤步引诱" : "上步试探",
                _ => "直线跟进"
            };

            internal void Interrupt(string reason)
            {
                if (!interrupted && firstStep != 0) pauses++;
                interrupted = true;
                pause = reason;
            }

            internal bool Sample(int step, float dt, Vector2 input, Vector2 velocity, float distance, float after,
                bool alreadyMoving, int reroutes)
            {
                if (lastInput == step) return lastStep == step;
                float power = input.magnitude;
                if (firstInput == 0)
                {
                    firstInput = step;
                    initialRange = distance;
                    movingAtStart = alreadyMoving;
                    minPower = power;
                }
                lastInput = step;
                bool setup = power < .1f && tactic is (DuelApproach.Close or DuelApproach.Cut);
                if (setup) setupSeconds += dt;
                ++inputSteps;
                commanded += dt;
                maxPower = Mathf.Max(maxPower, power);
                minPower = Mathf.Min(minPower, power);
                endRange = after;
                detours += reroutes;
                // Reject sideways skid in a chase, forward momentum in an orbit
                // and a step against the wall. A stop in a feint is intentional.
                bool travelling = tactic switch
                {
                    DuelApproach.Orbit => Mathf.Abs(velocity.x) > .16f && velocity.x * input.x > 0f,
                    DuelApproach.Cut => velocity.y > .12f && Mathf.Abs(velocity.x) > .12f && velocity.x * input.x > 0f,
                    DuelApproach.Draw => Mathf.Abs(velocity.y) > .12f && input.y * velocity.y > 0f,
                    _ => !setup && velocity.y > .16f
                };
                if (!travelling)
                {
                    if (power > .10f)
                    {
                        ++blockedSteps;
                        Stall += dt;
                    }
                    return false;
                }
                if (interrupted && firstStep > 0) resumes++;
                interrupted = false;
                Stall = 0f;
                if (firstStep == 0) firstStep = step;
                lastStep = step;
                ++movedSteps;
                moved += dt;
                path += velocity.magnitude * dt;
                forward += Mathf.Max(0f, velocity.y) * dt;
                backward += Mathf.Max(0f, -velocity.y) * dt;
                sideways += Mathf.Abs(velocity.x) * dt;
                if (tactic is DuelApproach.Orbit or DuelApproach.Cut)
                {
                    int direction = Math.Sign(velocity.x);
                    if (side != 0 && direction != side) directionChanges++;
                    side = direction;
                    arc += Mathf.Abs(velocity.x) * dt / Mathf.Max(.5f, distance);
                    angle = arc * Mathf.Rad2Deg;
                }
                return true;
            }

            internal string Note()
            {
                string reason = Row.Translate(result ?? wait);
                if (movedSteps == 0)
                    return !string.IsNullOrEmpty(wait) && wait != result ?
                        reason + " · " + Row.Translate(wait) : reason;
                string source = continuedFrom > 0 ? $"承接第 {continuedFrom} 条，" :
                    movingAtStart ? "接手已有移动，" : "";
                string turn = side != 0 ? $"，横移 {sideways:F2} 米" : "";
                string stop = pauses > 0 ? $"，中断 {pauses} 次、恢复 {resumes} 次" : "";
                if (setupSeconds > 0) stop += $"，停步 {setupSeconds:F2} 秒";
                string then = followedBy > 0 ? $"，随后第 {followedBy} 条{Row.Translate(followResult)}" :
                    afterAttack > 0 ? "，随后起手" : "";
                if (afterHit > 0) then += $"，随后承伤 {receivedDamage} 点";
                return $"{source}实际移动 {moved:F2} 秒，走过 {path:F2} 米{turn}{stop} · {reason}{then}";
            }
        }

        // Bind only the first physically started follow-up by its combat step.
        // This does not change the attack's own model/local provenance.
        [NonSerialized] internal Travel BeforeStrike;
        [NonSerialized] internal DuelStickDriver Steering;

        private void ConnectTravel(Row upcoming)
        {
            if (upcoming.player || !upcoming.attack || BeforeStrike == null) return;
            if (BeforeStrike.afterAttack == upcoming.step && BeforeStrike.followedBy == 0)
            {
                BeforeStrike.followedBy = upcoming.id;
                upcoming.followedTravel = BeforeStrike.planId;
            }
            BeforeStrike = null;
        }

        private void ResolveTravel(Row strike)
        {
            if (strike.player || strike.followedTravel <= 0 || strike.followedTravel >= strike.id ||
                strike.resolvedAt <= 0) return;
            var route = moves[strike.followedTravel - 1].travel;
            if (route == null || route.followedBy != strike.id) return;
            // Credit the first resolved contact once, even for a multi-hit clip.
            if (route.followResult == null && route.afterHit == 0 && route.side != 0 && route.moved >= .08f)
            {
                if (strike.strike == "Hit" && strike.damage > 0) Steering?.Outcome(route.side, .65f);
                else if (strike.strike is "Miss" or "Dodged" or "Parried" or "Mikiri")
                    Steering?.Outcome(route.side, -.35f);
            }
            route.followResult = strike.strike;
            route.followDamage = strike.damage;
        }
    }
}
