using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed class DuelUiProfile
    {
        [Serializable] private sealed class Payload { public int uiSchema; public Settings ui; }

        [Serializable]
        private sealed class Settings
        {
            public float fontScale;
            public TextEntry[] texts;
            public TextEntry[] colors;
            public PanelEntry[] panels;
        }

        [Serializable] private sealed class TextEntry { public string key, value; }

        [Serializable]
        internal sealed class PanelEntry
        {
            public string key;
            public float offsetX, offsetY, width, height;
            public bool hidden;
        }

        internal static readonly DuelUiProfile Default = new();
        private readonly Dictionary<string, string> texts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Color> colors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PanelEntry> panels = new(StringComparer.Ordinal);
        internal float FontScale { get; private set; } = 1f;

        internal string Text(string key, string fallback) => texts.TryGetValue(key, out string text) ? text : fallback;
        internal Color Color(string key, Color fallback) => colors.TryGetValue(key, out Color color) ? color : fallback;
        internal PanelEntry Panel(string key) => panels.TryGetValue(key, out var panel) ? panel : null;

        internal static DuelUiProfile Load(string json)
        {
            var payload = json == null ? null : JsonUtility.FromJson<Payload>(json);
            if (payload == null || payload.uiSchema == 0)
                return Default;
            if (payload.uiSchema != 1 || payload.ui == null)
                throw new InvalidDataException("Invalid duel UI schema.");
            var settings = payload.ui;
            if (settings.fontScale != 0 && !(settings.fontScale >= .8f && settings.fontScale <= 1.3f))
                throw new InvalidDataException("Invalid duel UI font scale.");
            var profile = new DuelUiProfile
            {
                FontScale = settings.fontScale == 0 ? 1f : settings.fontScale
            };
            foreach (var text in settings.texts ?? Array.Empty<TextEntry>())
            {
                if (text == null || !ValidKey(text.key) || text.value == null || text.value.Length > 160 ||
                    text.value.IndexOfAny(new[] { '\r', '\n' }) >= 0 || !profile.texts.TryAdd(text.key, text.value))
                    throw new InvalidDataException("Invalid duel UI text entry.");
            }
            foreach (var entry in settings.colors ?? Array.Empty<TextEntry>())
            {
                if (entry == null || !ValidKey(entry.key) || entry.value == null ||
                    (entry.value.Length != 7 && entry.value.Length != 9) || entry.value[0] != '#' ||
                    !ColorUtility.TryParseHtmlString(entry.value, out Color color) || !profile.colors.TryAdd(entry.key, color))
                    throw new InvalidDataException("Invalid duel UI color.");
            }
            foreach (var panel in settings.panels ?? Array.Empty<PanelEntry>())
            {
                if (panel == null || !ValidKey(panel.key) || !(Mathf.Abs(panel.offsetX) <= 1000f) ||
                    !(Mathf.Abs(panel.offsetY) <= 1000f) || !(panel.width >= 0 && panel.width <= 1920f) ||
                    !(panel.height >= 0 && panel.height <= 1080f) || !profile.panels.TryAdd(panel.key, panel))
                    throw new InvalidDataException("Invalid duel UI panel.");
            }
            return profile;
        }

        private static bool ValidKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 48)
                return false;
            foreach (char c in key)
                if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_'))
                    return false;
            return true;
        }
    }

    internal static class DuelUi
    {
        internal static string Text(string key, string fallback) => DuelHotUpdate.Ui.Text(key, fallback);
        internal static Color Color(string key, Color fallback) => DuelHotUpdate.Ui.Color(key, fallback);
        internal static bool Visible(string key) => DuelHotUpdate.Ui.Panel(key)?.hidden != true;

        internal static string Format(string key, string fallback, params object[] values)
        {
            string template = Text(key, fallback);
            try
            {
                return string.Format(CultureInfo.CurrentCulture, template, values);
            }
            catch (FormatException)
            {
                return string.Format(CultureInfo.CurrentCulture, fallback, values);
            }
        }

        internal readonly struct Layout : IDisposable
        {
            private readonly Matrix4x4 previous;

            internal Layout(string key, Rect original, float viewportWidth = 0f, float viewportHeight = 0f)
            {
                previous = GUI.matrix;
                var panel = DuelHotUpdate.Ui.Panel(key);
                if (panel == null || original.width < 1f || original.height < 1f)
                    return;
                viewportWidth = viewportWidth > 0f ? viewportWidth : Screen.width;
                viewportHeight = viewportHeight > 0f ? viewportHeight : Screen.height;
                float width = Mathf.Clamp(panel.width > 0 ? panel.width : original.width, original.width * .65f, viewportWidth);
                float height = Mathf.Clamp(panel.height > 0 ? panel.height : original.height, original.height * .65f, viewportHeight);
                var center = original.center + new Vector2(panel.offsetX, panel.offsetY);
                float x = Mathf.Clamp(center.x - width / 2, 0, viewportWidth - width);
                float y = Mathf.Clamp(center.y - height / 2, 0, viewportHeight - height);
                GUI.matrix = previous * Matrix4x4.TRS(new Vector3(x, y, 0), Quaternion.identity,
                    new Vector3(width / original.width, height / original.height, 1f)) *
                    Matrix4x4.Translate(new Vector3(-original.x, -original.y, 0));
            }

            public void Dispose() => GUI.matrix = previous;
        }
    }
}
