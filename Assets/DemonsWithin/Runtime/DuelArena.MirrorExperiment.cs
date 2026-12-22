#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyMirror(string folder, bool live)
        {
            var routine = MirrorRounds(folder, live);
            if (!live)
            {
                while (routine.MoveNext()) { }
                return;
            }
            enabled = false;
            double deadline = EditorApplication.timeSinceStartup + 90;
            EditorApplication.update += Advance;
            void Advance()
            {
                try
                {
                    Check(EditorApplication.timeSinceStartup < deadline, "Mirror deadline");
                    if (routine.MoveNext()) return;
                    EditorApplication.update -= Advance;
                    Debug.Log("Duel experiment passed: " + folder);
                    EditorApplication.Exit(0);
                }
                catch (Exception ex)
                {
                    EditorApplication.update -= Advance;
                    Debug.LogException(ex);
                    EditorApplication.Exit(1);
                }
            }
        }

        private IEnumerator<bool> MirrorRounds(string folder, bool live)
        {
            var results = new List<string> {
                "mode,script,steps,playerOpeners,demonOpeners,demonStarts,damageTaken,chaseSteps,guardSteps,circleSteps,firstPlayer,firstDemon,lastPlayer,lastDemon,lateStarts,lateChase,requests,selected"
            };
            var errors = new List<string>();
            string[] scripts = live ? new[] { "resume" } :
                new[] { "idle", "guard", "retreat", "circle", "approach", "single", "burst", "slow", "chain", "resume" };
            foreach (string mode in live ? new[] { "live" } : new[] { "before", "adaptive", "planner" })
            foreach (string script in scripts)
            {
                bool model = mode is "planner" or "live";
                bool quiet = script is "idle" or "guard" or "retreat" or "circle" or "approach";
                StartReplay(1512);
                roundCounted = true;
                player.SelectStyle(0);
                opponent.LegacyInitiative = mode == "before";
                opponent.ImitationEnabled = true;
                var planner = opponent.Tactics;
                if (model)
                {
                    planner.BeginLiveReplyTest();
                    opponent.EnableLlmMode(combatStep);
                }
                else opponent.ToggleAdaptation();
                int firstP = 0, firstD = 0, lastP = 0, lastD = 0, starts = 0, openers = 0, attempts = 0;
                int chase = 0, circle = 0, defend = 0, late = 0, lateChase = 0, initial = player.Health;
                double next = Time.realtimeSinceStartupAsDouble;
                int count = Mathf.RoundToInt((script == "resume" ? 19 : 12) / Time.fixedDeltaTime);
                for (int tick = 0; tick < count && !Finished; tick++)
                {
                    if (live)
                    {
                        while (Time.realtimeSinceStartupAsDouble < next) yield return true;
                        next += Time.fixedDeltaTime;
                        planner.Tick(Time.realtimeSinceStartupAsDouble, combatStep, player, demon);
                    }
                    float time = tick * Time.fixedDeltaTime;
                    var away = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).normalized;
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    float gap = Vector3.Distance(player.transform.position, demon.transform.position);
                    bool active = !quiet && (script == "resume" ? time >= 4 && time < 8 || time >= 13 && time < 15 :
                        time >= 1 && time < 7);
                    Vector3 direction = script switch
                    {
                        "retreat" => away,
                        "circle" => Vector3.Cross(Vector3.up, away),
                        "approach" when gap > 1.3f => -away,
                        _ when active && gap > 1.85f && (script != "single" || attempts == 0) => -away,
                        _ => Vector3.zero
                    };
                    bool strike = active && gap <= 2.05f && (script != "single" || attempts == 0) &&
                        (script == "chain" ? tick % 8 == 0 : player.CanAct &&
                            (script != "slow" || attempts == 0 || (combatStep - lastP) * Time.fixedDeltaTime > 2f));
                    int p = player.ActionVersion, d = demon.ActionVersion;
                    int prior = combatStep;
                    RunCommand(new Command {
                        movement = new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), direction), Vector3.Dot(front, direction)),
                        press = strike ? DuelAction.Quick : DuelAction.None, block = script == "guard"
                    });
                    if (combatStep == prior) continue;
                    if (p != player.ActionVersion && player.Move != null)
                    {
                        if (firstP == 0) firstP = combatStep;
                        if (player.ComboLength == 1) attempts++;
                        lastP = combatStep;
                    }
                    bool after = lastP != 0 && (combatStep - lastP) * Time.fixedDeltaTime > DuelMirror.QuietSeconds + .1f;
                    if (d != demon.ActionVersion && demon.Move != null)
                    {
                        if (firstD == 0) firstD = combatStep;
                        lastD = combatStep;
                        starts++;
                        if (demon.ComboLength == 1) openers++;
                        if (after) late++;
                    }
                    if (opponent.LiveTree.Intent == DuelTacticMove.Chase)
                    {
                        chase++;
                        if (after) lateChase++;
                    }
                    if (demon.Phase == FighterPhase.Guard) defend++;
                    if (opponent.LiveTree.Intent == DuelTacticMove.Circle && demon.WantsMovement) circle++;
                }
                var events = model ? planner.Audit() : null;
                int requests = events?.Count(e => e.kind == "request") ?? 0;
                int selected = events?.Count(e => e.kind == "selected") ?? 0;
                string name = mode + "-" + script;
                File.WriteAllText(Path.Combine(folder, name + ".json"),
                    recording.CaptureExperiment(combatStep, true, opponent.Model.EligibleCount, events));
                results.Add($"{mode},{script},{combatStep},{attempts},{openers},{starts},{initial-player.Health},{chase},{defend},{circle},{firstP},{firstD},{lastP},{lastD},{late},{lateChase},{requests},{selected}");
                File.WriteAllLines(Path.Combine(folder, "mirror.csv"), results);
                if (mode == "before") continue;
                var summary = opponent.Mirror.Snapshot();
                void Expect(bool valid, string reason) { if (!valid) errors.Add(name + ": " + reason); }
                Expect(summary.playerOpeners == attempts && summary.demonStarts == starts, "recording mismatch");
                bool probe = script is "idle" or "approach";
                Expect(openers <= attempts + (probe ? 1 : 0) && late == 0 && lateChase == 0, "extra pursuit");
                if (quiet)
                {
                    if (probe)
                    {
                        Expect(starts == 1 && openers == 1 && firstD * Time.fixedDeltaTime >= 5.4f,
                            "missing, repeated or early opening probe");
                        Expect(chase * Time.fixedDeltaTime <= 1.8f, "lengthy pursuit");
                    }
                    else
                    {
                        Expect(starts == 0 && player.Health == initial && requests == 0, "broke peace");
                        Expect(chase == 0, "chased");
                    }
                    if (script == "guard") Expect(defend > 20, "no guard");
                    if (script == "circle") Expect(circle > 20, "no sidestep");
                }
                else
                {
                    Expect(firstP > 0 && firstD > firstP, "no response or preempted");
                    if (script == "single") Expect(attempts == 1 && starts == 1, "one opener");
                    if (script == "resume") Expect(lastD * Time.fixedDeltaTime > 12, "no second exchange");
                }
                if (live)
                {
                    Expect(selected > 0 && events.Count(e => e.kind == "mirror_pause") == 2, "model or pause missing");
                    Expect(events.All(e => e.kind != "request" || e.step >= firstP), "early inference");
                }
            }
            Check(errors.Count == 0, string.Join(", ", errors));
        }
    }
}
#endif
