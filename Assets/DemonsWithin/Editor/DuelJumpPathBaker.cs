using System;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    internal static class DuelJumpPathBaker
    {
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
