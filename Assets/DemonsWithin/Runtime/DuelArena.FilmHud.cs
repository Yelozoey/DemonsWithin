using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private GUIStyle filmText, filmMuted, filmButton, filmTitle;
        private bool draggingFilm;

        private void DrawPlayback()
        {
            if (comparison != null) return;
            filmText ??= DuelInterface.Text(14, DuelInterface.Ivory, TextAnchor.MiddleLeft, true);
            filmMuted ??= DuelInterface.Text(12, DuelInterface.Muted, TextAnchor.MiddleCenter);
            filmButton ??= DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            filmTitle ??= DuelInterface.Text(16, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            var saved = GUI.matrix;
            float scale = Mathf.Min(Screen.width / 960f, Screen.height / 540f);
            GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - 960 * scale)/2, (Screen.height - 540 * scale)/2),
                Quaternion.identity, Vector3.one * scale);
            try
            {
                if (film == null)
                {
                    DuelInterface.Panel(new Rect(272,200,416,132),DuelInterface.Coral);
                    GUI.Label(new Rect(276,219,408,32),filmError,filmTitle);
                    if (FilmButton(401,268,158,"返回主菜单")) DuelNavigation.OpenMenu();
                    return;
                }
                if (cleanView)
                {
                    if (Event.current.mousePosition.y > 480 && FilmButton(812,492,124,"显示界面   H"))
                        cleanView = false;
                    return;
                }
                DrawFilmDisplay();
            }
            finally { GUI.matrix = saved; }
        }

        private bool FilmButton(float x,float y,float w,string text,bool accent = false)
        {
            var r = new Rect(x,y,w,32);
            bool hot = r.Contains(Event.current.mousePosition);
            var color = accent ? new Color(.1f,.46f,.51f,1f) : new Color(.15f,.18f,.25f,.98f);
            DuelInterface.Rect(r,hot ? Color.Lerp(color,DuelInterface.Cyan,.27f) : color);
            if (accent) DuelInterface.Rect(new Rect(x,y+30,w,2),DuelInterface.Cyan);
            return GUI.Button(r,text,filmButton);
        }

        private void DrawFilmDisplay()
        {
            var f = film.frames[currentFrame];
            bool bots = film.info.bots;
            string left = bots ? "左方" : "玩家", right = bots ? "右方" : "心魔";
            DrawLife(26,left,f.hpLeft,film.maxLeft,f.stateLeft,DuelInterface.Cyan);
            DrawLife(674,right,f.hpRight,film.maxRight,f.stateRight,DuelInterface.Coral);
            DuelInterface.Panel(new Rect(306,20,348,54),DuelInterface.Cyan);
            string read = (DuelBehavior)f.node switch
            {
                DuelBehavior.ReadThreat => "应对来招",
                DuelBehavior.Approach => "拉近距离",
                DuelBehavior.RecoverSpacing => "调整距离",
                DuelBehavior.Strike => "抓住出手机会",
                DuelBehavior.FinishCommitted => f.stateRight is FighterPhase.Stagger or FighterPhase.Broken
                    ? "暂时无法行动" : "完成当前动作",
                _ => "观察局势"
            };
            string plan = Tactic(f.intent);
            bool model = f.tactic is OpponentTactic.ModelImitation or OpponentTactic.ModelMemory or
                OpponentTactic.ModelCounter or OpponentTactic.ModelBait or OpponentTactic.ModelRush;
            GUI.Label(new Rect(314,24,332,22),model ? "模型战术 · " + right : right+"的判断",filmMuted);
            string explanation = f.tactic == OpponentTactic.Continuation ? $"模仿你的连招 · 第 {f.exampleNumber} 段" :
                f.learnedFrom > 0 ? ImitationText(f.imitation, f.exampleNumber) :
                SlideExplanation(f.slide) ?? GroundChoiceText(f.tactic) ?? (f.tactic switch
            {
                OpponentTactic.Remembered or OpponentTactic.ModelMemory => MemoryText(f.imitation, f.exampleNumber),
                OpponentTactic.ModelCounter => "抓住收招时机 · 反击",
                OpponentTactic.ModelRush => "你常在打空后抢攻 · 心魔准备接第二拳",
                OpponentTactic.ModelBait => "后撤一步 · 诱你出招",
                OpponentTactic.DelayAgainstEarlyParry => "经常提前弹反 · 延迟出招",
                OpponentTactic.ThrustAgainstRetreat => "经常后撤 · 突刺追击",
                OpponentTactic.BlinkAgainstRetreat => "对手正在拉开距离 · 瞬移追击",
                OpponentTactic.LlmPlan => "模型战术 · " + (plan ?? "出招"),
                _ => plan == null || read == plan ? read : read+"   ·   "+plan
            });
            GUI.Label(new Rect(314,43,332,26), explanation,filmTitle);

            if (latestMark >= 0)
            {
                var strike = film.frames[highlights[latestMark]];
                if (playhead - strike.time < 1.15f)
                {
                    bool fromLeft = strike.hitLeft != StrikeResult.None;
                    string result = fromLeft ? ExchangeText(left, right, strike.hitLeft) : "";
                    if (strike.hitRight != StrikeResult.None)
                        result += (fromLeft ? "    /    " : "") + ExchangeText(right, left, strike.hitRight);
                    DuelInterface.Panel(new Rect(339,88,282,32),fromLeft ? DuelInterface.Cyan : DuelInterface.Coral);
                    GUI.Label(new Rect(340,88,280,32),result,filmButton);
                }
            }
            if (playhead >= film.info.duration)
            {
                DuelInterface.Panel(new Rect(358,224,244,56),DuelInterface.Cyan);
                GUI.Label(new Rect(360,225,240,54),"回放结束   ·   "+film.info.Result,filmTitle);
            }

            DuelInterface.Panel(new Rect(24,406,912,118),DuelInterface.Cyan);
            GUI.Label(new Rect(42,411,210,24), (bots ? "AI 对练" : "血月对战")+"    /    对局回放",filmText);
            if (comparisons.Count > 0 && FilmButton(794,85,140,"同招对照   M",true))
            {
                StartComparison();
                return;
            }
            GUI.Label(new Rect(240,411,480,24),overhead
                ? "按住右键旋转   ·   滚轮缩放   ·   C 切换视角"
                : "拖动定位   ·   空格播放或暂停   ·   左右键逐帧",filmMuted);
            GUI.Label(new Rect(750,411,174,24),DuelFilm.Clock(playhead)+"   /   "+DuelFilm.Clock(film.info.duration),filmButton);
            DrawFilmTrack(new Rect(46,438,868,24));

            if (FilmButton(42,474,75,"上次交手")) JumpFilm(-1);
            if (FilmButton(122,474,80,playhead >= film.info.duration ? "重播" : playing ? "暂停" : "播放",true)) ToggleFilm();
            if (FilmButton(207,474,75,"下次交手")) JumpFilm(1);
            if (FilmButton(293,474,60,Speeds[speedIndex]+"×")) speedIndex = (speedIndex+1)%Speeds.Length;
            if (FilmButton(375,474,106,bots ? "观战视角" : "玩家视角",!overhead)) overhead = false;
            if (FilmButton(486,474,106,"上帝视角",overhead)) overhead = true;
            if (imitations.Count > 0 && FilmButton(600,474,92,returnToCopy >= 0 ? "返回模仿" :
                examples.ContainsKey(f.learnedFrom) ? "看你的原招" : "找模仿", true)) CompareImitation();
            if (FilmButton(700,474,105,"隐藏界面  H")) cleanView = true;
            if (FilmButton(810,474,105,"返回菜单")) DuelNavigation.OpenMenu();
        }

        private void DrawLife(float x,string name,int hp,int max,FighterPhase phase,Color accent)
        {
            DuelInterface.Panel(new Rect(x,20,260,54),accent);
            GUI.Label(new Rect(x+13,24,168,26),name+"    "+StateTitle(phase),filmText);
            GUI.Label(new Rect(x+164,24,90,26),hp+" / "+max,filmButton);
            DuelInterface.Rect(new Rect(x+14,54,232,6),DuelInterface.Border);
            DuelInterface.Rect(new Rect(x+14,54,232*Mathf.Clamp01(hp/(float)max),6),accent);
        }

        private void DrawFilmTrack(Rect rect)
        {
            float length = film.info.duration;
            float x = rect.x + rect.width * playhead / length;
            float y = rect.center.y;
            DuelInterface.Rect(new Rect(rect.x,y-2,rect.width,4),new Color(.32f,.36f,.44f));
            DuelInterface.Rect(new Rect(rect.x,y-2,x-rect.x,4),DuelInterface.Cyan);
            foreach (int mark in highlights)
            {
                var f = film.frames[mark];
                float px = rect.x + rect.width*f.time/length;
                if (f.hitLeft != StrikeResult.None) DuelInterface.Rect(new Rect(px-1.5f,y-10,3,7),DuelInterface.Cyan);
                if (f.hitRight != StrikeResult.None) DuelInterface.Rect(new Rect(px-1.5f,y+3,3,7),DuelInterface.Coral);
            }
            foreach (int mark in imitations)
            {
                float px = rect.x + rect.width * film.frames[mark].time / length;
                bool past = film.frames[mark].tactic is OpponentTactic.Remembered or OpponentTactic.ModelMemory;
                DuelInterface.Rect(new Rect(px-2,y-4,4,8),past ? new Color(.79f,.63f,1f) : new Color(1f,.78f,.27f));
            }
            DuelInterface.Rect(new Rect(x-4,y-10,8,20),DuelInterface.Ivory);
            var e = Event.current;
            int id = GUIUtility.GetControlID(82411,FocusType.Passive,rect);
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
                GUIUtility.hotControl = id;
            if (GUIUtility.hotControl != id || !HandleTrackPointer(rect, e.type, e.mousePosition)) return;
            if (!draggingFilm) GUIUtility.hotControl = 0;
            e.Use();
        }

        private bool HandleTrackPointer(Rect rect, EventType type, Vector2 position)
        {
            if (type == EventType.MouseDown && rect.Contains(position))
            {
                draggingFilm = true;
                playing = false;
            }
            if (!draggingFilm || type is not (EventType.MouseDown or EventType.MouseDrag or EventType.MouseUp))
                return false;
            SeekFilm(film.info.duration * Mathf.InverseLerp(rect.x,rect.xMax,position.x));
            if (type == EventType.MouseUp) draggingFilm = false;
            return true;
        }

        private static string ExchangeText(string attacker, string defender, StrikeResult result) =>
            (result is StrikeResult.Hit or StrikeResult.Miss ? attacker : defender) + "  " + StrikeLabel(result);

        private static string StateTitle(FighterPhase phase) => phase switch
        {
            FighterPhase.Guard => "格挡", FighterPhase.Windup => "蓄势",
            FighterPhase.Active => "出招", FighterPhase.Recovery => "收招",
            FighterPhase.Parry => "弹反", FighterPhase.Mikiri => "识破",
            FighterPhase.Dodge => "闪避", FighterPhase.Stagger => "受击",
            FighterPhase.Down => "倒地", FighterPhase.Landing => "落地",
            FighterPhase.Broken => "破防", _ => "准备"
        };

        internal static string Tactic(DuelTacticMove move) => move switch
        {
            DuelTacticMove.FastStrike => "快攻", DuelTacticMove.DelayedStrike => "延迟出招",
            DuelTacticMove.Thrust => "突刺", DuelTacticMove.GroundChain => "地面连招",
            DuelTacticMove.AirChain => "空中连招", DuelTacticMove.Guard => "格挡",
            DuelTacticMove.Dodge or DuelTacticMove.Avoid or DuelTacticMove.FightAvoid => "闪避",
            DuelTacticMove.Slide => "滑步", DuelTacticMove.Chase => "追击",
            DuelTacticMove.Circle => "绕侧", DuelTacticMove.Retreat => "后撤",
            DuelTacticMove.BlinkStrike => "瞬移突袭", _ => null
        };
    }
}
