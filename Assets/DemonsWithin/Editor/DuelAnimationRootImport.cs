using System;
using System.Collections.Generic;
using UnityEditor;

namespace DemonsWithin.Editor
{
    internal sealed class DuelAnimationRootImport : AssetPostprocessor
    {
        private const string InplaceBattles = "Assets/Lucy/Animation/Battle/Inplace/";
        private const string DiveLoop = "Assets/Lucy/Animation/Battle/Root/Lucy_Air_Kick_7_Loop_Root.FBX";

        // These baked poses drift when they blend into a standing recovery.
        // Their action assets already set RootMotionScale to zero during the strike.
        private static readonly HashSet<string> ExtractPlanarRecovery = new(StringComparer.Ordinal)
        {
            "Lucy_FightFist01_2_Inplace", "Lucy_FightFist02_2a_Inplace", "Lucy_FightFist02_2b_Inplace",
            "Lucy_FightFist04_2_Inplace", "Lucy_Fist01_2a_Inplace", "Lucy_Fist01_2b_Inplace",
            "Lucy_Fist02_2_Inplace", "Lucy_Fist05_2_Inplace", "Lucy_Fist05_3_Inplace", "Lucy_Fist05_4_Inplace",
            "Lucy_Fist07_2a_Inplace", "Lucy_Fist07_2b_Inplace", "Lucy_Fist08_2_Inplace", "Lucy_Fist10_2_Inplace",
            "Lucy_Fist11_2_Inplace", "Lucy_Kick_Combo01_2_Inplace", "Lucy_Kick_Combo01_3_Inplace",
            "Lucy_Kick_Combo01_4_Inplace", "Lucy_Kick_Combo01_5_Inplace", "Lucy_Kick_Combo02_2_Inplace",
            "Lucy_Kick_Combo02_3_Inplace", "Lucy_Kick_Combo03_2_Inplace", "Lucy_Kick_Combo03_3_Inplace",
            "Lucy_Kick_Combo03_4_Inplace"
        };

        private void OnPreprocessAnimation()
        {
            if (!assetPath.StartsWith("Assets/Lucy/Animation/", StringComparison.OrdinalIgnoreCase) ||
                assetImporter is not ModelImporter { animationType: ModelImporterAnimationType.Human } importer)
                return;

            var clips = importer.clipAnimations;
            if (clips.Length == 0)
                clips = importer.defaultClipAnimations;

            bool isInplaceBattle = assetPath.StartsWith(InplaceBattles, StringComparison.OrdinalIgnoreCase);
            bool isDiveLoop = assetPath.Equals(DiveLoop, StringComparison.OrdinalIgnoreCase);
            bool turnInPlace = assetPath.StartsWith("Assets/Lucy/Animation/Movement/Inplace/Lucy_Turn",
                StringComparison.OrdinalIgnoreCase);
            bool changed = false;
            foreach (var clip in clips)
            {
                // Keep yaw out of the retargeted hips. The capsule follows the live
                // target and Animancer supplies the pivot footwork.
                if (turnInPlace && clip.lockRootRotation && clip.name is
                    "Lucy_TurnL_90_Inplace" or "Lucy_TurnR_90_Inplace" or
                    "Lucy_TurnL_180_Inplace" or "Lucy_TurnR_180_Inplace")
                {
                    clip.lockRootRotation = false;
                    changed = true;
                }
                if (isDiveLoop && (!clip.loopTime || !clip.loopPose))
                {
                    clip.loopTime = true;
                    clip.loopPose = true;
                    changed = true;
                }
                bool extract = isInplaceBattle && clip.lockRootPositionXZ && ExtractPlanarRecovery.Contains(clip.name);
                if (!clip.keepOriginalPositionXZ && !extract)
                    continue;

                clip.keepOriginalPositionXZ = false;
                if (extract)
                    clip.lockRootPositionXZ = false;
                changed = true;
            }

            if (changed)
                importer.clipAnimations = clips;
        }
    }
}
