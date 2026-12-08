using System;
using UnityEditor;

namespace DemonsWithin.Editor
{
    internal sealed class DuelIdleRootImport : AssetPostprocessor
    {
        private const string IdlePath = "Assets/Lucy/Animation/Lucy_Idle.FBX";
        private static bool queued;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved,
            string[] movedFrom, bool didDomainReload)
        {
            if (queued || (!didDomainReload && !Array.Exists(imported, IsIdle) && !Array.Exists(moved, IsIdle)))
                return;

            queued = true;
            EditorApplication.delayCall += ExtractPlanarRoot;
        }

        private static bool IsIdle(string path) => path == IdlePath;

        private static void ExtractPlanarRoot()
        {
            queued = false;
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                AssetImporter.GetAtPath(IdlePath) is not ModelImporter importer)
                return;

            var clips = importer.clipAnimations;
            var idle = Array.Find(clips, clip => clip.name == "Lucy_Idle" && clip.lockRootPositionXZ);
            if (idle == null)
                return;

            idle.lockRootPositionXZ = false;
            importer.clipAnimations = clips;
            importer.SaveAndReimport();
        }
    }
}
