using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    public sealed partial class DuelToolsWindow
    {
        private static readonly Color WarpColor = new(.67f, .46f, .24f);
        private static readonly Color YawWarpColor = new(.31f, .68f, .61f);
        private bool showMotionWarp, showWarpPreview = true;
        private float warpPreviewDistance = 2.1f, warpPreviewAngle;
        private int animationPickerId, animationPickerIndex;
        private DuelActionAsset animationPickerAction;

        private void DrawMotionWarp(SerializedObject actionData)
        {
            showMotionWarp = EditorGUILayout.Foldout(showMotionWarp, "Motion Warping · 出拳前吸附", true);
            if (!showMotionWarp)
                return;

            using var panel = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            SerializedProperty warp = actionData.FindProperty("MotionWarp");
            SerializedProperty enabled = warp.FindPropertyRelative("Enabled");
            SerializedProperty yawEnabled = warp.FindPropertyRelative("YawEnabled");
            if (action.CanMotionWarp)
            {
                Field(warp, "Enabled", "位移吸附");
                using var positionDisabled = new EditorGUI.DisabledScope(!enabled.boolValue);
                DrawWarpWindow(warp, "StartFrame", "EndFrame", "位移帧范围");
                Field(warp, "TargetDistance", "目标间距（米）");
                Field(warp, "MaxCorrection", "额外位移上限（米）");
                DrawWarpCurve(warp.FindPropertyRelative("Curve"), "位移进度曲线", WarpColor);
            }

            if (action.CustomTurnWindow)
            {
                Vector2Int turn = action.TurnWindow;
                EditorGUILayout.LabelField("共用转向窗口", $"第 {turn.x}–{turn.y} 帧 · 在时间轴调整");
            }
            else
                DrawWarpWindow(warp, "YawStartFrame", "YawEndFrame", "共用转向窗口");

            Field(warp, "YawEnabled", "目标朝向辅助");
            using (new EditorGUI.DisabledScope(!yawEnabled.boolValue))
            {
                Field(warp, "MaxYawCorrection", "最大额外转角（°）");
                DrawWarpCurve(warp.FindPropertyRelative("YawCurve"), "转向进度曲线", YawWarpColor);
            }

            using var disabled = new EditorGUI.DisabledScope(!yawEnabled.boolValue && (!action.CanMotionWarp || !enabled.boolValue));
            Field(warp, "AcquireDistance", "目标检测距离（米）");
            Field(warp, "FacingAngle", "允许的正面偏角");
            showWarpPreview = EditorGUILayout.ToggleLeft("预览目标", showWarpPreview);
            if (showWarpPreview)
            {
                warpPreviewDistance = EditorGUILayout.Slider("预览目标距离", warpPreviewDistance, .7f, 4f);
                warpPreviewAngle = EditorGUILayout.Slider("预览目标方向", warpPreviewAngle, -85f, 85f);
            }
        }

        private void DrawWarpWindow(SerializedProperty warp, string startName, string endName, string label)
        {
            SerializedProperty start = warp.FindPropertyRelative(startName);
            SerializedProperty end = warp.FindPropertyRelative(endName);
            int limit = Mathf.Min(action.HitStart, action.Length);
            float first = Mathf.Clamp(start.intValue, 0, limit - 1);
            float last = Mathf.Clamp(end.intValue == 0 ? limit : end.intValue, first + 1, limit);
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(label);
                first = EditorGUILayout.IntField((int)first, GUILayout.Width(46f));
                EditorGUILayout.MinMaxSlider(ref first, ref last, 0f, limit);
                last = EditorGUILayout.IntField((int)last, GUILayout.Width(46f));
            }
            if (EditorGUI.EndChangeCheck())
            {
                start.intValue = Mathf.Clamp(Mathf.RoundToInt(first), 0, limit - 1);
                end.intValue = Mathf.Clamp(Mathf.RoundToInt(last), start.intValue + 1, limit);
            }
        }

        private static void DrawWarpCurve(SerializedProperty curve, string label, Color color)
        {
            EditorGUILayout.LabelField(label);
            Rect graph = GUILayoutUtility.GetRect(1f, 66f, GUILayout.ExpandWidth(true));
            EditorGUI.BeginProperty(graph, GUIContent.none, curve);
            EditorGUI.BeginChangeCheck();
            AnimationCurve edited = EditorGUI.CurveField(graph, curve.animationCurveValue, color, new Rect(0f, 0f, 1f, 1f));
            if (EditorGUI.EndChangeCheck())
                curve.animationCurveValue = edited;
            EditorGUI.EndProperty();
        }

        private void DrawWarpTrack(Rect row, int length, bool yaw)
        {
            var warp = action.MotionWarp;
            if (warp == null || !(yaw ? warp.CanWarpYaw : warp.Enabled))
            {
                GUI.Label(row, "未启用", EditorStyles.centeredGreyMiniLabel);
                return;
            }
            Vector2Int range = yaw ? warp.YawWindow(action) : warp.Window(action);
            Segment(row, range.x, range.y, length, yaw ? YawWarpColor : WarpColor, $"{range.x}–{range.y}f");
        }

        private Vector3? PreviewWarpTarget() => showWarpPreview && action.CanYawWarp &&
            action.MotionWarp is { } warp && (warp.CanWarpYaw || action.CanMotionWarp && warp.Enabled)
            ? Quaternion.Euler(0f, warpPreviewAngle, 0f) * Vector3.forward * warpPreviewDistance : null;

        private (Vector3 offset, float yaw) PreviewWarpPose(Vector3 target)
        {
            DuelMotionWarp warp = action.MotionWarp;
            Vector2Int range = warp.Window(action);
            Vector2Int yawRange = warp.YawWindow(action);
            bool warpPosition = action.CanMotionWarp && warp.Enabled;
            float start = warpPosition ? warp.CanWarpYaw ? Mathf.Min(range.x, yawRange.x) : range.x : yawRange.x;
            float end = Mathf.Min(actionFrame, Mathf.Max(warpPosition ? range.y : 0, warp.CanWarpYaw ? yawRange.y : 0));
            float authoredYaw = RootYawAt(start);
            if (end <= start)
                return (Vector3.zero, RootYawAt(actionFrame));

            Vector3 raw = RootPositionAt(start);
            Vector3 position = raw;
            float yaw = 0f;
            float budget = warp.MaxCorrection;
            float yawBudget = warp.YawBudget;
            float frameStep = Mathf.Max(.1f, action.Rate * Time.fixedDeltaTime);
            const float contactDistance = .69f;
            for (float frame = start; frame < end;)
            {
                float next = Mathf.Min(end, frame + frameStep);
                Vector3 nextPosition = RootPositionAt(next);
                float nextYaw = RootYawAt(next);
                Vector3 facing = Quaternion.AngleAxis(authoredYaw + yaw, Vector3.up) * Vector3.forward;
                yaw += warp.YawCorrection(action, frame, next, position, facing, target,
                    contactDistance, Mathf.DeltaAngle(authoredYaw, nextYaw), ref yawBudget);
                Vector3 displacement = Quaternion.AngleAxis(yaw, Vector3.up) * (nextPosition - raw);
                facing = Quaternion.AngleAxis(authoredYaw + yaw, Vector3.up) * Vector3.forward;
                if (warpPosition)
                    displacement += warp.Correction(range, frame, next, position, facing,
                        target, contactDistance, displacement, ref budget);
                position += displacement;
                raw = nextPosition;
                authoredYaw = nextYaw;
                frame = next;
            }
            Vector3 tail = RootPositionAt(actionFrame) - raw;
            return (position - raw + Quaternion.AngleAxis(yaw, Vector3.up) * tail - tail, RootYawAt(actionFrame) + yaw);
        }

        private float RootYawAt(float frame)
        {
            if (!action.ApplyRootYaw)
                return 0f;
            float yaw = 0f;
            for (int i = 0; i < action.Motions.Count; i++)
            {
                ActionMotion motion = action.Motions[i];
                if (motion.Clip != null && motion.Frame < frame && action.MotionAt(motion.Frame) == i)
                    yaw += preview.RootYawDelta(motion.Clip, motion.ClipTime(0f),
                        ActionClipTime(action, i, Mathf.Min(frame, action.MotionEnd(i))));
            }
            return yaw;
        }

        private Vector3 RootPositionAt(float frame)
        {
            int index = action.MotionAt(frame);
            if (index < 0)
                return Vector3.zero;
            ActionMotion motion = action.Motions[index];
            return ActionRootOffset(action, index) + preview.RootDelta(motion.Clip,
                motion.ClipTime(0f), ActionClipTime(action, index, frame), action);
        }

        private void OpenAnimationPicker(SerializedProperty clip, int index)
        {
            animationPickerId = GUIUtility.GetControlID(FocusType.Passive);
            animationPickerAction = action;
            animationPickerIndex = index;
            EditorGUIUtility.ShowObjectPicker<AnimationClip>(clip.objectReferenceValue, false, "", animationPickerId);
        }

        private void CompleteAnimationPicker()
        {
            Event pointer = Event.current;
            if (pointer.type != EventType.ExecuteCommand || pointer.commandName != "ObjectSelectorClosed" ||
                animationPickerAction == null || EditorGUIUtility.GetObjectPickerControlID() != animationPickerId)
                return;

            if (EditorGUIUtility.GetObjectPickerObject() is AnimationClip clip &&
                animationPickerIndex < animationPickerAction.Motions.Count)
            {
                Undo.RecordObject(animationPickerAction, "选择动作动画片段");
                animationPickerAction.Motions[animationPickerIndex].Clip = clip;
                EditorUtility.SetDirty(animationPickerAction);
                AssetDatabase.SaveAssetIfDirty(animationPickerAction);
            }
            animationPickerAction = null;
            pointer.Use();
        }
    }
}
