using System;
using UnityEditor;

namespace DemonsWithin.Editor
{
    internal sealed class DuelAirRootImport : AssetPostprocessor
    {
        private const string Battle = "Assets/Lucy/Animation/Battle/Root/";
        private static readonly string[] Clips =
        {
            "Lucy_Air_Attack_01_Root", "Lucy_Air_Attack_02_Root", "Lucy_Air_Attack_03_Root",
            "Lucy_Air_Attack_04_Root", "Lucy_Air_Attack_04_1_Root",
            "Lucy_Air_Attack_05_Root", "Lucy_Air_Attack_05_1_Root",
            "Lucy_Air_Attack_Combo01_1_Root", "Lucy_Air_Attack_Combo01_2_Root",
            "Lucy_Air_Attack_Combo02_1_Root", "Lucy_Air_Attack_Combo02_2_Root",
            "Lucy_Air_Kick_7_Start_Root"
        };
        private static bool queued;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved,
            string[] movedFrom, bool didDomainReload)
        {
            if (queued || (!didDomainReload && !Array.Exists(imported, IsAirSource) && !Array.Exists(moved, IsAirSource)))
                return;
            queued = true;
            EditorApplication.delayCall += ExtractHeight;
        }

        private static string PathOf(string clip) => Battle + clip + ".FBX";

        private static bool IsAirSource(string path) => Array.Exists(Clips, clip => PathOf(clip) == path);

        private static void ExtractHeight()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                queued = false;
                return;
            }
            try
            {
                foreach (string name in Clips)
                {
                    if (AssetImporter.GetAtPath(PathOf(name)) is not ModelImporter importer)
                        continue;
                    var clips = importer.clipAnimations;
                    var motion = Array.Find(clips, clip => clip.name == name && clip.lockRootHeightY);
                    if (motion == null)
                        continue;
                    motion.lockRootHeightY = false;
                    importer.clipAnimations = clips;
                    importer.SaveAndReimport();
                }
            }
            finally
            {
                queued = false;
            }
        }
    }
}
