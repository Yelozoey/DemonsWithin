using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal const string ReplyGoal = "catch_rush", ReplyBranch = "double_fist";
        private const string ReplyPrompt =
            " afterMiss describes attacks started within 160ms after your missed opener. " +
            "For repeated rush prefer catch_rush with double_fist and chase_far to close distance. " +
            "No rush does not imply passivity. Never invent a branch.";

        [Serializable]
        private sealed class ReplySnapshot
        {
            public string pattern;
            public int recentSamples, consecutiveRush, latestRushMs, ageMs;
            public int previousMiss, lastMiss;
            public bool rechecking;
            public bool stepIn;
            public float startMetres;
            [NonSerialized] public int revision;
            [NonSerialized] public bool canOffer;
        }

        private DuelMissReplies replies;
        private bool hasFist;
        private float fistRange;

        internal void BindReplies(DuelMissReplies source, bool available, float range)
        {
            replies = source;
            hasFist = available;
            fistRange = range;
        }

        private bool ReplyEvent() => replies != null && replies.CanPredict &&
            replies.Revision != sealedWindow?.afterMiss?.revision &&
            !sharedSpectatorModel && request == null && fightTime - previousSeal >= 1.25f;

        private void CaptureReplies(Window window, DuelFighter player, DuelFighter demon)
        {
            if (replies == null || replies.Samples == 0) return;
            bool stepIn = replies.CanPredict && replies.ConsecutiveRush >= 3;
            window.afterMiss = new ReplySnapshot {
                revision = replies.Revision, recentSamples = replies.Samples,
                previousMiss = replies.PreviousMiss, lastMiss = replies.LastMiss, rechecking = replies.Rechecking,
                pattern = replies.Read switch {
                    DuelMissReplies.Pattern.Rush => "rush",
                    DuelMissReplies.Pattern.Wait => "no_early_attack",
                    _ => "uncertain"
                },
                consecutiveRush = replies.ConsecutiveRush, latestRushMs = replies.LastStartMs,
                ageMs = replies.AgeMs, stepIn = stepIn,
                startMetres = stepIn ? DuelMissReplies.StepInRange : Mathf.Round(fistRange * 100f) / 100f,
                canOffer = hasFist && replies.CanPredict &&
                    !player.IsAirborne && !demon.IsAirborne && player.Phase != FighterPhase.Down &&
                    window.endMetres <= DuelMissReplies.StepInRange
            };
        }

        private void OfferReply(Window window)
        {
            if (window.afterMiss?.canOffer != true || IsRecheckingAt(OpponentModel.Band(window.endMetres))) return;
            var goals = new Offer[window.goals.Length + 1];
            goals[0] = new Offer { goal = ReplyGoal, evidence = Array.Empty<int>(),
                branches = new[] { ReplyBranch, "chase_far", "quick_safe" } };
            Array.Copy(window.goals, 0, goals, 1, window.goals.Length);
            window.goals = goals;
            window.preferredGoal = ReplyGoal;
        }

        private bool FreshReply(string goal, int revision) => goal != ReplyGoal ||
            replies != null && replies.Revision == revision && replies.CanPredict;

        internal bool CanUseReply => plan?.Goal == ReplyGoal && plan.PauseReason == null && StrategyRemaining > 0 &&
            FreshReply(plan.Goal, plan.ReplyRevision);
    }
}
