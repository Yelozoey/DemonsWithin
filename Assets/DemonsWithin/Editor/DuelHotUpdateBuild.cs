using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;

namespace DemonsWithin.Editor
{
    public static class DuelHotUpdateBuild
    {
        private const string Package = "DuelLive";
        private const string MenuArtwork = "Assets/DemonsWithin/Resources/MainMenuInterface.png";
        private const string HudArtwork = "Assets/DemonsWithin/Resources/DuelHudSkin.png";
        private const string Config = "Assets/DemonsWithin/Resources/DuelHotUpdateConfig.json";

        public static void BuildReleaseAssets()
        {
            string output = Required("DEMONS_UPDATE_BUNDLE_OUTPUT");
            string version = Required("DEMONS_UPDATE_ASSET_VERSION");
            string artwork = Environment.GetEnvironmentVariable("DEMONS_UPDATE_ARTWORK") ?? MenuArtwork;
            string skin = Environment.GetEnvironmentVariable("DEMONS_UPDATE_HUD_SKIN") ?? HudArtwork;
            string artGuid = AssetDatabase.AssetPathToGUID(artwork);
            if (string.IsNullOrEmpty(artGuid) || Path.GetFileNameWithoutExtension(artwork) != "MainMenuInterface")
                throw new InvalidOperationException("A MainMenuInterface texture must be available.");
            string skinGuid = AssetDatabase.AssetPathToGUID(skin);
            var skinTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(skin);
            if (string.IsNullOrEmpty(skinGuid) || Path.GetFileNameWithoutExtension(skin) != "DuelHudSkin" ||
                skinTexture == null || skinTexture.width != 1024 || skinTexture.height != 1024)
                throw new InvalidOperationException("A 1024×1024 DuelHudSkin texture must be available.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,47}\z") ||
                version.EndsWith(".", StringComparison.Ordinal))
                throw new ArgumentException("Invalid asset version.");
            string export = Path.Combine(Path.GetFullPath(output), "publish", version);
            if (Directory.Exists(export))
                throw new InvalidOperationException($"Asset release already exists: {export}");

            var packages = BundleCollectorSettingData.Setting.Packages;
            if (packages.Exists(package => package.PackageName == Package))
                throw new InvalidOperationException($"A {Package} collector already exists.");

            var livePackage = new BundleCollectorPackage { PackageName = Package, EnableAddressable = true };
            var group = new BundleCollectorGroup { GroupName = "Menu" };
            group.Collectors.Add(new BundleCollector
            {
                CollectPath = artwork, CollectorGUID = artGuid, PackRuleName = nameof(PackSeparately)
            });
            group.Collectors.Add(new BundleCollector
            {
                CollectPath = skin, CollectorGUID = skinGuid, PackRuleName = nameof(PackSeparately)
            });
            livePackage.Groups.Add(group);
            packages.Add(livePackage);
            try
            {
                var parameters = new LegacyBuildParameters
                {
                    BuildOutputRoot = Path.GetFullPath(output),
                    BundledFileRoot = export,
                    BundledCopyOption = EBundledCopyOption.OnlyCopyAll,
                    BuildPipeline = EBuildPipeline.LegacyBuildPipeline.ToString(),
                    BuildBundleType = (int)EBundleType.AssetBundle,
                    BuildTarget = BuildTarget.StandaloneWindows64,
                    PackageName = Package,
                    PackageVersion = version,
                    FileNameStyle = EFileNameStyle.HashName,
                    VerifyBuildingResult = true,
                    CompressOption = ECompressOption.LZ4
                };
                var result = new LegacyBuildPipeline().Run(parameters, true);
                if (!result.Success)
                    throw new InvalidOperationException(result.ErrorInfo);
                Debug.Log($"Duel hot-update bundle output: {Path.Combine(export, Package)}");
            }
            finally
            {
                packages.Remove(livePackage);
            }
        }

        public static void PrepareClient()
        {
            string publicKey = File.ReadAllText(Required("DEMONS_UPDATE_PUBLIC_KEY"));
            var trust = JsonUtility.FromJson<ClientConfiguration>(publicKey);
            if (trust == null || Convert.FromBase64String(trust.modulus).Length < 256 ||
                Convert.FromBase64String(trust.exponent).Length == 0)
                throw new InvalidOperationException("Invalid release signing public key.");
            trust.endpoint = Required("DEMONS_UPDATE_ENDPOINT");
            File.WriteAllText(Config, JsonUtility.ToJson(trust));
            AssetDatabase.ImportAsset(Config, ImportAssetOptions.ForceSynchronousImport);
        }

        [Serializable]
        private sealed class ClientConfiguration
        {
            public string endpoint, modulus, exponent;
        }

        private static string Required(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"Missing {name}.") : value;
        }
    }
}
