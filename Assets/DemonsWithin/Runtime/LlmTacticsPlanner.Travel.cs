using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal DuelMoveReport.Travel Travel => plan?.Travel;
        internal bool LiveBlink => plan is { LiveMove: true } && plan.Names[0] == DuelApproach.Blink;
        private DuelMoveReport.Travel lastTravel;

        private void BeginTravel(Strategy next, int step)
        {
            if (!next.LiveMove || next.Goal != MoveGoal || !DuelApproach.Locomotion(next.Names[0])) return;
            var log = new DuelMoveReport.Travel { planId = next.Id, tactic = next.Names[0] };
            if (lastTravel is { result: "New move read", lastStep: > 0 } previous &&
                previous.tactic == log.tactic && previous.endedAt == step && step - previous.lastStep <= 1)
            {
                log.continuedFrom = previous.planId;
                log.Carried = previous.Elapsed;
            }
            next.Travel = log;
            if (moveReport != null && next.Id > 0 && next.Id <= moveReport.moves.Count)
                moveReport.moves[next.Id - 1].travel = log;
        }

        private void EndTravel(int step, string reason)
        {
            if (Travel == null) return;
            Travel.result = reason;
            Travel.endedAt = step;
            if (Travel.lastStep > 0) lastTravel = Travel;
        }

        internal void FinishTravel(int id, int step, string reason)
        {
            if (id > 0 && plan?.Id == id && (Travel != null || LiveBlink)) EndPlan(step, reason);
        }

        internal void WaitForTravel(int step, string cause)
        {
            if (Travel == null) return;
            if (Travel.firstStep > 0) Travel.Interrupt(cause);
            if (Travel.wait == cause) return;
            Travel.wait = cause;
            NoteActionCheck(step, Travel.tactic, cause);
        }

        // A local follow-up gets its own origin. Record temporal proximity
        // only, without claiming the plan dealt or prevented damage.
        internal void AfterMovement(int step, float dt, bool attacked, bool tookHit, int lost, DuelStickDriver driver)
        {
            var trace = Travel is { lastStep: > 0 } ? Travel : lastTravel;
            if (trace == null || trace.lastStep <= 0 || (step - trace.lastStep) * dt > .32f) return;
            if (attacked && trace.afterAttack == 0 && moveReport != null)
            {
                trace.afterAttack = step;
                moveReport.Steering = driver;
                moveReport.BeforeStrike = trace;
            }
            if (tookHit) trace.receivedDamage += Mathf.Max(0, lost);
            if (tookHit && trace.afterHit == 0)
            {
                trace.afterHit = step;
                if (trace.side != 0 && trace.moved >= .08f)
                    driver.Outcome(trace.side, -.7f);
            }
        }
    }
}
