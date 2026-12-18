#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // No teleport at contact. The evasion deliberately begins before the first
        // active frame, independent of the observed input on the other side.
        internal void VerifyLaunchExits(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder,"launch-exits.csv"));
            log.WriteLine("style,gap,case,buffer,result,contact,land,ready,extraHeight,afterTravel,contactGap,maxGap,starts,window,pass");
            int passed = 0, count = 0, evaded = 0, missed = 0, guarded = 0;
            foreach (string kind in new[] { "stationary", "left", "right", "guard" })
            foreach (float near in new[] { .82f, 1.26f, 1.72f })
            for (int style = 0; style < 4; ++style)
            foreach (DuelAction buffered in new[] { DuelAction.None, DuelAction.Quick, DuelAction.AirDive })
            {
                float gap = kind == "stationary" ? near+3.3f : near;
                PlaceDefense(gap,style);
                opponent.ExperimentIntent = new OpponentIntent();
                for (int i=0; i<5; ++i) RunCommand(default);
                int contact = -1, land = -1, ready = -1, starts = 0;
                float extra = 0, drift = 0, contactGap = 0, maxGap = 0;
                bool window = false;
                Vector3 position = default;
                for (int tick=0; tick<110; ++tick)
                {
                    opponent.ExperimentIntent = kind == "guard" ? new OpponentIntent(DuelTacticMove.Guard) :
                        tick == 0 && kind is "left" or "right" ?
                            new OpponentIntent(DuelTacticMove.Avoid,kind == "left" ? Vector2.left : Vector2.right,
                                DuelAction.Dodge) : new OpponentIntent();
                    int prior = player.ActionVersion;
                    RunCommand(new Command { press = tick == 0 ? DuelAction.AirOpener :
                        tick == 3 ? buffered : DuelAction.None });
                    if (prior != player.ActionVersion && player.Move != null) ++starts;
                    window |= player.AirWindow > 0f || player.CarryingAirTarget;
                    if (filmLeftHit == StrikeResult.None) continue;
                    Vector3 here = player.transform.position;
                    float separation = Vector3.ProjectOnPlane(here-demon.transform.position,Vector3.up).magnitude;
                    if (contact < 0)
                    {
                        contact = tick;
                        position = here;
                        contactGap = separation;
                    }
                    drift = Mathf.Max(drift,Vector3.ProjectOnPlane(here-position,Vector3.up).magnitude);
                    extra = Mathf.Max(extra,here.y-position.y);
                    maxGap = Mathf.Max(maxGap,separation);
                    if (land < 0 && !player.IsAirborne) land = tick;
                    if (ready < 0 && !player.IsAirborne && player.CanAct) ready = tick;
                }
                if (filmLeftHit == StrikeResult.Dodged) ++evaded;
                if (filmLeftHit == StrikeResult.Miss) ++missed;
                if (filmLeftHit == StrikeResult.Guarded) ++guarded;
                bool expected = kind == "guard" ? filmLeftHit == StrikeResult.Guarded :
                    kind == "stationary" ? filmLeftHit == StrikeResult.Miss :
                    filmLeftHit is StrikeResult.Dodged or StrikeResult.Miss;
                bool valid = expected && contact >= 0 && land >= contact && ready >= land &&
                    (land-contact)*Time.fixedDeltaTime <= .40f && (ready-contact)*Time.fixedDeltaTime <= .80f &&
                    extra < .055f && drift <= .46f && !demon.IsAirborne && !window && starts == 1 &&
                    bufferedAction == DuelAction.None;
                log.WriteLine(FormattableString.Invariant(
                    $"{style},{gap:F2},{kind},{buffered},{filmLeftHit},{contact},{land},{ready},{extra:F3},{drift:F3},{contactGap:F3},{maxGap:F3},{starts},{window},{valid}"));
                if (valid) ++passed;
                ++count;
            }
            opponent.ExperimentIntent = null;
            Debug.Log($"Duel QA: launcher exits {passed}/{count}, guarded {guarded}, dodged {evaded}, whiffed {missed}");
            DuelExperiment.Check(passed == count && evaded > 0 && missed >= count/4 && guarded == count/4,
                $"Launcher exit failures {count-passed}");
        }
    }
}
#endif
