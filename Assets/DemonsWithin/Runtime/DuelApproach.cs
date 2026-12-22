using System;

namespace DemonsWithin
{
    [Flags]
    internal enum DuelApproaches : byte
    {
        None = 0, Close = 1, Cut = 2, Blink = 4, Draw = 8, Orbit = 16
    }

    // Store only what was possible at observation time. Recheck the actual
    // fighter and target at execution, including the asset's own blink range.
    internal static class DuelApproach
    {
        internal const string Close = "chase_far", Cut = "cut_angle", Blink = "blink_intercept",
            Draw = "draw_step", Orbit = "circle_safe";

        internal static bool Locomotion(string name) => name is Close or Cut or Draw or Orbit;

        internal static DuelApproaches Options(float distance, bool grounded, bool threat, float readyIn,
            float attackIn, bool guarding, bool canBlink)
        {
            if (!grounded || threat || readyIn > .85f) return DuelApproaches.None;
            DuelApproaches result = 0;
            if (distance > 2.55f) result |= DuelApproaches.Close;
            if (CanCut(distance)) result |= DuelApproaches.Cut;
            if (CanDraw(distance)) result |= DuelApproaches.Draw;
            if (CanOrbit(distance)) result |= DuelApproaches.Orbit;
            if (canBlink && !guarding && attackIn <= .95f) result |= DuelApproaches.Blink;
            return result;
        }

        internal static bool Fits(string tactic, float distance, float stop = 1.6f) => tactic switch
        {
            Orbit => distance is >= 1.15f and <= 3.10f,
            Draw => distance is >= 1.42f and <= 3.15f,
            Cut => distance > stop && distance <= 6.2f,
            Close => distance > stop,
            _ => false
        };

        internal static bool CanCut(float distance) => distance is >= 2.25f and <= 5.8f;
        internal static bool CanDraw(float distance) => distance is >= 1.68f and <= 2.85f;
        internal static bool CanOrbit(float distance) => distance is >= 1.32f and <= 2.95f;
    }
}
