using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    internal static class DuelDodgePathBaker
    {
        private static readonly string[] Headings = { "F", "R", "B", "L" };

        // Read-only audit. Compare imported root travel with the nominal distance
        // on the action before assigning a clip to a tactical step.
        public static void Audit()
        {
            string output = Environment.GetEnvironmentVariable("DEMONS_EXPERIMENT_DIR");
            if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("Missing output folder.");
            System.IO.Directory.CreateDirectory(output);
            var library = LucyCombatLibrary.Load();
            var actor = DuelAnimationPreview.ResolveAnimator(DuelLoadout.Default.Animation.PreviewModel);
            float scale = actor != null && actor.isHuman ? actor.humanScale : 1f;
            using var csv = new System.IO.StreamWriter(System.IO.Path.Combine(output, "footwork-paths.csv"));
            csv.WriteLine("clip,seconds,invulnerableFrom,invulnerableUntil,nominal,at100,at200,at300,at500,x,z,metres,travelSeconds");
            foreach (var item in library.Entries.Where(e => e.Kind == LucyCombatKind.Dodge && e.Take == LucyTake.Root))
            {
                if (item.Action == null || item.Clip == null) continue;
                var action = item.Action;
                var track = new DuelAnimationPreview.RootTrack(item.Clip);
                float rate = action.Rate;
                float duration = action.Length / rate;
                var origin = track.At(0f);
                Vector3 At(float time) => (track.At(item.Clip.length * Mathf.Clamp01(time / duration)) - origin) * scale;
                var end = At(duration);
                float travel = duration;
                for (int f = 59; f >= 0; --f)
                {
                    float at = duration * f / 60f;
                    if ((At(at) - end).sqrMagnitude > .0004f) break;
                    travel = at;
                }
                csv.WriteLine(FormattableString.Invariant(
                    $"{item.Source},{duration:F3},{action.DefenseStart / rate:F3},{action.DefenseEnd / rate:F3},{action.DodgeDistance:F3},{At(.1f).magnitude:F3},{At(.2f).magnitude:F3},{At(.3f).magnitude:F3},{At(.5f).magnitude:F3},{end.x:F3},{end.z:F3},{end.magnitude:F3},{travel:F3}"));
            }
        }

        [MenuItem("Tools/Demons Within/烘焙闪避根位移", priority = 126)]
        public static void Bake()
        {
            var library = LucyCombatLibrary.Load();
            var loadout = DuelLoadout.Default;
            if (library == null || loadout?.Dodges == null)
                throw new InvalidOperationException("请先导入 Lucy 并生成动作库。");

            var actor = DuelAnimationPreview.ResolveAnimator(loadout.Animation.PreviewModel);
            float scale = actor != null && actor.isHuman ? actor.humanScale : 1f;
            var actions = library.Entries.Where(entry => entry.Kind == LucyCombatKind.Dodge && entry.Take == LucyTake.Root)
                .ToDictionary(entry => entry.Source);
            var avoid = ReadSeries("Avoid");
            var slide = ReadSeries("Slide");
            var longDodge = ReadSeries("Dodge");
            foreach (var (action, path) in avoid.Concat(slide).Concat(longDodge))
            {
                action.DodgePath = path;
                EditorUtility.SetDirty(action);
                Debug.Log($"[DodgePath] {action.name}: {path.Evaluate(1f).magnitude:0.000} m, " +
                    $"{path.TravelEnd * action.Length / action.Rate:0.000} s travel.");
            }

            loadout.Dodges.Avoid = avoid.Select(item => item.Action).ToArray();
            loadout.Dodges.Slide = slide.Select(item => item.Action).ToArray();
            loadout.Dodges.Long = longDodge.Select(item => item.Action).ToArray();
            AssignSteps(library, loadout, scale);
            EditorUtility.SetDirty(loadout);
            AssetDatabase.SaveAssets();

            (DuelActionAsset Action, DodgeRootPath Path)[] ReadSeries(string family) => Headings.Select(direction =>
            {
                LucyCombatEntry entry = actions[$"Lucy_{family}_{direction}_Root"];
                return (entry.Action, ReadPath(entry.Clip, scale));
            }).ToArray();
        }

        [MenuItem("Tools/Demons Within/烘焙近身侧步", priority = 127)]
        public static void BakeSteps()
        {
            var library = LucyCombatLibrary.Load();
            var loadout = DuelLoadout.Default;
            if (library == null || loadout?.Dodges == null)
                throw new InvalidOperationException("请先导入角色并生成动作库。");
            var actor = DuelAnimationPreview.ResolveAnimator(loadout.Animation.PreviewModel);
            AssignSteps(library, loadout, actor != null && actor.isHuman ? actor.humanScale : 1f);
            EditorUtility.SetDirty(loadout);
            AssetDatabase.SaveAssetIfDirty(loadout);
            AssetDatabase.SaveAssetIfDirty(library);
        }

        private static void AssignSteps(LucyCombatLibrary library, DuelLoadout loadout, float scale)
        {
            var left = Resolve("L", -1);
            var right = Resolve("R", 1);
            loadout.Dodges.StepLeft = Assign(left);
            loadout.Dodges.StepRight = Assign(right);
            EditorUtility.SetDirty(library);

            (DuelActionAsset Action, DodgeRootPath Path) Resolve(string side, int sign)
            {
                var item = library.Entries.Single(e => e.Source == $"Lucy_FightAvoid_{side}_Root");
                var path = ReadPath(item.Clip, scale);
                Vector3 end = path.Evaluate(1f);
                if (end.x * sign is < .65f or > 1.45f || Mathf.Abs(end.z) > .25f ||
                    item.Action.Motions.Count != 1 || item.Action.Motions[0].Clip != item.Clip)
                    throw new InvalidOperationException("Invalid lateral step " + item.Source);
                return (item.Action, path);
            }

            DuelActionAsset Assign((DuelActionAsset Action, DodgeRootPath Path) item)
            {
                item.Action.DodgePath = item.Path;
                EditorUtility.SetDirty(item.Action);
                Debug.Log($"[DodgePath] {item.Action.name} baked {item.Path.Evaluate(1f).x:F3} m");
                return item.Action;
            }
        }

        private static DodgeRootPath ReadPath(AnimationClip clip, float scale)
        {
            var track = new DuelAnimationPreview.RootTrack(clip);
            int intervals = Mathf.Max(1, Mathf.CeilToInt(clip.length * 120f));
            var path = new DodgeRootPath { SourceClip = clip, Samples = new Vector2[intervals + 1] };
            Vector3 start = track.At(0f);
            for (int i = 0; i <= intervals; i++)
            {
                Vector3 position = (track.At(i * clip.length / intervals) - start) * scale;
                path.Samples[i] = new Vector2(position.x, position.z);
            }
            Vector3 end = path.Evaluate(1f);
            if (end.sqrMagnitude < .01f)
                throw new InvalidOperationException($"{clip.name} 没有可用的平面根位移。");
            for (int frame = 59; frame >= 0; frame--)
            {
                float fraction = frame / 60f;
                if ((path.Evaluate(fraction) - end).sqrMagnitude > .0004f)
                    break;
                path.TravelEnd = fraction;
            }
            return path;
        }
    }
}
