using System;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed class DuelSoundImport : AssetPostprocessor
    {
        private void OnPreprocessAudio()
        {
            if (!assetPath.StartsWith("Assets/DemonsWithin/Resources/DuelSound/",StringComparison.Ordinal)) return;
            var importer = (AudioImporter)assetImporter;
            var settings = importer.defaultSampleSettings;
            bool stem = assetPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);
            settings.loadType = stem ? AudioClipLoadType.CompressedInMemory : AudioClipLoadType.DecompressOnLoad;
            settings.compressionFormat = stem ? AudioCompressionFormat.Vorbis : AudioCompressionFormat.PCM;
            settings.quality = .74f;
            settings.preloadAudioData = true;
            settings.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate;
            importer.defaultSampleSettings = settings;
            importer.loadInBackground = false;
        }
    }
}
