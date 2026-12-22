using System;
using UnityEngine;

namespace DemonsWithin
{
    // Measures an opener relative to a visible change of stance, not relative to the
    // opponent's input buffer, remaining cooldown or action data. One vote per recovery.
    internal sealed class DuelReturnRead
    {
        internal enum Landing { Free, AfterHit, AfterDenial }

        internal struct Cue
        {
            internal FighterPhase Phase;
            internal Landing LeadIn;
            internal int At, Ready, Start, Version, DelayToImpact;
            internal DuelActionAsset Clip;
            internal float Gap;
            internal int Offset => Start - At;
            internal string Origin => Phase == FighterPhase.Guard ? "guard release" : LeadIn switch
            {
                Landing.AfterHit => "landing after launch hit",
                Landing.AfterDenial => "landing after failed launch",
                _ => Phase.ToString()
            };
        }

        private struct Pair
        {
            internal Cue A, B;
            internal int Count;
        }

        // Separate evidence for a release after a sustained guard. Entering
        // Guard is not by itself a sign that an attack is coming.
        internal const float NoticeSeconds = .12f;
        private readonly Pair[] groups = new Pair[6];
        private float heldGuard;
        private Landing nextLanding;
        private int launchContact;
        private Cue current, pending;
        private FighterPhase previous;
        private int tick, soon, stale, expires, landingTolerance, guardNotice;
        private bool consumed;
        internal int Due { get; private set; }
        internal Cue Earlier { get; private set; }
        internal Cue Latest { get; private set; }
        internal int Count { get; private set; }
        internal int SeenAt => current.At;
        internal int Revision => Latest.Start;
        internal bool Known => Count >= 2 && tick - Latest.Start <= stale;
        internal bool Forecast => Due > 0 && tick <= Due && Known;

        internal void Clear()
        {
            Array.Clear(groups, 0, groups.Length);
            previous = FighterPhase.Ready;
            nextLanding = Landing.Free;
            heldGuard = 0f;
            launchContact = 0;
            current = pending = Earlier = Latest = default;
            consumed = false;
            Due = Count = tick = 0;
        }

        private static int Index(FighterPhase phase, Landing leadIn) => phase switch
        {
            FighterPhase.Landing => (int)leadIn, FighterPhase.Recovery => 3, FighterPhase.Stagger => 4,
            FighterPhase.Guard => 5, _ => -1
        };

        // A whiff often leaves a very different gap and recovery. Only a
        // resolved, visible launch can tag the subsequent landing.
        internal void LaunchContact(StrikeResult result)
        {
            if (result == StrikeResult.None) return;
            nextLanding = result == StrikeResult.Hit ? Landing.AfterHit : Landing.AfterDenial;
            launchContact = tick;
        }

