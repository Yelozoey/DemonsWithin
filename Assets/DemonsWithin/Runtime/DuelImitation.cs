using System;
using UnityEngine;

namespace DemonsWithin
{
    // Per-round observations. The index is an actual grounded opener, not a button press.
    internal sealed class DuelImitation
    {
        internal readonly struct Lesson
        {
            internal readonly DuelActionAsset Asset;
            internal readonly int Step, Number, Matches, FromRound;
            internal readonly float Rest, Distance;
            internal Lesson(DuelActionAsset asset, int step, int number, int matches, float rest, int fromRound = 0,
                float distance = 0)
            {
                Asset = asset;
                Step = step;
                Number = number;
                Matches = matches;
                FromRound = fromRound;
                Rest = rest;
                Distance = distance;
            }
        }

        private readonly Lesson[] history = new Lesson[6];
        internal readonly DuelContinuationMemory Continuations = new();
        internal DuelGroundPair GroundPair { get; private set; }
        internal DuelContinuationMemory.Link Followup(DuelActionAsset from, StrikeResult contact = StrikeResult.None)
        {
            // Suspend a previous opener's reply on the first conflicting demonstration.
            if (TrackSwitches && from != null && from == Favorite.Asset && from.Space == ActionSpace.Ground)
                return GroundPair.Learned && GroundPair.From == from
                    ? new DuelContinuationMemory.Link(from, GroundPair.To, GroundPair.Route, GroundPair.Contact,
                        GroundPair.Second, GroundPair.Examples) : default;
            return Continuations.Preferred(from, contact);
        }
        private float idle;
        internal int Count { get; private set; }
        internal int Slides { get; private set; }
        internal int SlideStep { get; private set; }
        internal int OpenerStep { get; private set; }
        internal int ObservedVersion { get; private set; }
        internal Lesson Favorite { get; private set; }
        internal bool TrackSwitches;
        internal Lesson Remembered { get; private set; }
        internal Lesson Candidate => Favorite.Asset != null ? Favorite : Remembered;
        internal Lesson History { get; private set; }
        internal void Recall(Lesson prior) => History = Remembered = prior;
        internal void RetirePrior() => Remembered = default;
        internal int UsedSlideStep { get; set; }
        internal bool CanSlide => SlideStep > UsedSlideStep;

        internal void Reset()
        {
            Count = Slides = SlideStep = UsedSlideStep = OpenerStep = ObservedVersion = 0;
            Favorite = History = Remembered = default;
            idle = 0;
            Continuations.Reset();
            GroundPair = default;
            Array.Clear(history, 0, history.Length);
        }

        internal void Observe(DuelFighter player, int previous, int step, float freeTime,
            DuelActionAsset previousMove, StrikeResult previousResult, float distance)
        {
            if (player.ActionVersion != previous)
            {
                int opening = ObservedVersion == previous ? OpenerStep : 0;
                OpenerStep = 0;
                ObservedVersion = player.ActionVersion;
                if (player.ComboLength >= 2 && player.ActiveAttackStyle != null)
                    Continuations.Observe(player.Loadout.StyleChains, previousMove, player.Move, previousResult, step);
                else
                    Continuations.EndDemonstration();
                if (opening > 0 && player.Phase is not (FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down))
                {
                    var link = Continuations.Latest;
                    GroundPair = link.Step == step && link.Result is StrikeResult.Hit or StrikeResult.Guarded
                        ? new DuelGroundPair(link, opening, GroundPair) : default;
                }
                if (player.IsGroundOpener && player.Move != GroundPair.From) GroundPair = default;
                if (player.IsSliding && player.Phase == FighterPhase.Dodge)
                {
                    Slides++;
                    SlideStep = step;
                }
                if (player.IsGroundOpener)
                {
                    Add(player.Move, step, idle, distance);
                    OpenerStep = step;
                    idle = 0;
                    return;
                }
            }
            idle = Mathf.Min(2f, idle + freeTime);
        }

        internal void Add(DuelActionAsset move, int step, float rest, float distance = 0f)
        {
            history[Count % history.Length] = new Lesson(move, step, Count + 1, 1, Count == 0 ? -1f : rest,
                distance: distance);
            Count++;
            if (Count >= 2 || move != Remembered.Asset) RetirePrior();
            Favorite = default;
            int size = Math.Min(history.Length, Count);
            if (TrackSwitches && Count > 1)
            {
                // One conflicting opener suspends the old preference. A second matching example
                // can establish a new one even while the previous majority is still in memory.
                int run = 1;
                while (run < size && history[(Count - 1 - run) % history.Length].Asset == move) run++;
                if (run < 2) return;
                float metres = 0f, pause = 0f;
                int measured = 0, rests = 0;
                for (int n = 0; n < run; n++)
                {
                    var item = history[(Count - 1 - n) % history.Length];
                    if (item.Distance > 0f && item.Distance <= move.Reach + .25f)
                    {
                        measured++;
                        metres += item.Distance;
                    }
                    if (n < run - 1 && item.Rest >= 0f) { pause += item.Rest; rests++; }
                }
                Favorite = new Lesson(move, step, Count, run, rests == 0 ? -1f : pause / rests,
                    distance: measured >= 2 ? metres / measured : 0f);
                return;
            }
            // A tie suspends imitation. At most six samples, no allocations in combat.
            for (int i = 0; i < size; i++)
            {
                var newest = history[i];
                int matches = 0;
                int measured = 0;
                float sum = 0;
                for (int j = 0; j < size; j++)
                {
                    if (history[j].Asset != newest.Asset) continue;
                    matches++;
                    float metres = history[j].Distance;
                    if (metres > 0f && metres <= newest.Asset.Reach + .25f)
                    {
                        measured++;
                        sum += metres;
                    }
                    if (history[j].Step > newest.Step) newest = history[j];
                }
                if (matches < 2 || matches * 2 <= size) continue;
                // Follow the last two available pauses. Do not count stun or animation time.
                float pause = -1;
                if (Count >= 3)
                {
                    float a = history[(Count - 1) % history.Length].Rest;
                    float b = history[(Count - 2) % history.Length].Rest;
                    pause = (a + b) * .5f;
                }
                Favorite = new Lesson(newest.Asset, newest.Step, newest.Number, matches, pause,
                    distance: measured >= 3 ? sum / measured : 0);
                return;
            }
        }
    }
}
