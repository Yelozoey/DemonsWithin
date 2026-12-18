using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        // After a real habit is established, the game asks a narrower question.
        // The model decides which response to risk, Unity retains control of legality.
        internal const string GuardEcho = "guard_echo";
        internal const string PairEcho = "echo_pair";
        private const string PairEchoPrompt =
            "Choose the best action and DIFFERENT backup. JSON only.\n" +
            "Study the latest result. Examples:\n" +
            "Recent read failed -> bait_step\n" +
            "Hit -> echo_pair\n" +
            "Guarded on fixed beat -> step_on_beat\n" +
            "Guarded, irregular -> punish_recovery\n" +
            "Options order is arbitrary.";
        private const string StyleChoicePrompt =
            "Duel tactic coach. Pick the best primary and a DIFFERENT backup from read_style. Return JSON.\n" +
            "Examples of observations and the best primary:\n" +
            "Rhythm changed, previous prediction missed -> bait_step\n" +
            "Rhythmic thrust, cannot block -> step_on_beat\n" +
            "Repeated launch then 2 air hits -> guard_echo\n" +
            "Fixed beat, launch then no follow up -> step_on_beat\n" +
            "Usual ground combo, irregular -> mirror_opener\n" +
            "Repeated launch into 1 air hit -> guard_echo\n" +
            "Guard_echo means block and copy their air combo. Step_on_beat is a risky sidestep before a predictable single hit. " +
            "When fooled, bait rather than committing. Read what the player did, NOT the order of actions.";

        [Serializable]
        private sealed class ActionPair
        {
            public string primary = "", backup = "";
        }

        private void FocusOnStyle(Window window)
        {
            // Prior-match memories, rush traps, model-v-model play, forced tests
            // and non-structured endpoints keep the general planner.
            if (settings == null || !settings.jsonMode || spectatorThinking || sharedSpectatorModel ||
                window.personality == null || window.style == null || window.afterMiss != null ||
                window.lesson.FromRound != 0 || window.lesson.Matches < 2 ||
                window.lesson.Asset == null || window.style.matches < 2 ||
                !string.IsNullOrEmpty(window.preferredGoal)) return;
            var offered = Array.Find(window.goals, g => g.goal == "read_style");
            if (offered == null || offered.branches.Length < 2) return;
            if (window.style.beatRevision > 0 && window.style.airExample > 0 &&
                window.lesson.Asset.Space == ActionSpace.GroundLaunch && !window.lesson.Asset.IsThrust)
                offered.branches = new[] { BeatStep, "mirror_opener", GuardEcho, "punish_recovery" };
            else if (window.groundPair.Learned)
            {
                // Keep all the live alternatives. They retain their normal legality checks.
                for (int i = 0; i < offered.branches.Length; ++i)
                    if (offered.branches[i] == "mirror_opener") offered.branches[i] = PairEcho;
            }
            window.goals = new[] { offered };
            window.focusedStyle = true;
        }

        private static string PairSchema(Offer offer)
        {
            string options = string.Join(",",Array.ConvertAll(offer.branches, k => "\"" + k + "\""));
            string item = "{\"type\":\"string\",\"enum\":[" + options + "]}";
            return "{\"type\":\"object\",\"properties\":{\"primary\":" + item +
                ",\"backup\":" + item + "},\"required\":[\"primary\",\"backup\"],\"additionalProperties\":false}";
        }

        private static string PairContext(Window window)
        {
            var s = window.style;
            string action = s.favorite switch
            {
                "AirChain" when s.airHits > 1 => "launch then " + (s.airHits-1) + " air hit" + (s.airHits > 2 ? "s" : ""),
                "AirChain" when s.airHits == 1 => "single launch, no combo",
                "AirChain" => "launch, follow up unknown",
                "GroundChain" => "ground combo",
                "Thrust" => "thrust",
                _ => s.favorite
            };
            string rhythm = s.periodMs > 0 ? "fixed beat" :
                !string.IsNullOrEmpty(s.returnFrom) ? "on " + s.returnFrom.ToLowerInvariant() :
                s.previousRead is "changed" or "no_contact" or "beaten" ? "previous prediction missed (player changed)" :
                "irregular";
            string observation = "Repeated " + action + ", " + rhythm + (s.dive ? " with dive" : "");
            string pairData = "";
            if (window.groundPair.Learned)
            {
                var pair = window.groundPair;
                string followup = pair.Route == DuelAction.Quick ? "regular" : "alternate";
                int ms = Mathf.RoundToInt(pair.Gap * Time.fixedDeltaTime * 1000f);
                bool fooled = s.previousRead is "changed" or "no_contact" or "beaten";
                string tempo = fooled ? "prediction failed" : rhythm;
                string outcome = fooled ? "Recent read failed" : pair.Contact == StrikeResult.Hit ? "Hit" :
                    s.periodMs > 0 ? "Guarded on fixed beat" :
                    s.beatRevision > 0 ? "Guarded " + rhythm : "Guarded, irregular";
                observation = $"Repeated {window.form} combo, {followup} second move after {ms} ms, " +
                    tempo + ". Latest: " + outcome;
                pairData = $",\"groundPair\":{{\"form\":\"{window.form}\",\"previous\":{pair.Previous}," +
                    $"\"opener\":{pair.Opener},\"second\":{pair.Second},\"ms\":{ms},\"contact\":\"{pair.Contact}\"}}";
            }
            string choices = string.Join(",",Array.ConvertAll(window.goals[0].branches, k => "\"" + k + "\""));
            return "{\"goals\":[{\"goal\":\"read_style\",\"branches\":[" + choices +
                "]}],\"playerStyle\":" + JsonUtility.ToJson(s) + pairData + ",\"observation\":\"" + observation + "\"}";
        }

        private static Proposal ReadPair(string content)
        {
            var pair = JsonUtility.FromJson<ActionPair>(content);
            return pair == null ? null : new Proposal { goal = "read_style", branches = new[] { pair.primary, pair.backup } };
        }

        private static bool AllowsForecast(string pause, bool landing) =>
            pause == null || landing && pause == "Hit reaction";

        // A new complete read may outrank an older copy attempt just before
        // its beat. Never replace an in-flight action, or another valid bet.
        internal void PrepareForecast(int step, DuelFighter player, float distance, bool landing, bool canStep)
        {
            var next = queuedPlan;
            if (next?.Goal != "read_style" || plan?.Goal != "read_style" || next.Id <= plan.Id ||
                next.Names[0] is not (GuardEcho or BeatStep) || routePlan != null ||
                !AllowsForecast(plan.PauseReason, landing) || !AllowsForecast(localInterruption, landing) ||
                Mirror?.Cadence.CanPrepare(distance) != true || next.BeatRevision != Mirror.Cadence.Revision ||
                next.Lesson.FromRound != 0 || next.Lesson.Step >= step || next.Lesson.Asset != Mirror.Cadence.Expected ||
                !Usable(next, player) || EchoReservation(step, landing) != 0 ||
                canStep && StepReservation(landing) != 0) return;
            if (next.Names[0] == BeatStep ? !canStep : !Mirror.Air.Current(next.Lesson.Asset, next.AirExample, step))
                return;

            int previous = plan.Id;
            EndPlan(step, "Upcoming forecast");
            ActivateQueued(step, player);
            if (plan == next)
                Log("forecast_promoted",step,next.Id,next.Window,tactic: next.Names[0],goal: next.Goal,
                    basis: "confirmed_beat", evidence: new[] { previous, next.BeatRevision, next.Lesson.Step });
        }

        // A reservation is published before the player's next opener. A landing may
        // postpone the guard animation. Turning the block into an attack requires
        // the very same live plan, same style and a still-valid demonstration.
        internal int EchoReservation(int step, bool landing)
        {
            if (!CanUseStyle || StrategyRemaining <= 0f || plan.Names[0] != GuardEcho ||
                !AllowsForecast(plan.PauseReason, landing) || plan.Lesson.FromRound != 0 || plan.Lesson.Step >= step ||
                Mirror?.Cadence.Forecast != true || plan.BeatRevision != Mirror.Cadence.Revision ||
                plan.Lesson.Asset != Mirror.Cadence.Expected ||
                !Mirror.Air.Current(plan.Lesson.Asset, plan.AirExample, step)) return 0;
            return plan.Id;
        }

        internal bool TryAnswer(DuelCadence.Wager wager, int step, out DuelImitation.Lesson lesson)
        {
            lesson = default;
            if (wager == null || wager.reserved <= 0 || wager.applied <= 0 ||
                wager.result != nameof(StrikeResult.Guarded) || wager.outcome != "covered" ||
                !CanUseStyle || plan.Id != wager.reserved || plan.Names[0] != GuardEcho ||
                plan.PauseReason != null || StrategyRemaining <= 0f || Mirror == null ||
                plan.Lesson.Asset != wager.anticipated || plan.Lesson.Step >= wager.committed ||
                !Mirror.Air.Current(plan.Lesson.Asset,plan.AirExample,step)) return false;
            lesson = plan.Lesson;
            return true;
        }

        internal int EchoExample(int planId) =>
            planId != 0 && plan?.Id == planId && plan.Names[0] == GuardEcho ? plan.AirExample : 0;
    }
}
