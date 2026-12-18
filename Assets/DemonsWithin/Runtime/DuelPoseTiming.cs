using UnityEngine;

namespace DemonsWithin
{
    // Inferred from consecutive visible poses. No reference to a fighter's action data,
    // input, animation cursor, future invulnerability or recovery cancel window is needed.
    internal sealed class DuelPoseTiming
    {
        private const float Bucket = .08f;
        private FighterPhase phase;
        private int version;
        private float elapsed, forward, lateral, back, recovery, stagger;
        private enum Travel { Unknown, Forward, Side, Back }
        private Travel travel;
        private bool grounded;
        internal float Age => Bucket * Mathf.Floor((elapsed + .0001f) / Bucket);
        internal int Samples { get; private set; }

        internal DuelPoseTiming() => Reset();
        internal void Reset()
        {
            version = -1;
            phase = FighterPhase.Ready;
            grounded = false;
            elapsed = 0f;
            Samples = 0;
            forward = lateral = back = .72f;
            travel = Travel.Unknown;
            recovery = .40f;
            stagger = .32f;
        }

        internal void Observe(FighterPhase seen, int actionVersion, bool onFloor, float delta, bool learn,
            float visibleMotion = float.NaN)
        {
            if (seen != phase || actionVersion != version || grounded != onFloor)
            {
                // An interrupt, a canceled recovery or a flight isn't a demonstration
                // of a complete ground recovery. Keep only finished, independent samples.
                if (learn && grounded && onFloor && seen == FighterPhase.Ready && elapsed >= Bucket)
                {
                    float length = Bucket * Mathf.Round(elapsed / Bucket);
                    if (phase == FighterPhase.Dodge)
                    {
                        if (travel == Travel.Forward) Learn(ref forward, length, .4f, 1.2f);
                        if (travel == Travel.Side) Learn(ref lateral, length, .4f, 1.2f);
                        if (travel == Travel.Back) Learn(ref back, length, .4f, 1.2f);
                    }
                    else if (phase == FighterPhase.Recovery) Learn(ref recovery, length, .16f, .8f);
                    else if (phase == FighterPhase.Stagger) Learn(ref stagger, length, .24f, .64f);
                }
                phase = seen;
                version = actionVersion;
                grounded = onFloor;
                travel = Travel.Unknown;
                elapsed = 0f;
            }
            elapsed += delta;
            // Read only movement that has happened. Until the first visible step,
            // two different dodge directions receive exactly the same prior.
            if (phase == FighterPhase.Dodge && travel == Travel.Unknown && !float.IsNaN(visibleMotion))
                travel = visibleMotion < -.62f ? Travel.Back : visibleMotion > .62f ? Travel.Forward : Travel.Side;
        }

        private void Learn(ref float duration, float length, float low, float high)
        {
            duration = Mathf.Lerp(duration, Mathf.Clamp(length,low,high), .45f);
            ++Samples;
        }

        internal float Estimate(FighterPhase seen, int actionVersion)
        {
            if (phase != seen || version != actionVersion || !grounded) return 0;
            float prior = phase switch
            {
                FighterPhase.Dodge => travel switch
                {
                    Travel.Forward => forward, Travel.Back => back, Travel.Side => lateral, _ => .72f
                },
                FighterPhase.Recovery => recovery,
                FighterPhase.Stagger => stagger,
                FighterPhase.Broken => .8f,
                _ => 0f
            };
            return Mathf.Max(0f, Bucket * Mathf.Round(prior / Bucket) - Age);
        }

        internal bool Opening(FighterPhase seen, int actionVersion, float startIn, float contactIn, bool strict)
        {
            float left = Estimate(seen, actionVersion);
            if (left <= 0f) return false;
            if (seen == FighterPhase.Dodge)
            {
                // Wait for a visible displacement before gambling on the latter part
                // of a dodge. No guarantee that it will actually be vulnerable.
                if (Age < .16f || Age + contactIn < .44f) return false;
                if (!strict) return left >= startIn + Bucket;
            }
            if (seen == FighterPhase.Recovery && Age < Bucket) return false;
            return left >= contactIn + .04f;
        }
    }
}
