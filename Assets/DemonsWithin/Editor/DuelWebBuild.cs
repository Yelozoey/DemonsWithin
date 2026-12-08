using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace DemonsWithin.Editor
{
    internal static class DuelWebBuild
    {
        // Run from a Web-only checkout with WebGL as the active build target.
        public static void Run()
        {
            string output = Environment.GetEnvironmentVariable("DEMONS_WEB_BUILD_OUTPUT");
            if (string.IsNullOrWhiteSpace(output) || EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
                throw new InvalidOperationException("Set DEMONS_WEB_BUILD_OUTPUT and pass -buildTarget WebGL.");
            if (Resources.Load<Font>("DuelWebFont") == null)
                throw new InvalidOperationException("Import the licensed Web UI font in the Web checkout first.");

            Directory.CreateDirectory(output);
            PlayerSettings.productName = "Demons Within Web";
            PlayerSettings.defaultWebScreenWidth = 960;
            PlayerSettings.defaultWebScreenHeight = 540;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.WebGL, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.WebGL, new[] { GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
            PlayerSettings.WebGL.decompressionFallback = false;
            PlayerSettings.WebGL.nameFilesAsHashes = true;
            // The LAN HTTP deployment uses normal HTTP caching for the hashed build files.
            PlayerSettings.WebGL.dataCaching = false;
            PlayerSettings.WebGL.initialMemorySize = 256;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
            var result = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[]
                {
                    "Assets/DemonsWithin/Scenes/MainMenu.unity",
                    "Assets/DemonsWithin/Scenes/TrainingArena.unity",
                    "Assets/DemonsWithin/Scenes/OlympianSkyArenaDuskPolished.unity"
                },
                locationPathName = output,
                target = BuildTarget.WebGL
            });
            BuildSummary summary = result.summary;
            Debug.Log($"Web build {summary.result}, {summary.totalSize} bytes, {summary.totalErrors} errors.");
            if (summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException("Unity Web build failed.");
        }
    }
}