        // Only the completed frame is passed in. A prediction is scheduled at the *start*
        // of the pose from previously observed durations and can miss an early cancel.
        internal void Pose(int step, float delta, FighterPhase phase, bool grounded, float gap)
        {
            if (step != tick + 1) heldGuard = 0f;
            tick = step;
            // Use the fixed clock consistently. 0.01999999 s must not grant
            // an eleventh tick to a 200 ms eligibility window.
            soon = Mathf.Max(1,Mathf.RoundToInt(.20f / delta));
            landingTolerance = Mathf.Max(1,Mathf.RoundToInt(.12f / delta));
            guardNotice = Mathf.Max(1, Mathf.RoundToInt(NoticeSeconds / delta));
            stale = Mathf.CeilToInt(10f / delta);
            expires = Mathf.CeilToInt(1.35f / delta);
            bool changed = phase != previous;
            bool released = grounded && phase == FighterPhase.Ready &&
                previous == FighterPhase.Guard && heldGuard + .0001f >= .24f;
            heldGuard = grounded && phase == FighterPhase.Guard ? heldGuard + delta : 0f;
            previous = phase;
            Landing leadIn = phase == FighterPhase.Landing && tick - launchContact <= stale
                ? nextLanding : Landing.Free;
            if (grounded && phase is FighterPhase.Landing or FighterPhase.Ready or FighterPhase.Guard
                    or FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
                nextLanding = Landing.Free;
            var origin = released ? FighterPhase.Guard : phase;
            int index = phase == FighterPhase.Guard ? -1 : Index(origin, leadIn);
            if (current.At > 0)
            {
                if (grounded && phase is FighterPhase.Ready or FighterPhase.Guard && current.Ready == 0)
                    current.Ready = step;
                if (step - current.At > expires || current.Ready > 0 && step - current.Ready > soon)
                    Discard(current.Ready > 0);
                else if (!grounded || phase is FighterPhase.Down or FighterPhase.Broken ||
                    current.Phase == FighterPhase.Guard && phase != FighterPhase.Ready ||
                    changed && index >= 0 && origin != current.Phase)
                    Discard(current.Phase == FighterPhase.Guard && phase == FighterPhase.Guard);
            }
            if (pending.At != 0 && step - pending.Start > expires) pending = default;
            if (!grounded || !changed || index < 0 || gap > 2.45f || step <= 0) return;
            current = new Cue { At = step, Phase = origin, LeadIn = leadIn, Ready = released ? step : 0 };
            consumed = false;
            Due = 0;
            Pair samples = groups[index];
            if (samples.Count < 2 || step - samples.B.Start > stale || Mathf.Abs(samples.B.Gap - gap) > .56f)
            {
                if (phase == FighterPhase.Landing && Latest.Phase == phase && Latest.LeadIn != leadIn)
                    Count = 0;
                return;
            }
            Earlier = samples.A;
            Latest = samples.B;
            Count = samples.Count;
            Due = step + (Earlier.Offset + Latest.Offset) / 2;
        }

        internal void Observe(int step, DuelActionAsset clip, int version, float gap)
        {
            pending = default;
            if (current.At == 0) return;
            // A release faster than our observation window can never be
            // predicted on the next exchange. It breaks this specific read.
            if (clip == null || gap > 2.35f || current.Ready == 0 ||
                current.Phase == FighterPhase.Guard && step - current.At <= guardNotice ||
                step < current.Ready || step - current.Ready > soon || step - current.At < 3)
            {
                Discard(true);
                return;
            }
            pending = current;
            pending.Start = step;
            pending.Clip = clip;
            pending.Gap = gap;
            pending.Version = version;
            Discard(false);
        }

        internal void Contact(int version, StrikeResult result, int contactStep = 0)
        {
            if (pending.At == 0 || pending.Version != version || result == StrikeResult.None) return;
            Cue vote = pending;
            pending = default;
            if (vote.Phase == FighterPhase.Guard && result == StrikeResult.Miss)
            {
                Forget(vote);
                return;
            }
            // A contact is settled on the combat clock even when observations
            // were skipped (for example during an airborne follow-up).
            vote.DelayToImpact = Mathf.Max(0, (contactStep > 0 ? contactStep : tick) - vote.Start);
            ref Pair samples = ref groups[Index(vote.Phase, vote.LeadIn)];
            Cue last = samples.B;
            // A step back into range after landing can add a few ticks. Both
            // attempts still need a resolved strike within the same distance band
            // and a start within 200 ms of the observed return to Ready.
            int tolerance = vote.Phase == FighterPhase.Landing ? landingTolerance : soon / 2;
            bool same = last.Clip == vote.Clip && vote.At > last.Start && vote.Start - last.Start <= stale &&
                Mathf.Abs(last.Offset - vote.Offset) <= tolerance && Mathf.Abs(last.Gap - vote.Gap) < .48f;
            samples.A = last;
            samples.B = vote;
            samples.Count = same ? Mathf.Min(9, samples.Count + 1) : 1;
            if (samples.Count >= 2 || Latest.Phase == vote.Phase)
            {
                Earlier = last;
                Latest = vote;
                Count = samples.Count;
            }
        }

        internal void Consume()
        {
            Due = 0;
            consumed = true;
        }

        private void Forget(Cue cue)
        {
            int i = Index(cue.Phase, cue.LeadIn);
            if (i < 0) return;
            groups[i] = default;
            if (Latest.Phase == cue.Phase && Latest.LeadIn == cue.LeadIn) Count = 0;
            Due = 0;
        }

        internal void Disprove(DuelActionAsset clip)
        {
            // Interval and landing forecasts can cite the very same openers.
            // Invalidate those samples through both routes, keeping other habits.
            for (int i=0; i<groups.Length; i++)
                if (groups[i].B.Clip == clip) groups[i] = default;
            if (Latest.Clip == clip)
            {
                Earlier = Latest = default;
                Count = 0;
            }
            if (pending.Clip == clip) pending = default;
            current = default;
            Due = 0;
        }

        private void Discard(bool negative)
        {
            if (negative && !consumed) Forget(current);
            current = default;
            Due = 0;
        }
    }
}
