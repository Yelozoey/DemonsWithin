using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // Demonstrations are recorded from actions which actually landed. Inputs, queued
    // links, victim stun timers and the opponent's remaining windows aren't exposed.
    internal sealed class DuelAirMemory
    {
        [Serializable]
        internal sealed class Entry
        {
            public int example, opener, start, previous, hit, ordinal, diveStart, exampleDive, originalLaunch;
            public string clip, result;
        }

        private struct Note
        {
            internal DuelActionAsset Clip;
            internal int Step, Version, Departure;
            internal bool Confirmed;
        }

        private sealed class Line
        {
            internal readonly Note[] Notes = new Note[7];
            internal int Count;
            internal bool Rose;
            internal bool Dive => Count > 1 && Notes[Count - 1].Clip.Action == DuelAction.AirDive;
            internal void Add(DuelFighter actor, int step, int departure = 0)
            {
                Notes[Count++] = new Note { Clip = actor.Move, Version = actor.ActionVersion, Step = step, Departure = departure };
            }
        }

        private readonly Dictionary<DuelActionAsset, Line> byLaunch = new();
        private readonly Queue<Line> recent = new(4);
        private readonly Queue<Entry> echoes = new(20);
        private Line recording, playing;
        private int played, anchor, lastVersion, firstStep;
        private int departure, copiedDeparture;
        private OpponentIntent dive;
        private Entry active;
        internal int Demonstrations { get; private set; }
        internal int Links { get; private set; }
        internal int Hits { get; private set; }
        internal int Dives { get; private set; }
        internal int LastCopy { get; private set; }
        internal bool Repeating => playing != null;
        internal Entry[] Events() => echoes.ToArray();
        internal int Dropped { get; private set; }
        internal Entry Last => active;
        internal Entry Applied(int version) => version == lastVersion ? active : null;

        internal int Known(DuelActionAsset launch, out bool dive)
        {
            dive = false;
            if (launch == null || !byLaunch.TryGetValue(launch, out Line line)) return 0;
            dive = line.Dive;
            return line.Count;
        }

        internal int Example(DuelActionAsset launch) => launch != null && byLaunch.TryGetValue(launch, out var line)
            ? line.Notes[0].Step : 0;

        // A model may return after the next example. Keep the demonstrated timing it
        // saw only while the completed sequence still agrees with the latest one.
        private Line Resolve(DuelActionAsset launch, int example)
        {
            if (launch == null || !byLaunch.TryGetValue(launch,out Line latest)) return null;
            if (example == 0 || latest.Notes[0].Step == example) return latest;
            foreach (Line sample in recent)
            {
                if (sample.Notes[0].Step != example || sample.Count != latest.Count) continue;
                for (int i = 0; i < latest.Count; ++i)
                    if (sample.Notes[i].Clip != latest.Notes[i].Clip) return null;
                return sample;
            }
            return null;
        }

        internal bool Current(DuelActionAsset launch, int example, int step) =>
            example > 0 && step > example && step-example <= 1400 && Resolve(launch,example) != null;

        internal void Clear()
        {
            byLaunch.Clear();
            recent.Clear();
            recording = playing = null;
            active = null;
            departure = copiedDeparture = 0;
            dive = default;
            played = anchor = lastVersion = firstStep = 0;
            Demonstrations = Links = Hits = Dives = LastCopy = 0;
            echoes.Clear();
            Dropped = 0;
        }

        internal void Observe(DuelFighter actor, int previous, int step)
        {
            bool start = actor.ActionVersion != previous && actor.Move != null;
            if (start && actor.Move.Space == ActionSpace.GroundLaunch)
            {
                departure = 0;
                recording = new Line();
                recording.Add(actor, step);
                return;
            }
            if (recording == null) return;
            if (actor.Phase is FighterPhase.Down or FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Dodge ||
                step - recording.Notes[0].Step > 420)
            {
                recording = null;
                return;
            }

            recording.Rose |= actor.IsAirborne;
            // The non-attacking dive clip becomes a distinct, damaging landing clip.
            // Remember the visible takeoff. Only the subsequent landing can confirm it.
            if (actor.ActionVersion != previous && actor.CurrentAction != null &&
                actor.CurrentAction == actor.Loadout.Air?.Dive) departure = step;
            ref Note last = ref recording.Notes[recording.Count - 1];
            if (recording.Rose && !actor.IsAirborne && actor.Phase is FighterPhase.Landing or FighterPhase.Ready)
            {
                if (last.Confirmed)
                {
                    byLaunch[recording.Notes[0].Clip] = recording;
                    if (recent.Count == 4) recent.Dequeue();
                    recent.Enqueue(recording);
                    Demonstrations++;
                }
                recording = null;
                return;
            }
            if (!start) return;
            if (!last.Confirmed || recording.Count >= recording.Notes.Length ||
                actor.Move.Space != ActionSpace.Air && actor.Move.Action != DuelAction.AirDive)
            {
                recording = null;
                return;
            }
            recording.Add(actor, step, actor.Move.Action == DuelAction.AirDive ? departure : 0);
        }

        internal void Contact(int version, StrikeResult result)
        {
            if (recording == null || result == StrikeResult.None) return;
            ref Note note = ref recording.Notes[recording.Count - 1];
            if (version != note.Version || note.Confirmed) return;
            if (result == StrikeResult.Hit) note.Confirmed = true;
            else recording = null;
        }

        internal void Arm(DuelActionAsset launch, int step, int example = 0)
        {
            playing = null;
            dive = default;
            copiedDeparture = 0;
            if (launch == null || launch.Space != ActionSpace.GroundLaunch ||
                Resolve(launch,example) is not Line lesson || step - lesson.Notes[0].Step > 1400) return;
            playing = lesson;
            firstStep = anchor = step;
            played = 1;
        }

        // Freeze one completed example on a copied opener. Do not switch examples mid-air.
        // Returning true with an empty intent is the player's own pause or end of the line.
        internal bool Choose(DuelFighter actor, bool targetAirborne, float distance, int step, out OpponentIntent intent)
        {
            intent = default;
            if (playing == null) return false;
            if (actor.Phase is FighterPhase.Down or FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Dodge ||
                !actor.IsAirborne && actor.Move?.Space != ActionSpace.GroundLaunch || step - firstStep > 420)
            {
                playing = null;
                return false;
            }
            if (!actor.IsAirborne || !targetAirborne || played >= playing.Count) return true;
            var note = playing.Notes[played];
            int pause = (note.Departure > 0 ? note.Departure : note.Step) - playing.Notes[played - 1].Step;
            if (step - anchor < pause) return true;
            var action = actor.LegalAirEcho(note.Clip, distance);
            if (action == DuelAction.None) return true;
            intent = new OpponentIntent(DuelTacticMove.AirChain,
                action == DuelAction.AirDive ? Vector2.up : Vector2.zero, action, replaysStyle: true,
                branchTarget: note.Clip, branchReason: "demonstrated_air", branchDistance: distance,
                branchWindow: actor.AirWindow, exampleStep: note.Step);
            return true;
        }

        internal OpponentIntent TrackDive(DuelFighter actor, OpponentIntent request, int step)
        {
            if (request.Action == DuelAction.AirDive && request.BranchReason == "demonstrated_air" &&
                actor.CurrentAction != null && actor.CurrentAction == actor.Loadout.Air?.Dive)
            {
                dive = request;
                copiedDeparture = step;
            }
            else if (dive.BranchTarget != null)
            {
                var landed = dive;
                dive = default;
                if (actor.Move == landed.BranchTarget && playing != null) return landed;
                copiedDeparture = 0;
            }
            return default;
        }

        internal void Started(DuelFighter actor, int step, OpponentIntent branch)
        {
            if (playing == null || played >= playing.Count || branch.BranchReason != "demonstrated_air" ||
                actor.Move != playing.Notes[played].Clip || branch.ExampleStep != playing.Notes[played].Step) return;
            if (active != null && active.hit == 0 && active.result == "started") active.result = "interrupted";
            active = new Entry {
                example = branch.ExampleStep, opener = firstStep, start = step, previous = anchor,
                originalLaunch = playing.Notes[0].Step,
                diveStart = copiedDeparture, exampleDive = playing.Notes[played].Departure,
                ordinal = played + 1, clip = actor.Move.name, result = "started"
            };
            if (echoes.Count >= DuelRecording.ExchangeLimit) { echoes.Dequeue(); Dropped++; }
            echoes.Enqueue(active);
            if (actor.Move.Action == DuelAction.AirDive) Dives++;
            Links++;
            lastVersion = actor.ActionVersion;
            LastCopy = anchor = step;
            played++;
        }

        internal void Resolved(int version, StrikeResult result, int step)
        {
            if (active == null || active.result != "started" || active.hit != 0) return;
            if (version != lastVersion)
            {
                active.result = "interrupted";
                return;
            }
            if (result == StrikeResult.None) return;
            active.result = result.ToString();
            active.hit = step;
            if (result == StrikeResult.Hit) Hits++;
        }
    }
}
