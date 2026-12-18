using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private bool cameraSettingsOpen;
        private CursorLockMode cameraSettingsCursor;
        private GUIStyle cameraSettingsTitle, cameraSettingsHint;

        private void ToggleCameraSettings()
        {
            if (cameraSettingsOpen)
            {
                CloseCameraSettings();
                return;
            }

            if (!DuelUi.Visible("combat.camera"))
                return;
            cameraSettingsOpen = true;
            cameraSettingsCursor = Cursor.lockState;
            Cursor.lockState = CursorLockMode.None;
            bufferedAction = DuelAction.None;
            bufferTime = 0f;
        }

        private void CloseCameraSettings()
        {
            if (!cameraSettingsOpen)
                return;
            cameraSettingsOpen = false;
            Cursor.lockState = cameraSettingsCursor;
            rig?.SaveFovSettings();
        }

        private void DrawCameraSettings()
        {
            cameraSettingsTitle ??= new GUIStyle(title) { fontSize = Mathf.RoundToInt(18 * DuelHotUpdate.Ui.FontScale) };
            cameraSettingsHint ??= new GUIStyle(label) { fontSize = Mathf.RoundToInt(12 * DuelHotUpdate.Ui.FontScale), wordWrap = true };
            float width = Mathf.Min(340f, Screen.width - 32f);
            const float height = 282f;
            float afterCombatHud = comboTraining ? (showDetails ? 180f : 148f) : (showDetails ? 250f : 128f);
            float top = Mathf.Min(afterCombatHud, Mathf.Max(8f, Screen.height - height - 80f));
            var rect = new Rect(16f, top, width, height);
            using var layout = new DuelUi.Layout("combat.camera", rect);
            Fill(rect, DuelUi.Color("camera.panel", new Color(.055f, .083f, .11f, .96f)));
            GUILayout.BeginArea(new Rect(rect.x + 10f, rect.y + 8f, rect.width - 20f, rect.height - 16f));
            GUILayout.Label(DuelUi.Text("camera.title", "Camera · Vertical FOV"), cameraSettingsTitle);
            string mode = rig.Locked ? DuelUi.Text("camera.locked", "Locked") : rig.LockRequested ? DuelUi.Text("camera.lock_held", "Sprinting (lock held)") :
                player.Sprinting ? DuelUi.Text("camera.sprinting", "Sprinting") : DuelUi.Text("camera.free", "Free");
            GUILayout.Label(DuelUi.Format("camera.test", "{0}   {1:0.0}°   |   WASD + Shift to test", mode, rig.OutputFov), cameraSettingsHint);
            GUILayout.Space(7f);
            DuelCameraRig.FovSettings settings = rig.Settings;
            var edited = new DuelCameraRig.FovSettings
            {
                Free = CameraSlider(DuelUi.Text("camera.walk", "Walk / Run"), settings.Free, 25f, 85f, 1f, "0°"),
                Sprint = CameraSlider(DuelUi.Text("camera.sprint", "Sprint"), settings.Sprint, 25f, 85f, 1f, "0°"),
                Locked = CameraSlider(DuelUi.Text("camera.locked", "Locked"), settings.Locked, 25f, 85f, 1f, "0°"),
                Response = CameraSlider(DuelUi.Text("camera.response", "FOV response"), settings.Response, .5f, 18f, 10f, "0.0"),
                ModeBlend = CameraSlider(DuelUi.Text("camera.blend", "Mode blend"), settings.ModeBlend, 0f, 1.5f, 20f, "0.00 s"),
                Impact = CameraSlider(DuelUi.Text("camera.impact", "打击镜头"), settings.Impact, 0f, 1f, 10f, "0%")
            };
            if (!edited.Equals(settings))
                rig.SetFovSettings(edited);
            GUILayout.Space(7f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(DuelUi.Text("camera.defaults", "Restore defaults")))
                rig.RestoreFovDefaults();
            if (GUILayout.Button(DuelUi.Text("camera.done", "Done")))
                CloseCameraSettings();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private float CameraSlider(string text, float value, float min, float max, float steps, string format)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(22f));
            GUILayout.Label(text, label, GUILayout.Width(101f));
            float changed = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true));
            changed = changed == value ? value : Mathf.Round(changed * steps) / steps;
            GUILayout.Label(changed.ToString(format), label, GUILayout.Width(49f));
            GUILayout.EndHorizontal();
            return changed;
        }
    }
}
