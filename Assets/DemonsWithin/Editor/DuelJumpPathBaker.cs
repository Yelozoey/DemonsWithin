using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    internal static class DuelJumpPathBaker
    {
        [MenuItem("Tools/Demons Within/烘焙挑空根位移", priority = 128)]
        public static void BakeLaunch()
        {
            var loadout = DuelLoadout.Default;
            var air = loadout?.Air ?? throw new InvalidOperationException("缺少空战配置");
            var roots = new List<DuelJumpMotion>();
            foreach (var style in loadout.Styles) Add(style.Launch);
            Add(air.NeutralLaunch);
            Add(air.ForwardLaunch);
            Add(air.SideLaunch);
            Add(air.BackLaunch);
            if (roots.Count == 0) throw new InvalidOperationException("没有可烘焙的挑空动作");
            Undo.RecordObject(loadout, "烘焙挑空根位移");
            air.LaunchRoots = roots.ToArray();
            EditorUtility.SetDirty(loadout);
            AssetDatabase.SaveAssetIfDirty(loadout);

            void Add(DuelActionAsset move)
            {
                if (move == null || move.Space != ActionSpace.GroundLaunch || move.Motions.Count != 1 ||
                    move.Motions[0].Frame != 0) return;
                var motion = move.Motions[0];
                var clip = motion.Clip;
                if (clip == null || roots.Exists(r => r.Clip == clip)) return;
                var track = new DuelAnimationPreview.RootTrack(clip);
                var origin = track.At(0f);
                int count = Mathf.Max(1, Mathf.CeilToInt(clip.length * 120f));
                var samples = new Vector3[count + 1];
                var max = 0f;
                for (int i = 0; i <= count; i++)
                {
                    var p = track.At(clip.length * i / count) - origin;
                    samples[i] = new Vector3(p.x, 0f, p.z);
                    max = Mathf.Max(max, samples[i].magnitude);
                }
                if (max < .01f) throw new InvalidOperationException($"{clip.name} 缺少平面根位移");
                var root = new DuelJumpMotion { Clip = clip, Duration = clip.length, Samples = samples };
                roots.Add(root);
                float contact = motion.ClipTime((float)move.HitStart / move.MotionEnd(0));
                var at = root.PositionAt(contact) - root.PositionAt(motion.ClipTime(0f));
                Debug.Log($"[LaunchPath] {move.name} {samples.Length} samples, contact {at:F4}, peak {max:F4}");
            }
        }

        [MenuItem("Tools/Demons Within/烘焙跳跃根位移", priority = 127)]
        public static void Bake()
        {
            DuelLoadout loadout = DuelLoadout.Default;
            DuelJumpMotion jump = loadout?.Air?.Jump;
            if (jump?.Clip == null || jump.Duration <= 0f || jump.Duration > jump.Clip.length)
                throw new InvalidOperationException("请在默认 Loadout 设置跳跃 Root 动画和有效的持续时间。");

            var track = new DuelAnimationPreview.RootTrack(jump.Clip, includeBakedHeight: true);
            Vector3 origin = track.At(0f);
            int intervals = Mathf.Max(1, Mathf.RoundToInt(jump.Duration * 60f));
            var samples = new Vector3[intervals + 1];
            float height = 0f;
            for (int i = 0; i <= intervals; i++)
            {
                samples[i] = track.At(jump.Duration * i / intervals) - origin;
                height = Mathf.Max(height, samples[i].y);
            }
            if (height <= .01f)
                throw new InvalidOperationException($"{jump.Clip.name} 没有可用的纵向根位移。");

            Undo.RecordObject(loadout, "烘焙跳跃根位移");
            jump.Samples = samples;
            EditorUtility.SetDirty(loadout);
            AssetDatabase.SaveAssetIfDirty(loadout);
        }
    }
}
