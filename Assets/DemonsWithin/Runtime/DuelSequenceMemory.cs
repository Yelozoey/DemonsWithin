using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // One continuous, completed example from footwork to recovery. No input
    // buffer, camera direction, queued combo or model output enters this memory.
    internal sealed class DuelSequenceMemory
    {
        internal sealed class Sample
        {
            internal readonly DuelFootwork.Lead Lead;
            internal readonly DuelActionAsset Opener;
            internal readonly int Step;
            internal readonly float Range;
            internal readonly List<DuelContinuationMemory.Link> Links = new(4);
            internal int Previous, Examples, Revision, Finished, Length, Number;
            internal bool Dive, Prefix;
            internal bool Launch => Opener.Space == ActionSpace.GroundLaunch;
            internal bool Learned => Previous > 0 && Examples >= 2;
            internal DuelActionAsset Last => Links.Count == 0 ? Opener : Links[^1].To;

            internal Sample(DuelFighter actor, DuelFootwork.Lead lead, float range)
            {
                Lead = lead;
                Step = lead.End;
                Opener = actor.Move;
                Range = range;
            }

            internal bool Matches(Sample first, float delta, DuelAirMemory air)
            {
                if (first == null || first.Opener != Opener || first.Finished > Lead.Begin ||
                    first.Length != Length || first.Dive != Dive || !first.Lead.Similar(Lead, delta) ||
                    Mathf.Abs(first.Range - Range) > .66f || (Step - first.Step) * delta > 12f) return false;
                if (Launch) return air.Current(Opener, first.Step, Step);
                for (int i = 0; i < Links.Count; ++i)
                {
                    var a = first.Links[i];
                    var b = Links[i];
                    if (a.Input != b.Input || a.To != b.To ||
                        Mathf.Abs((a.Step - first.Step) - (b.Step - Step)) * delta > .24f) return false;
                }
                return true;
            }
        }

        [Serializable]
        internal sealed class Evidence
        {
            public int begin, stop, opener, finish, previous, examples, revision, length, rangeCm;
            public string direction, gait, clip, end, lastContact;
            public int[] links;
            public string[] actions;
        }

        [Serializable]
        internal sealed class Replay
        {
            public int previous, example, owner, begin, rest, opener, firstContact, hit, hurt, end;
            public int expected, started, travel, pause, actualMovement;
            public string direction, gait, result, last;
            public bool punished;
        }
        private readonly Queue<Replay> attempts = new(8);
        internal Replay[] Replays() => attempts.ToArray();
        internal Replay Begin(Sample sample, int owner, int step)
        {
            if (attempts.Count == DuelRecording.ExchangeLimit) attempts.Dequeue();
            var replay = new Replay {
                previous = sample.Previous, example = sample.Step, owner = owner, begin = step,
                expected = sample.Length, travel = sample.Lead.Moving, pause = sample.Lead.Pause,
                direction = sample.Lead.Direction.ToString(), gait = sample.Lead.Gait.ToString()
            };
            attempts.Enqueue(replay);
            return replay;
        }
        private readonly Queue<Evidence> records = new(8);
        private Sample writing, latest;
        private int version;
        private int punished;
        internal bool Cautious(int step) => punished > 0 && (step - punished) * Time.fixedDeltaTime < 5f && Learned == null;
        internal void Punish(Sample used, int step)
        {
            if (used == null || latest != null && latest.Revision != used.Revision) return;
            punished = step;
            latest = null;
            if (writing != null && writing.Lead.Begin <= step) writing = null;
        }
        private StrikeResult contact;
        internal int Dropped { get; private set; }
        internal Evidence[] Examples() => records.ToArray();
        internal Sample Learned => latest is { Learned: true } ? latest : null;
        internal bool ConfirmingLead => writing != null && latest != null && latest.Opener == writing.Opener &&
            writing.Lead.Similar(latest.Lead, Time.fixedDeltaTime);

        internal void Clear()
        {
            writing = latest = null;
            records.Clear();
            attempts.Clear();
            version = punished = Dropped = 0;
            contact = StrikeResult.None;
        }

        internal bool Current(Sample sample, int step, DuelAirMemory air) =>
            sample != null && sample.Learned && sample.Revision == latest?.Revision &&
            sample.Finished < step && (step - sample.Step) * Time.fixedDeltaTime <= 14f &&
            (!sample.Launch || air.Current(sample.Opener, sample.Step, step));

        // Prerequisite links have to connect. The last strike can be evaded:
        // it still shows which finisher was played, without proving a hit.
        private bool ResolvedFinish => contact is StrikeResult.Hit or StrikeResult.Guarded ||
            writing.Links.Count > 0 && contact is StrikeResult.Dodged or StrikeResult.Miss or
                StrikeResult.Parried or StrikeResult.Mikiri;

        // An interruption following an observed pair can confirm that prefix
        // but cannot teach an intentional stop after a single attack.
        internal void Observe(DuelFighter actor, int before, int step, float delta,
            DuelFootwork.Lead lead, float distance, DuelAirMemory air, int number)
        {
            bool changed = actor.ActionVersion != before;
            if (changed && actor.IsGroundOpener)
            {
                writing = lead.Valid && actor.ActiveAttackStyle != null &&
                    (actor.ActiveAttackStyle.Ground == actor.Move || actor.ActiveAttackStyle.Launch == actor.Move)
                    ? new Sample(actor, lead, distance) { Number = number } : null;
                version = actor.ActionVersion;
                contact = StrikeResult.None;
                return;
            }
            if (writing == null) return;
            if ((actor.Phase is FighterPhase.Broken or FighterPhase.Stagger) && !writing.Launch &&
                writing.Links.Count >= 1 && ResolvedFinish)
            {
                writing.Prefix = true;
                writing.Length = 1 + writing.Links.Count;
                Finish(step, delta, air);
                return;
            }
            if (actor.Phase is FighterPhase.Broken or FighterPhase.Stagger or FighterPhase.Dodge or FighterPhase.Down ||
                (step - writing.Step) * delta > 8.4f)
            {
                writing = null;
                return;
            }

            if (writing.Launch)
            {
                // AirMemory verifies actual launch, every hit and the separate landing clip.
                if (air.Example(writing.Opener) == writing.Step)
                {
                    writing.Length = air.Known(writing.Opener, out writing.Dive);
                    Finish(step, delta, air);
                }
                else if (actor.CanAct && !actor.IsAirborne) writing = null;
                return;
            }

            if (changed && actor.Move != null)
            {
                if (actor.ActiveAttackStyle == null || actor.Move.Space != ActionSpace.Ground ||
                    actor.ComboLength != writing.Links.Count + 2 || writing.Links.Count >= 6 ||
                    !FindLink(actor, step, out var link))
                {
                    writing = null;
                    return;
                }
                writing.Links.Add(link);
                contact = StrikeResult.None;
                version = actor.ActionVersion;
            }
            else if (actor.CanAct && !actor.IsAirborne && actor.Move == null)
            {
                if (ResolvedFinish)
                {
                    writing.Length = 1 + writing.Links.Count;
                    Finish(step, delta, air);
                }
                else writing = null;
            }
        }

        private bool FindLink(DuelFighter actor, int step, out DuelContinuationMemory.Link link)
        {
            link = default;
            if (contact is not (StrikeResult.Hit or StrikeResult.Guarded) || actor.Loadout.StyleChains == null)
                return false;
            // Infer an unambiguous route from visible assets and the action graph.
            foreach (var edge in actor.Loadout.StyleChains.Links)
            {
                if (!edge.IsValid || edge.From != writing.Last || edge.To != actor.Move ||
                    !edge.MatchesResult(contact) ||
                    edge.Input != DuelAction.Quick && !DuelCombo.IsBranchInput(edge.Input)) continue;
                if (link.To != null && link.Input != edge.Input) return false;
                link = new DuelContinuationMemory.Link(edge.From, edge.To, edge.Input, contact, step, 1);
            }
            return link.To != null;
        }

        internal void Contact(int playerVersion, StrikeResult result)
        {
            if (version != playerVersion || result == StrikeResult.None) return;
            // A conflicting approach becomes evidence only at contact, never during the hidden windup.
            if (latest != null && (writing == null || latest.Opener != writing.Opener ||
                !writing.Lead.Similar(latest.Lead, Time.fixedDeltaTime))) latest = null;
            if (writing != null && !writing.Launch && contact != StrikeResult.Hit) contact = result;
        }

        private void Finish(int step, float delta, DuelAirMemory air)
        {
            Sample sample = writing;
            writing = null;
            bool same = sample.Matches(latest, delta, air);
            sample.Previous = same ? latest.Step : 0;
            sample.Examples = same ? latest.Examples + 1 : 1;
            sample.Revision = same ? latest.Revision : sample.Step;
            sample.Finished = step;
            latest = sample;

            var e = new Evidence {
                begin = sample.Lead.Begin, stop = sample.Lead.Stop, opener = sample.Step, finish = step,
                direction = sample.Lead.Direction.ToString(), gait = sample.Lead.Gait.ToString(),
                previous = sample.Previous, examples = sample.Examples, revision = sample.Revision,
                clip = sample.Opener.name, length = sample.Length, rangeCm = Mathf.RoundToInt(sample.Range * 100),
                end = sample.Launch ? sample.Dive ? "dive" : "land" : sample.Prefix ? "interrupted" : "stop",
                lastContact = sample.Launch ? "" : contact.ToString(),
                links = new int[sample.Links.Count], actions = new string[sample.Links.Count]
            };
            for (int i = 0; i < sample.Links.Count; ++i)
            {
                e.links[i] = sample.Links[i].Step;
                e.actions[i] = sample.Links[i].To.name;
            }
            if (records.Count == DuelRecording.ExchangeLimit) { records.Dequeue(); Dropped++; }
            records.Enqueue(e);
        }
    }
}
