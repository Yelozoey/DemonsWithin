using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // Post-step audit only. The opponent never receives this object. Counters key
    // off committed action versions so a buffered tap or a strike window cannot
    // inflate the number of openers.
    internal sealed class DuelLaunchLog
    {
        [Serializable]
        internal sealed class Attempt
        {
            public int start, end, version;
            public int readMs, recognized, threat, defense;
            public int defenseEvidence, defenseConfirmed;
            public string defenseSource;
            public float gap, finalGap, lateral, bearing;
            public string clip, before, response, phase, result;
            public bool lifted, knockout, traded, followable;
            public bool airAudited;
            public int nearestStep, airStart, airStrikes, airHits, firstContact, dive, landing, damageAfterLift;
            public float clearance;
            public string nearestAxis, firstClip, firstResult, landingResult;
            [NonSerialized] internal Vector3 origin, line;
            [NonSerialized] internal FighterPhase lastPhase;
        }

        private readonly Queue<Attempt> attempts = new();
        private Attempt current, route;
        private DuelFighter.Clearance nearest;
        private int routeVersion, hitVersion;
        internal int Dropped { get; private set; }
        internal int Opportunities { get; private set; }
        internal int FirstStarted { get; private set; }
        internal int FirstConnected { get; private set; }
        internal int RangeMisses { get; private set; }
        internal DuelFighter.Clearance LastMiss { get; private set; }

        internal void Clear()
        {
            current = route = null;
            FirstStarted = FirstConnected = Opportunities = RangeMisses = 0;
            LastMiss = nearest = default;
            attempts.Clear();
            Dropped = 0;
        }

        internal Attempt[] Snapshot() => attempts.ToArray();

        internal void Track(int step, DuelFighter player, DuelFighter rival, int previousVersion,
            Vector3 from, Vector3 to, FighterPhase phaseBefore, DuelOpponent opponent)
        {
            var perception = opponent.Perception;
            if (route != null && player.ActionVersion != previousVersion) StartLink(step, player);
            if (current != null && current.version != player.ActionVersion)
                Close(step, "Interrupted");

            if (player.ActionVersion != previousVersion && player.Move?.Space == ActionSpace.GroundLaunch)
            {
                var line = Vector3.ProjectOnPlane(to-from, Vector3.up);
                nearest = default;
                current = new Attempt
                {
                    start = step, version = player.ActionVersion, clip = player.Move.name, airAudited = true,
                    origin = from, line = line.normalized, gap = line.magnitude,
                    before = phaseBefore.ToString(), result = "Open"
                };
                if (attempts.Count >= DuelRecording.ExchangeLimit) { attempts.Dequeue(); Dropped++; }
                attempts.Enqueue(current);
            }
            if (current == null) return;
            var axis = Vector3.ProjectOnPlane(rival.transform.position-player.transform.position,Vector3.up);
            current.finalGap = axis.magnitude;
            current.bearing = Vector3.SignedAngle(current.line,axis,Vector3.up);
            var path = player.transform.position-current.origin;
            float side = Vector3.Dot(path,Vector3.Cross(Vector3.up,current.line));
            current.lateral = Mathf.Max(current.lateral,Mathf.Abs(side));
            if (perception.Start == current.start)
            {
                current.readMs = Mathf.RoundToInt(perception.Latency * 1000f);
                if (perception.Recognized && current.recognized == 0) current.recognized = step;
                if (opponent.LiveTree.Threat && current.threat == 0) current.threat = step;
            }
            if (current.defense == 0 && Defending(rival.Phase))
            {
                current.response = rival.Phase.ToString();
                current.defense = step;
                bool held = phaseBefore == rival.Phase;
                current.defenseSource = held ? "held" : opponent.DefenseSource ?? "unspecified";
                if (!held)
                {
                    current.defenseEvidence = opponent.DefenseEvidence;
                    current.defenseConfirmed = opponent.DefenseConfirmed;
                }
            }
            if (current.phase == null || current.lastPhase != rival.Phase)
            {
                current.lastPhase = rival.Phase;
                current.phase = rival.Phase.ToString();
            }
        }

        internal void Measure(int step, DuelFighter.LaunchCheck check)
        {
            if (current == null || check.Axis == DuelFighter.Clearance.Unmeasured ||
                current.nearestStep > 0 && check.Metres >= current.clearance &&
                check.Axis != DuelFighter.Clearance.Wall) return;
            current.nearestStep = step;
            current.clearance = check.Metres;
            nearest = check.Axis;
        }

        // Read the version after Step but before either combatant reacts. A dive
        // has its own non-attacking descent and a separate ground impact action.
        private void StartLink(int step, DuelFighter player)
        {
            var clip = player.CurrentAction;
            if (clip == null) return;
            if (clip == player.Loadout.Air?.Dive)
            {
                route.dive = step;
                return;
            }
            if (clip == player.Loadout.Air?.DiveLanding && route.dive > 0)
            {
                routeVersion = player.ActionVersion;
                return;
            }
            if (player.Move?.Space != ActionSpace.Air || player.ComboLength < 2)
            {
                route = null;
                return;
            }
            routeVersion = player.ActionVersion;
            if (++route.airStrikes != 1) return;
            FirstStarted++;
            route.airStart = step;
            route.firstClip = clip.name;
            route.firstResult = "unresolved";
        }

        internal void LinkResult(int step, int version, StrikeResult result, int damage)
        {
            if (route == null || version != routeVersion || result == StrikeResult.None) return;
            if (result == StrikeResult.Hit) route.damageAfterLift += damage;
            if (route.dive > 0)
            {
                route.landing = step;
                route.landingResult = result.ToString();
                route = null;
                return;
            }
            if (route.airStrikes == 1 && (route.firstContact == 0 ||
                result == StrikeResult.Hit && hitVersion != version))
            {
                route.firstContact = step;
                route.firstResult = result.ToString();
                if (result == StrikeResult.Hit) FirstConnected++;
            }
            if (result != StrikeResult.Hit || version == hitVersion) return;
            hitVersion = version;
            route.airHits++;
        }

        private static bool Defending(FighterPhase phase) =>
            phase is FighterPhase.Guard or FighterPhase.Parry or FighterPhase.Mikiri or FighterPhase.Dodge;

        internal void Resolve(int step, StrikeResult strike, DuelFighter target, bool traded, bool followable)
        {
            if (current == null || strike == StrikeResult.None) return;
            current.knockout = strike == StrikeResult.Hit && target.Phase == FighterPhase.Down;
            current.lifted = strike == StrikeResult.Hit && target.IsAirborne && !current.knockout;
            current.traded = traded;
            current.followable = current.lifted && !traded && followable;
            if (current.followable)
            {
                route = current;
                routeVersion = hitVersion = -1;
                Opportunities++;
            }
            if (strike == StrikeResult.Miss)
            {
                LastMiss = nearest;
                if (nearest == DuelFighter.Clearance.Range) RangeMisses++;
            }
            Close(step,strike.ToString());
        }

        internal void AfterStep(int step, DuelFighter player, bool finished)
        {
            if (route != null && (finished || player.Phase is FighterPhase.Down or FighterPhase.Stagger or FighterPhase.Broken ||
                !player.IsAirborne && player.Move?.Space != ActionSpace.GroundLaunch &&
                (route.dive == 0 || player.CurrentAction != player.Loadout.Air?.DiveLanding))) route = null;
            if (current == null) return;
            if (player.ActionVersion != current.version) Close(step,"Interrupted");
            else if (finished) Close(step,"Ended");
        }

        private void Close(int step,string result)
        {
            current.nearestAxis = nearest.ToString();
            current.end = step;
            current.result = result;
            current = null;
        }
    }
}
