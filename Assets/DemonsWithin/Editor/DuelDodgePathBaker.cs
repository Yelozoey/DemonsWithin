using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    internal static class DuelDodgePathBaker
    {
        private static readonly string[] Headings = { "F", "R", "B", "L" };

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
            EditorUtility.SetDirty(loadout);
            AssetDatabase.SaveAssets();

            (DuelActionAsset Action, DodgeRootPath Path)[] ReadSeries(string family) => Headings.Select(direction =>
            {
                LucyCombatEntry entry = actions[$"Lucy_{family}_{direction}_Root"];
                return (entry.Action, ReadPath(entry.Clip, scale));
            }).ToArray();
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
