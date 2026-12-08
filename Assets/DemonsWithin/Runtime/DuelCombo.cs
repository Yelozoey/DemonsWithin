using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    public enum ComboCondition { Any, Hit, Guarded, Miss, Dodged }
    public enum ComboFeedback { None, Buffered, Branched, TooEarly, TooLate, OutcomeMismatch, Interrupted, WrongSpace }

    [Serializable]
    public sealed class ComboLink
    {
        public const float DefenseLead = 2f / 60f;
        public DuelActionAsset From;
        public DuelAction Input = DuelAction.Quick;
        public DuelActionAsset To;
        [Min(0)] public int BufferFrom;
        [Min(0)] public int BufferUntil;
        [Min(0)] public int CancelFrom;
        [Min(1)] public int CancelUntil = 30;
        public ComboCondition Condition;
        [HideInInspector] public bool RequireHit;
        [Tooltip("After this air follow-up, the next ordinary attack starts the style's air route again.")]
        public bool EndsAirBranch;

        public ComboCondition RequiredResult => Condition == ComboCondition.Any && RequireHit ? ComboCondition.Hit : Condition;
        public int OpenFrame => From == null ? CancelFrom : Mathf.Max(CancelFrom, From.LastHitEnd);
        public int CloseFrame => From == null ? CancelUntil : Mathf.Min(CancelUntil, From.Length + 1);
        public int InputCloseFrame => BufferUntil > 0 ? Mathf.Min(BufferUntil, CloseFrame) : CloseFrame;
        public bool IsValid => From != null && To != null && To.Attack && BufferFrom < InputCloseFrame && OpenFrame < CloseFrame;
        public float NextStrikeStartup => (float)To.StrikeWindow(0).x / To.Rate;

        internal int RuntimeCloseFrame(float scale)
        {
            if (scale == 1f || From == null || From.Space == ActionSpace.Air)
                return CloseFrame;
            int length = Mathf.Max(1, Mathf.RoundToInt((CloseFrame - OpenFrame) * scale));
            return Mathf.Min(From.Length + 1, Mathf.Max(OpenFrame + length, BufferFrom + 1));
        }

        internal int RuntimeInputCloseFrame(float scale)
        {
            int close = RuntimeCloseFrame(scale);
            return BufferUntil <= 0 ? close :
                Mathf.Clamp(InputCloseFrame + close - CloseFrame, BufferFrom + 1, close);
        }

        internal bool AllowsInput(int frame, float scale) => frame >= BufferFrom && frame < RuntimeInputCloseFrame(scale);

        internal bool MatchesResult(StrikeResult result) => RequiredResult switch
        {
            ComboCondition.Hit => result == StrikeResult.Hit,
            ComboCondition.Guarded => result == StrikeResult.Guarded,
            ComboCondition.Miss => result == StrikeResult.Miss,
            ComboCondition.Dodged => result == StrikeResult.Dodged,
            _ => true
        };
    }

    [CreateAssetMenu(menuName = "Demons Within/Combo")]
    public sealed class DuelCombo : ScriptableObject
    {
        public DuelActionAsset AlternateOpener;
        public DuelActionAsset ForwardOpener, SideOpener, BackOpener;
        public List<ComboLink> Links = new();

        internal DuelActionAsset GroundOpener(Vector2 direction)
        {
            if (direction.sqrMagnitude < .12f)
                return AlternateOpener;
            if (Mathf.Abs(direction.x) > Mathf.Abs(direction.y))
                return SideOpener != null ? SideOpener : AlternateOpener;
            DuelActionAsset result = direction.y > 0f ? ForwardOpener : BackOpener;
            return result != null ? result : AlternateOpener;
        }

        public static string InputLabel(DuelAction input) => input switch
        {
            DuelAction.Quick => "LMB",
            DuelAction.Delayed => "E",
            DuelAction.Thrust => "T",
            DuelAction.ComboOpener => "C",
            DuelAction.AirOpener => "V",
            DuelAction.Branch => "Z+LMB",
            DuelAction.BranchLeft => "Z+A+LMB",
            DuelAction.BranchRight => "Z+D+LMB",
            _ => input.ToString()
        };

        public static bool IsBranchInput(DuelAction input) =>
            input is DuelAction.Branch or DuelAction.BranchLeft or DuelAction.BranchRight;

        internal ComboFeedback ClassifyInput(DuelActionAsset from, DuelAction input, int frame, float windowScale)
        {
            bool tooEarly = false;
            bool hasRoute = false;
            foreach (ComboLink link in Links)
            {
                if (!Matches(link, from, input))
                    continue;
                if (link.AllowsInput(frame, windowScale))
                    return ComboFeedback.Buffered;
                hasRoute = true;
                tooEarly |= frame < link.BufferFrom;
            }
            return !hasRoute ? ComboFeedback.None : tooEarly ? ComboFeedback.TooEarly : ComboFeedback.TooLate;
        }

        internal DuelActionAsset AirFollowup(DuelActionAsset from) =>
            Links.Find(link => Matches(link, from, DuelAction.Quick) && link.To.Space == ActionSpace.Air)?.To;

        internal ComboLink AirLink(DuelActionAsset from, DuelAction input, StrikeResult result)
        {
            ComboLink fallback = null;
            foreach (ComboLink link in Links)
            {
                if (!Matches(link, from, input) || link.To.Space != ActionSpace.Air || !link.MatchesResult(result))
                    continue;
                if (link.RequiredResult != ComboCondition.Any)
                    return link;
                fallback ??= link;
            }
            return fallback;
        }

        internal ComboLink Resolve(DuelActionAsset from, DuelAction input, int pressedFrame, int frame,
            StrikeResult result, out ComboFeedback status, float windowScale)
        {
            ComboLink fallback = null;
            bool waiting = false;
            bool rejected = false;
            foreach (ComboLink link in Links)
            {
                if (!Matches(link, from, input) || !link.AllowsInput(pressedFrame, windowScale) ||
                    frame >= link.RuntimeCloseFrame(windowScale))
                    continue;
                if (!link.MatchesResult(result))
                {
                    waiting |= result == StrikeResult.None;
                    rejected |= result != StrikeResult.None;
                    continue;
                }
                if (frame < link.OpenFrame)
                {
                    waiting = true;
                    continue;
                }
                if (link.RequiredResult != ComboCondition.Any)
                {
                    status = ComboFeedback.Branched;
                    return link;
                }
                fallback ??= link;
            }

            status = fallback != null ? ComboFeedback.Branched : waiting ? ComboFeedback.Buffered :
                rejected ? ComboFeedback.OutcomeMismatch : ComboFeedback.TooLate;
            return fallback;
        }

        private static bool Matches(ComboLink link, DuelActionAsset from, DuelAction input) =>
            link != null && link.From == from && link.Input == input && link.IsValid;
    }
}
