using UnityEngine;
using UnityEngine.UI;
using Figure = DemonsWithin.DuelHudArt.Figure;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private sealed partial class MatchHud
        {
            internal readonly GameObject Root;
            private readonly DuelArena arena;
            private readonly Canvas layer;
            private readonly RectTransform canvas, top, panel, outcome, openingSeal, combo, strip, warning, flash;
            private readonly Font face, display, clockFace;
            private readonly DuelHudArt dial, field, mind, chainArt, tipArt, warningArt, report, seal, reflection;
            private readonly Meter left, right;
            private readonly Text clock, mode, status, range, heading, notice, prompt, exchange, calligraphy;
            private readonly Text totalHits, damage, chainLabel, result, sealWord, endTitle;
            private readonly Text opening, launch, imitation, model, summary, replayHint, best;
            private readonly Text[] rows = new Text[6];
            private readonly CanvasGroup liveTop, liveMind, reportFade, introFade, chainFade, stripFade, noticeFade, flashFade;
            private static readonly Color Dim = new(.80f,.81f,.867f);
            private static readonly Color White = DuelHudArt.Ivory;
            private static readonly Color Gold = DuelHudArt.Gold;
            private static readonly Color Rose = DuelHudArt.Rose;
            private static readonly Color Mint = DuelHudArt.Jade;
            private static readonly Vector2 Start = new(0,1);
            private static readonly Vector2 CenterTop = new(.5f,1);
            private static readonly Vector2 CenterBottom = new(.5f,0);
            private static readonly Vector2 Center = new(.5f,.5f);
            private static Font titleFont, digits;

            private static Font DisplayFont(Font fallback, bool numeric)
            {
#if !UNITY_WEBGL || UNITY_EDITOR
                Font cached = numeric ? digits : titleFont;
                if (cached != null) return cached;
                var preferred = numeric ? new[] { "Bahnschrift", "Segoe UI", "Arial" } :
                    new[] { "KaiTi", "楷体", "STKaiti", "Kaiti SC", "Noto Serif SC", "SimSun", "宋体" };
                var fonts = Font.GetOSInstalledFontNames();
                foreach (var name in preferred)
                {
                    if (System.Array.IndexOf(fonts,name)<0) continue;
                    Font font = Font.CreateDynamicFontFromOSFont(name,numeric ? 42 : 68);
                    if (font == null || !font.HasCharacter(numeric?'8':'心')) continue;
                    if(numeric) digits=font;
                    else titleFont=font;
                    return font;
                }
#endif
                return fallback;
            }

            private static RectTransform Group(RectTransform parent, string name, float x, float y, float w, float h,
                Vector2? anchor = null)
            {
                var t = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
                t.SetParent(parent,false);
                t.pivot = Start;
                t.anchorMin = t.anchorMax = anchor ?? Start;
                t.anchoredPosition = new Vector2(x,-y);
                t.sizeDelta = new Vector2(w,h);
                return t;
            }

            private static CanvasGroup FadeGroup(RectTransform t)
            {
                var group=t.gameObject.AddComponent<CanvasGroup>();
                group.blocksRaycasts = group.interactable = false;
                return group;
            }

            private static T Element<T>(RectTransform parent,string name,float x,float y,float w,float h) where T:Graphic
            {
                var t=Group(parent,name,x,y,w,h);
                t.gameObject.AddComponent<CanvasRenderer>();
                var g=t.gameObject.AddComponent<T>();
                g.raycastTarget=false;
                return g;
            }

            private static DuelHudArt Art(RectTransform root, Figure figure, float x,float y,float w,float h,Color accent)
            {
                var art=Element<DuelHudArt>(root,figure.ToString(),x,y,w,h);
                art.Design=figure;
                art.Accent=accent;
                return art;
            }

            private static DuelHudArt Wash(RectTransform root,Figure figure,float height)
            {
                var art=Art(root,figure,0,0,0,height,Rose);
                var t=art.rectTransform;
                t.anchorMax=Vector2.one;
                if (height==0) t.anchorMin=Vector2.zero;
                return art;
            }

            private Text Label(RectTransform root,float x,float y,float w,float h,int size,Color color,
                string value = "", TextAnchor align = TextAnchor.MiddleLeft, bool bold = false, Font font = null,
                bool shadow = false)
                => MakeText(root,x,y,w,h,size,color,value,align,bold,font??face,shadow);

            private static Text MakeText(RectTransform root,float x,float y,float w,float h,int size,Color color,
                string value, TextAnchor align, bool bold, Font font, bool shadow)
            {
                var text=Element<Text>(root,string.IsNullOrEmpty(value)?"Value":value,x,y,w,h);
                text.font=font;
                text.alignment=align;
                text.color=color;
                text.fontSize=Mathf.RoundToInt(size*DuelHotUpdate.Ui.FontScale);
                text.fontStyle=bold ? FontStyle.Bold : FontStyle.Normal;
                text.supportRichText=false;
                text.resizeTextForBestFit=true;
                text.resizeTextMaxSize=text.fontSize;
                text.resizeTextMinSize=Mathf.Min(16,text.fontSize);
                text.text=value;
                if(shadow)
                {
                    var shade=text.gameObject.AddComponent<Shadow>();
                    shade.effectColor=new Color(.025f,.016f,.04f,.86f);
                    shade.effectDistance = new Vector2(1.1f,-1.6f);
                }
                return text;
            }

            private sealed class Meter
            {
                private readonly DuelHudArt bar;
                private readonly Text amount, style, source;
                private readonly bool right;
                private int priorHealth=-1, priorStyle=-1;
                private float tailHold;
                internal int Index => Mathf.Max(0,priorStyle);
                internal Meter(MatchHud ui, bool other)
                {
                    right = other;
                    Color tone=other ? Rose : Mint;
                    var root=Group(ui.top,other?"Shadow":"Player",other?887:38,6,675,96);
                    bar=Art(root,Figure.Vitals,0,0,675,96,tone);
                    bar.Mirror=other;
                    var align=right?TextAnchor.MiddleRight:TextAnchor.MiddleLeft;
                    ui.Label(root,other?515:88,0,72,40,26,White,other?DemonHudName:PlayerHudName,align,true,ui.face,true);
                    style=ui.Label(root,other?396:162,2,117,38,19,Gold,"",align,true,null,true);
                    source=ui.Label(root,other?136:285,2,253,38,17,Gold,"",align,false,null,true);
                    amount=ui.Label(root,other?21:550,-1,104,42,29,White,"",
                        right?TextAnchor.MiddleLeft:TextAnchor.MiddleRight,true,ui.clockFace,true);
                }

                internal void Update(DuelFighter f, float dt, float time, bool reset, string cue)
                {
                    int index = System.Array.IndexOf(f.Loadout.Styles, f.AirStyle ?? f.ActiveAttackStyle ?? f.Style);
                    if (index<0) index=0;
                    float hp=Mathf.Clamp01(f.Health/(float)Mathf.Max(1,f.MaxHealth));
                    if (reset || priorHealth<0)
                    {
                        bar.Echo=hp;
                        bar.Pulse=tailHold=0;
                    }
                    else if (priorHealth>f.Health)
                    {
                        bar.Pulse=1;
                        bar.Echo=Mathf.Max(bar.Echo,bar.Fill);
                        tailHold=.15f;
                    }
                    if (priorStyle!=index || reset)
                    {
                        bar.Form=index;
                        string name=LocalStyle(f.Loadout.Styles[index].Name);
                        style.text=$"{index+1:00}   {name}";
                        style.color=DuelHudArt.Tone(index);
                        priorStyle=index;
                        if (!reset) bar.Pulse=1;
                    }
                    if(priorHealth!=f.Health || reset)
                    {
                        priorHealth=f.Health;
                        amount.text=f.Health.ToString();
                    }
                    source.text=cue??"";
                    source.color=right ? Rose : Mint;
                    bar.Pulse=Mathf.Max(0,bar.Pulse-dt*2.85f);
                    bar.Clock=time;
                    bar.Fill=hp;
                    bar.Pressure=Mathf.Clamp01(f.Posture/Mathf.Max(1,f.CurrentMaxPosture));
                    bar.Heat=hp<=.25f ? .68f+.25f*Mathf.Sin(time*5f) : 0;
                    tailHold-=dt;
                    if(tailHold<=0) bar.Echo=Mathf.Max(hp,Mathf.MoveTowards(bar.Echo,hp,dt*.46f));
                    amount.color=hp<=.25f ? Rose : White;
                    bar.SetVerticesDirty();
                }
            }

            internal MatchHud(DuelArena owner)
            {
                arena=owner;
                face=DuelInterface.HudFont() ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                display=DisplayFont(face,false);
                clockFace=DisplayFont(face,true);
                Root=new GameObject("Duel HUD",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler));
                canvas=Root.GetComponent<RectTransform>();
                canvas.SetParent(owner.transform,false);
                layer=Root.GetComponent<Canvas>();
                // Keep the glyph atlas and fine gold lines out of the arena's bloom and SMAA.
                layer.renderMode=RenderMode.ScreenSpaceOverlay;
                layer.pixelPerfect=true;
                layer.sortingOrder=70;
                var scaler=Root.GetComponent<CanvasScaler>();
                scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution=new Vector2(1600,900);
                scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;

                field=Wash(canvas,Figure.Field,0);
                var shade=Wash(canvas,Figure.Shade,126).rectTransform;
                top=Group(shade,"Duel", -800,0,1600,105,CenterTop);
                liveTop=FadeGroup(shade);
                left=new Meter(this,false);
                right=new Meter(this,true);
                reflection=Art(top,Figure.Reflection,0,0,1600,110,Gold);
                dial=Art(top,Figure.Dial,715,3,170,112,Gold);
                clock=Label(top,757,30,86,44,25,White,"",TextAnchor.MiddleCenter,true,clockFace,true);
                flash=Group(canvas,"Contact",-207,101,414,38,CenterTop);
                flashFade=FadeGroup(flash);
                exchange=Label(flash,0,0,414,38,21,White,"",TextAnchor.MiddleCenter,true,null,true);

                panel=Group(canvas,"Reading",-406,121,380,341,Vector2.one);
                liveMind=FadeGroup(panel);
                mind=Art(panel,Figure.Reading,0,0,380,341,Mint);
                heading=Label(panel,63,5,141,42,26,White,"心魔研判",TextAnchor.MiddleLeft,true,display);
                mode=Label(panel,204,8,156,38,17,Dim,"",TextAnchor.MiddleRight);
                for (int i=0;i<3;i++)
                {
                    float y=66+i*78;
                    Color c=i==0?Mint:i==1?Gold:Rose;
                    Label(panel,54,y,46,33,17,c,i==0?"观察":i==1?"判断":"执行",TextAnchor.MiddleLeft,true);
                    rows[2*i]=Label(panel,104,y-1,257,35,19,White,"",TextAnchor.MiddleLeft,true);
                    rows[2*i+1]=Label(panel,54,y+30,311,38,17,Dim);
                }
                status=Label(panel,50,300,218,35,17,Dim);
                range=Label(panel,268,300,88,35,17,White,"",TextAnchor.MiddleRight,true,clockFace);

                combo=Group(canvas,"Chain",34,204,284,163);
                chainFade=FadeGroup(combo);
                chainArt=Art(combo,Figure.String,0,0,284,163,Gold);
                totalHits=Label(combo,16,15,133,119,92,White,"",TextAnchor.MiddleCenter,true,clockFace,true);
                totalHits.fontStyle=FontStyle.BoldAndItalic;
                chainLabel=Label(combo,149,45,131,42,25,Gold,"",TextAnchor.MiddleLeft,true,display,true);
                damage=Label(combo,39,121,192,32,18,White,"",TextAnchor.MiddleLeft,true,null,true);

                strip=Group(canvas,"Guidance",-366,-91,732,52,CenterBottom);
                stripFade=FadeGroup(strip);
                tipArt=Art(strip,Figure.Prompt,0,0,732,52,Gold);
                prompt=Label(strip,43,0,646,51,19,White,"",TextAnchor.MiddleCenter,true,null,true);
                warning=Group(canvas,"Reaction",-206,127,412,50,CenterTop);
                noticeFade=FadeGroup(warning);
                warningArt=Art(warning,Figure.Prompt,0,0,412,50,Gold);
                notice=Label(warning,41,0,330,50,22,Gold,"",TextAnchor.MiddleCenter,true,null,true);

                openingSeal=Group(canvas,"Ceremony",-184,-151,368,273,Center);
                introFade=FadeGroup(openingSeal);
                seal=Art(openingSeal,Figure.Seal,52,-4,264,264,Gold);
                calligraphy=Label(openingSeal,7,55,354,119,80,White,"",TextAnchor.MiddleCenter,true,display,true);
                endTitle=Label(openingSeal,7,172,354,44,20,Gold,"",TextAnchor.MiddleCenter,true,null,true);

                outcome=Group(canvas,"Aftermath",-598,126,554,426,Vector2.one);
                reportFade=FadeGroup(outcome);
                report=Art(outcome,Figure.Report,0,0,554,426,Gold);
                sealWord=Label(outcome,444,31,68,60,36,Gold,"",TextAnchor.MiddleCenter,true,display);
                result=Label(outcome,45,14,338,60,42,White,"",TextAnchor.MiddleLeft,true,display,true);
                best=Label(outcome,46,69,372,35,18,White);
                Text Row(int y,string name,Color c)
                {
                    Label(outcome,46,y,97,39,17,c,name,TextAnchor.MiddleLeft,true);
                    return Label(outcome,142,y,371,39,18,White);
                }
                opening=Row(106,"起手",Mint);
                launch=Row(148,"挑空",Mint);
                imitation=Row(190,"心魔模仿",Rose);
                model=Row(232,"模型决策",Gold);
                summary=Label(outcome,50,288,449,66,19,White);
                Label(outcome,42,369,120,47,19,Mint,DuelUi.Text("result.rematch","R  再战"),TextAnchor.MiddleLeft,true);
                replayHint=Label(outcome,151,369,224,47,19,White,"",TextAnchor.MiddleCenter,true);
                Label(outcome,383,369,122,47,18,Dim,"Esc  菜单",TextAnchor.MiddleRight);
            }
        }
    }
}
