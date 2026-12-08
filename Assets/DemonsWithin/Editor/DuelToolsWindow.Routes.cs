using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    public sealed partial class DuelToolsWindow
    {
        [SerializeField] private int routeStyle;

        private void DrawRoutes()
        {
            if (!InPlayerStyles)
                SetPreviewRole(PreviewRole.Player);
            if (!InPlayerStyles)
            {
                EditorGUILayout.HelpBox("玩家配置缺少流式连招。", MessageType.Info);
                return;
            }

            var styles = roleLoadout.Styles;
            routeStyle = Mathf.Clamp(routeStyle, 0, styles.Length - 1);
            string[] labels = System.Array.ConvertAll(styles, style => style?.Name ?? "未配置");
            for (int i = 0; i < labels.Length; i++)
                labels[i] = $"{i + 1}   {labels[i]}";
            int chosen = GUILayout.Toolbar(routeStyle, labels);
            if (chosen != routeStyle)
                scroll = Vector2.zero;
            routeStyle = chosen;
            DuelStyle selected = styles[routeStyle];
            if (selected == null)
                return;

            EditorGUILayout.LabelField("数字键选择流式，C 循环切换。按住 Z 加左键选支线，需要时加 A 或 D。悬空期间沿用起跳时的流式。",
                EditorStyles.wordWrappedLabel);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("地面连段", EditorStyles.boldLabel);
            DrawRoute(selected.Ground, false);
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("升空与空中连段", EditorStyles.boldLabel);
            DrawRoute(selected.Launch, true);
            DrawRouteAction("RMB  ·  空中下砸起手 / 下落", roleLoadout.Air?.Dive);
            DrawRouteAction("下砸触地  ·  落地攻击", roleLoadout.Air?.DiveLanding);
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("独立地面起手", EditorStyles.boldLabel);
            DrawRouteAction("E", roleLoadout.Find(DuelAction.Delayed));
            DrawRouteAction("T", roleLoadout.Find(DuelAction.Thrust));
            if (roleLoadout.Find(DuelAction.BlinkStrike) is DuelActionAsset blink)
            {
                DrawRouteAction("G  ·  闪现拳", blink);
                Vector2Int timing = blink.RecoveryCancelWindow;
                DuelActionAsset opener = selected.Ground;
                int index = opener != null ? opener.MotionAt(0) : -1;
                if (index >= 0)
                    DrawFade($"LMB 接当前流式  ·  {timing.x}–{timing.y - 1}F", ClipAt(blink, timing.x),
                        opener.Motions[index].Clip, opener.Motions[index].Fade, blink, timing.x, opener);
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawRoute(DuelActionAsset opener, bool aerial)
        {
            var visited = new HashSet<DuelActionAsset>();
            ComboLink incoming = null;
            DuelActionAsset stage = opener;
            while (stage != null && visited.Add(stage))
            {
                string key = aerial && incoming == null ? "V" : "LMB";
                var continuation = RoutesTo(stage, DuelAction.Quick);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    string blink = !aerial && incoming == null && roleLoadout.Find(DuelAction.BlinkStrike)?.Blink != null
                        ? "  ·  闪身起手" : "";
                    DrawRouteAction($"{key}  ·  第 {visited.Count} 段{blink}", stage);
                    if (incoming != null && !aerial)
                        DrawRouteLink(incoming, $"{key} 接续");
                    if (aerial && roleLoadout.Air?.FallLoop is AnimationClip hover)
                    {
                        DrawFade("收招 → 悬停", ClipAt(stage, stage.Length), hover, profile.AirRecoveryFade,
                            source: stage, exitFrame: stage.Length);
                        EditorGUILayout.LabelField("播完后悬停 0.5s");
                        foreach (ComboLink link in continuation)
                        {
                            int index = link.To.MotionAt(0);
                            if (link.To.Space == ActionSpace.Air && index >= 0)
                                DrawFade("悬停 LMB → " + NameOf(link.To.Motions[index].Clip), hover,
                                    link.To.Motions[index].Clip, link.To.Motions[index].Fade, destination: link.To);
                        }
                    }

                    if (!aerial)
                        foreach (ComboLink launch in RoutesTo(stage, DuelAction.AirOpener))
                            DrawRouteLink(launch, "V 派生 → " + NameOf(ClipAt(launch.To, 0)));

                    incoming = continuation.Find(link => aerial == (link.To.Space == ActionSpace.Air));
                    foreach (ComboLink branch in continuation)
                        if (branch != incoming && !aerial)
                            DrawRouteLink(branch, "LMB 分支 → " + NameOf(ClipAt(branch.To, 0)));

                    foreach (ComboLink branch in roleLoadout.StyleChains.Links)
                        if (branch.IsValid && branch.From == stage && DuelCombo.IsBranchInput(branch.Input))
                            DrawBranch(branch, aerial, new HashSet<DuelActionAsset>(visited));
                }
                stage = incoming?.To;
            }
        }

        private List<ComboLink> RoutesTo(DuelActionAsset stage, DuelAction input) =>
            roleLoadout.StyleChains.Links.FindAll(link => link.IsValid && link.From == stage && link.Input == input);

        private void DrawBranch(ComboLink link, bool aerial, HashSet<DuelActionAsset> path)
        {
            if (!path.Add(link.To))
                return;

            using (new EditorGUI.IndentLevelScope())
            {
                string key = DuelCombo.InputLabel(link.Input);
                DrawRouteAction(key, link.To);
                if (aerial && roleLoadout.Air?.FallLoop is AnimationClip hover)
                {
                    int motion = link.To.MotionAt(0);
                    if (motion >= 0)
                    {
                        DrawFade($"悬停 0.5s · {key}", hover, link.To.Motions[motion].Clip,
                            link.To.Motions[motion].Fade, destination: link.To);
                    }
                }
                else if (!aerial)
                    DrawRouteLink(link, key);

                if (!link.EndsAirBranch)
                    foreach (ComboLink next in roleLoadout.StyleChains.Links)
                        if (next.IsValid && next.From == link.To && aerial == (next.To.Space == ActionSpace.Air) &&
                            (next.Input == DuelAction.Quick || DuelCombo.IsBranchInput(next.Input)))
                            DrawBranch(next, aerial, path);
            }
            path.Remove(link.To);
        }

        private void DrawRouteAction(string label, DuelActionAsset move)
        {
            if (move == null)
                return;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
                if (GUILayout.Button("动作时间轴", GUILayout.Width(94)))
                {
                    SetAction(move);
                    ChangeTab(2);
                }
            }
            foreach (ActionMotion motion in move.Motions)
                EditorGUILayout.SelectableLabel($"{motion.Frame,3}F    {NameOf(motion.Clip)}", GUILayout.Height(18));
        }

        private void DrawRouteLink(ComboLink link, string label)
        {
            string timing = $"接续 {link.OpenFrame}–{link.CloseFrame - 1}F";
            if (link.RequiredResult != ComboCondition.Any)
                timing += $" · {ConditionName(link.RequiredResult)}";
            int index = link.To.MotionAt(0);
            if (index >= 0)
                DrawFade($"{label}  ·  {timing}", ClipAt(link.From, link.OpenFrame),
                    link.To.Motions[index].Clip, link.To.Motions[index].Fade, link.From, link.OpenFrame, link.To);
        }

        private static AnimationClip ClipAt(DuelActionAsset move, int frame)
        {
            int index = move.MotionAt(frame);
            return index >= 0 ? move.Motions[index].Clip : null;
        }

        private void DrawFade(string label, AnimationClip from, AnimationClip to, float fallback,
            DuelActionAsset source = null, int exitFrame = 0, DuelActionAsset destination = null)
        {
            if (from == null || to == null || profile == null)
                return;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent(label, $"{from.name} → {to.name}"));
                float current = profile.FadeBetween(from, to, fallback);
                float seconds = EditorGUILayout.DelayedFloatField(current, GUILayout.Width(55));
                GUILayout.Label("秒", GUILayout.Width(21));
                bool previewPair = GUILayout.Button("预览过渡", GUILayout.Width(80));
                if (previewPair || !Mathf.Approximately(seconds, current))
                {
                    transitionFrom = from;
                    transitionTo = to;
                    transitionFallback = fallback;
                }
                if (!Mathf.Approximately(seconds, current))
                {
                    changedBlend = false;
                    SaveTransitionLength(seconds);
                    AssetDatabase.SaveAssetIfDirty(profile);
                    changedBlend = false;
                }
                if (previewPair)
                {
                    routeSource = source;
                    routeExitFrame = exitFrame;
                    routeDestination = destination;
                    ChangeTab(1);
                    blendTime = Mathf.Max(0f, TransitionCross - .12f);
                }
            }
        }
    }
}
