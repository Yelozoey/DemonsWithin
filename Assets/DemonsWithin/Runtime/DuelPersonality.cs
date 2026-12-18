using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // Per-round evidence. Neither recorded controls nor the selected (but unused) style are inputs.
    internal sealed class DuelPersonality
    {
        [Serializable]
        internal sealed class Profile
        {
            public string phase, style, pace, footwork, afterHit;
            public int examples, matches, openerCm, freeMs, reactionCount, failedReturns, repeatedChains;
        }

        [Serializable]
        internal struct Entry
        {
            public int step, evidenceStep, samples;
            public string kind, value;
        }

        private enum Response { Unknown, Guard, Evade, Retreat, Attack, Wait }
        private readonly Queue<Entry> entries = new();
        private readonly int[] steps = new int[8];
        private int cursor, votes, styleIndex = -1, openerStep, reactionStep, reactionCount, losses;
        private float moveTime, returnTime, freeTime, reactionTime, echoTime, rest = -1f, range;
        private bool observeRecovery, recovering, acting;
        private Response response, echo;
        private int pendingFoot;
        private DuelActionAsset chainOpener;
        private int segments, chains, lastChain, evadedOpener, dodgeVersion = -1;
        private bool breakingAway;
        internal bool LeavingChain(DuelFighter demon) =>
            demon.ActionVersion == dodgeVersion && demon.Phase == FighterPhase.Dodge;
        internal int Dropped { get; private set; }
        internal bool Adjusting => losses >= 2 && response == Response.Attack;
        internal bool Stable => votes >= 2;
        internal bool Established => votes >= 3;
        internal bool Echoing => acting;
        internal bool Cautious => rest >= .65f;
        internal int Side { get; private set; }
        internal float Hesitation => !Stable ? 0f : Cautious ? .17f : rest is >= 0f and < .2f ? -.06f : 0f;
        internal string Phase => Adjusting ? "adjust" : Stable || reactionCount >= 2 ? "mirror" : "observe";
        internal string Style => StyleKey(styleIndex);
        internal static string StyleKey(int index) => index switch
        {
            0 => "fist", 1 => "snap", 2 => "spin", 3 => "sweep", _ => "unknown"
        };
        internal string Description
        {
            get
            {
                string stage = Adjusting ? "修正" : Phase == "mirror" ? "模仿" : "观察";
                string favorite = styleIndex switch { 0 => "拳势", 1 => "弹踢", 2 => "旋踢", 3 => "扫踢", _ => "起手" };
                string pace = rest < 0f ? "节奏待定" : Cautious ? "耐心" : rest < .2f ? "紧逼" : "稳健";
                return Stable ? $"{stage} · {favorite} {votes} 次 · {pace}" : $"{stage} · 等待重复出招";
            }
        }
        internal string EchoLabel => echo switch
        {
            Response.Retreat => "受击后跟着你让步", Response.Evade => "受击后跟着你侧移",
            Response.Guard when Adjusting => "你两次抢回合都吃亏，心魔先守",
            Response.Guard => "受击后跟着你防守", _ => "受击后先等一拍"
        };

        internal Profile Snapshot() => new()
        {
            phase = Phase, style = Style, matches = votes, examples = cursor,
            pace = rest < 0f ? "unknown" : Cautious ? "patient" : rest < .2f ? "press" : "steady",
            openerCm = range > 0f ? Mathf.RoundToInt(range * 100) : -1,
            freeMs = rest >= 0f ? Mathf.RoundToInt(rest * 1000) : -1,
            footwork = Side == 0 ? "mixed" : Side < 0 ? "left" : "right",
            afterHit = reactionCount < 2 ? "unknown" : response.ToString(),
            reactionCount = reactionCount, failedReturns = losses, repeatedChains = chains
        };
        internal Entry[] Events() => entries.ToArray();

        private void Note(int step, string kind, string value, int example, int samples)
        {
            if (entries.Count >= DuelRecording.ExchangeLimit) { entries.Dequeue(); Dropped++; }
            entries.Enqueue(new Entry { step = step, kind = kind, value = value, evidenceStep = example, samples = samples });
        }

        internal void Observe(DuelFighter player, DuelFighter demon, DuelImitation imitation,
            int previous, int step, float delta)
        {
            if (imitation.OpenerStep == step)
            {
                if (chainOpener != player.Move || segments < 3) chains = 0;
                else { chains++; lastChain = openerStep; }
                chainOpener = player.Move;
                segments = 1;
                var lesson = imitation.Favorite;
                cursor++;
                votes = lesson.Matches;
                rest = lesson.Asset == null ? -1f : lesson.Rest;
                range = lesson.Distance;
                openerStep = step;
                styleIndex = -1;
                for (int i = 0; i < player.StyleCount && lesson.Asset != null; i++)
                {
                    var style = player.Loadout.Styles[i];
                    if (style?.Ground == lesson.Asset || style?.Launch == lesson.Asset) { styleIndex = i; break; }
                }
                Note(step, "preference", Style, step, votes);
            }
            else if (player.Move != null && player.ActionVersion != previous && player.ComboLength > 1)
                segments = player.ComboLength;
            else if (player.Move == null && player.CanAct && segments is > 0 and < 3)
                chains = 0;

            bool free = player.CanAct && !player.IsAirborne;
            var away = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).normalized;
            float side = Vector3.Dot(Vector3.Cross(Vector3.up, away), player.ActualVelocity);
            float back = Vector3.Dot(away, player.ActualVelocity);
            // One vote per sustained 200ms of actual unforced walking. Inactivity replaces old votes too.
            int foot = free && player.WantsMovement && Mathf.Abs(side) > Mathf.Max(.65f, Mathf.Abs(back))
                ? (side > 0f ? -1 : 1) : 0;
            if (!free || pendingFoot != foot) moveTime = 0f;
            pendingFoot = foot;
            if (free && (moveTime += delta) >= .20f)
            {
                moveTime = 0f;
                steps[footIndex++ % steps.Length] = foot;
                int balance = 0;
                foreach (int vote in steps) balance += vote;
                Side = Mathf.Abs(balance) >= 4 ? Math.Sign(balance) : 0;
            }

            if (returnTime > 0f && (returnTime -= delta) <= 0f) losses = 0;
            if (!observeRecovery || player.IsAirborne) return;
            bool changed = player.ActionVersion != previous;
            Response reaction = changed && player.IsGroundOpener ? Response.Attack :
                changed && player.Phase == FighterPhase.Dodge ? Response.Evade :
                player.Phase is FighterPhase.Guard or FighterPhase.Parry or FighterPhase.Mikiri ? Response.Guard :
                free && player.WantsMovement && back > .8f ? Response.Retreat : Response.Unknown;
            if (reaction == Response.Unknown)
            {
                if (!free || (freeTime += delta) < .42f) return;
                reaction = Response.Wait;
            }
            observeRecovery = false;
            RecordResponse(reaction, step);
        }
        private int footIndex;

        private void RecordResponse(Response reaction, int step)
        {
            reactionCount = reaction == response ? reactionCount + 1 : 1;
            response = reaction;
            reactionStep = step;
            if (reaction != Response.Attack) losses = 0;
            returnTime = reaction == Response.Attack ? .9f : 0f;
            Note(step, "after_hit", reaction.ToString(), hitStep, reactionCount);
        }
        private int hitStep;
        internal int RecoveryExample => reactionStep;
        internal void Results(StrikeResult byPlayer, StrikeResult byDemon, int step)
        {
            if (byPlayer == StrikeResult.Hit)
            {
                // A trade is not evidence that returning fire failed.
                if (returnTime > 0f) losses = 0;
                returnTime = 0f;
                recovering = true;
                acting = false;
                echoTime = reactionTime = 0f;
            }
            if (byDemon != StrikeResult.Hit) return;
            if (returnTime > 0f)
            {
                losses++;
                Note(step, "return_interrupted", "Hit", reactionStep, losses);
                returnTime = 0f;
            }
            // Multi-strike hitstun restarts the same window, without counting an extra decision.
            observeRecovery = true;
            hitStep = step;
            freeTime = 0f;
        }

        internal bool Recover(bool ready, bool engaged, bool threat, float delta, out OpponentIntent intent)
        {
            breakingAway = false;
            acting = false;
            intent = default;
            if (!engaged) recovering = false;
            if (!recovering || !ready) return false;
            if (reactionTime == 0f)
            {
                if (reactionCount < 2 || response == Response.Attack && !Adjusting)
                {
                    recovering = false;
                    return false;
                }
                echo = Adjusting ? Response.Guard : response;
                echoTime = Adjusting ? .34f : .24f;
            }
            reactionTime += delta;
            recovering = reactionTime < echoTime;
            if (threat) return false;
            acting = true;
            intent = echo switch
            {
                Response.Guard => new OpponentIntent(DuelTacticMove.Guard),
                Response.Retreat => new OpponentIntent(DuelTacticMove.Retreat, Vector2.down * .7f),
                Response.Evade => new OpponentIntent(DuelTacticMove.Circle, Side < 0 ? Vector2.left : Vector2.right),
                _ => default
            };
            return true;
        }

        // Two completed strings are required before spending a long lateral dodge on the first contact.
        internal bool ReadChain(DuelFighter player, DuelFighter demon)
        {
            if (chains < 2 || player.ComboLength != 1 || player.Move != chainOpener ||
                player.Move.IsThrust || player.IsAirborne || demon.IsAirborne) return false;
            breakingAway = true;
            return true;
        }

        private int loggedReaction;
        internal void RecordExecution(DuelFighter demon, int prior, int step, bool copied)
        {
            if (evadedOpener != openerStep && breakingAway && prior != demon.ActionVersion && demon.Phase == FighterPhase.Dodge)
            {
                Note(step, "leave_chain", Style, lastChain, chains);
                evadedOpener = openerStep;
                dodgeVersion = demon.ActionVersion;
            }
            if (acting && loggedReaction != step - 1 &&
                (echo == Response.Guard ? demon.Phase == FighterPhase.Guard :
                    echo == Response.Wait ? demon.CanAct : demon.WantsMovement))
                Note(step, Adjusting ? "correct" : "echo", echo.ToString(), reactionStep, reactionCount);
            if (acting) loggedReaction = step;
            if (!Stable || prior == demon.ActionVersion || !demon.IsGroundOpener) return;
            int actual = -1;
            for (int i = 0; i < demon.StyleCount; i++)
            {
                var style = demon.Loadout.Styles[i];
                if (style?.Ground == demon.Move || style?.Launch == demon.Move) { actual = i; break; }
            }
            Note(step, copied ? "copy" : "other_start", StyleKey(actual), openerStep, votes);
        }
    }
}
