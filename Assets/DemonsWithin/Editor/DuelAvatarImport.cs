using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace DemonsWithin.Editor
{
    internal sealed class DuelAvatarImport : AssetPostprocessor
    {
        private const string Folder = "Assets/DemonsWithin/Resources/DuelAvatars/";
        private const string ShaderPath = "Packages/com.vrmc.vrm/MToon10/Shaders/vrmc_materials_mtoon_urp.shader";
        private const string ShaderName = "VRM10/Universal Render Pipeline/MToon10";
        private static readonly HashSet<string> Retried = new();
        private static bool queued;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved,
            string[] movedFrom, bool didDomainReload)
        {
            if (queued || (!didDomainReload && !Array.Exists(imported, IsRelevant) && !Array.Exists(moved, IsRelevant)))
                return;

            queued = true;
            EditorApplication.delayCall += RepairFailedImports;
        }

        private static bool IsRelevant(string path) => path == ShaderPath ||
            path.StartsWith(Folder, StringComparison.Ordinal) && path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase);

        private static void RepairFailedImports()
        {
            queued = false;
            if (EditorApplication.isPlayingOrWillChangePlaymode || Shader.Find(ShaderName) == null)
                return;

            Repair(Folder + "AvatarSample_M.vrm");
            Repair(Folder + "AvatarSample_B.vrm");
        }

        private static void Repair(string path)
        {
            if (AssetImporter.GetAtPath(path) is not ScriptedImporter importer || IsHumanoid(path) ||
                !Retried.Add(path))
                return;

            // The scripted import can run before the package's MToon shaders are available.
            using var settings = new SerializedObject(importer);
            SerializedProperty pipeline = settings.FindProperty("RenderPipeline");
            if (pipeline == null)
                return;

            int urp = Array.IndexOf(pipeline.enumNames, "UniversalRenderPipeline");
            if (urp < 0)
                return;

            if (pipeline.enumValueIndex != urp)
            {
                pipeline.enumValueIndex = urp;
                settings.ApplyModifiedPropertiesWithoutUndo();
                importer.SaveAndReimport();
            }
            else
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }

            if (IsHumanoid(path))
                Debug.Log($"Imported duel avatar with UniVRM and MToon: {path}");
        }

        private static bool IsHumanoid(string path)
        {
            GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            return model != null && model.TryGetComponent(out Animator animator) &&
                animator.avatar != null && animator.avatar.isHuman && animator.avatar.isValid;
        }
    }
}
