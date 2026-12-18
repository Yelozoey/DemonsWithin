using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DemonsWithin
{
    public static class DuelWindowsBuild
    {
        public static void Run()
        {
            var output = Environment.GetEnvironmentVariable("DEMONS_WINDOWS_OUTPUT");
            if (string.IsNullOrWhiteSpace(output) || Directory.Exists(output))
                throw new ArgumentException("Use a new DEMONS_WINDOWS_OUTPUT directory.");
            string[] scenes = {
                "Assets/DemonsWithin/Scenes/MainMenu.unity",
                "Assets/DemonsWithin/Scenes/TrainingArena.unity",
                "Assets/DemonsWithin/Scenes/OlympianSkyArenaDuskPolished.unity"
            };
            bool qa = Environment.GetEnvironmentVariable("DEMONS_FILM_QA") == "1";
            string worker = Path.GetFullPath("Library/DuelInference/DuelInference.exe");
            string adapter = Path.GetFullPath("Training/DuelEcho/DuelEcho-1217-R10.gguf");
            if (!qa && (!File.Exists(worker) || !File.Exists(adapter)))
                throw new FileNotFoundException("Windows release requires the native worker and R10. See Tools/WindowsModelPlaytest.md.");
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                target = BuildTarget.StandaloneWindows64,
                extraScriptingDefines = qa ? new[] { "DEMONS_FILM_CHECK" } : Array.Empty<string>(),
                locationPathName = Path.Combine(output, "DemonsWithin.exe"),
                options = qa ? BuildOptions.Development : BuildOptions.None
            });
            Debug.Log("Blood Moon build: " + report.summary.result);
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException("Windows build failed");
            if (!qa)
            {
                string inference = Directory.CreateDirectory(Path.Combine(output, "Inference")).FullName;
                File.Copy(worker, Path.Combine(inference, Path.GetFileName(worker)));
                File.Copy(adapter, Path.Combine(inference, Path.GetFileName(adapter)));
            }
        }
    }
}
