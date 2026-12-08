using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DemonsWithin.Editor
{
    [InitializeOnLoad]
    internal static class DuelSceneAvatars
    {
        private sealed class Preview
        {
            public GameObject Source;
            public Animator Avatar;
            public (Renderer Mesh, bool Hidden)[] Original;
        }

        private static readonly Dictionary<FighterPresentation, Preview> Previews = new();
        private static readonly List<FighterPresentation> Stale = new();
        private static bool queued;

        static DuelSceneAvatars()
        {
            EditorApplication.hierarchyChanged += Schedule;
            EditorApplication.projectChanged += Schedule;
            EditorSceneManager.sceneOpened += (_, _) => Schedule();
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
            EditorApplication.quitting += Clear;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode)
                    Clear();
                else if (state == PlayModeStateChange.EnteredEditMode)
                    Schedule();
            };
            Schedule();
        }

        private static void Schedule()
        {
            if (queued || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            queued = true;
            EditorApplication.delayCall += Refresh;
        }

        private static void Refresh()
        {
            queued = false;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            foreach (var (actor, preview) in Previews)
                if (actor == null || !actor.isActiveAndEnabled || actor.AvatarPrefab != preview.Source || preview.Avatar == null)
                    Stale.Add(actor);
            foreach (FighterPresentation actor in Stale)
            {
                Release(Previews[actor]);
                Previews.Remove(actor);
            }
            Stale.Clear();

            foreach (var actor in Object.FindObjectsByType<FighterPresentation>(FindObjectsSortMode.None))
            {
                if (!actor.isActiveAndEnabled || Previews.ContainsKey(actor) ||
                    EditorSceneManager.IsPreviewScene(actor.gameObject.scene))
                    continue;
                GameObject source = actor.AvatarPrefab;
                Animator original = actor.VisualAnimator;
                Animator replacement = FighterPresentation.CreateAvatarVisual(source, original,
                    actor.SuppressesShadowCasting, actor.UsesCourtyardLighting);
                if (replacement == null)
                    continue;

                replacement.gameObject.hideFlags = HideFlags.HideAndDontSave;
                if (actor.IdleSkirtAngle > 0f)
                    new DuelSkirtFit(replacement, actor.IdleSkirtAngle).Apply(true, 1f);
                Renderer[] meshes = original.GetComponentsInChildren<Renderer>(true);
                var hidden = new (Renderer, bool)[meshes.Length];
                for (int i = 0; i < meshes.Length; i++)
                {
                    hidden[i] = (meshes[i], meshes[i].forceRenderingOff);
                    meshes[i].forceRenderingOff = true;
                }
                Previews.Add(actor, new Preview { Source = source, Avatar = replacement, Original = hidden });
            }
            SceneView.RepaintAll();
        }

        private static void Clear()
        {
            foreach (Preview preview in Previews.Values)
                Release(preview);
            Previews.Clear();
        }

        private static void Release(Preview preview)
        {
            foreach (var (mesh, hidden) in preview.Original)
                if (mesh != null)
                    mesh.forceRenderingOff = hidden;
            if (preview.Avatar != null)
                Object.DestroyImmediate(preview.Avatar.gameObject);
        }
    }
}
