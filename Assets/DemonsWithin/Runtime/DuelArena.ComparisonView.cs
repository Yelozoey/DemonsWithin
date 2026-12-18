using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Figure = DemonsWithin.DuelHudArt.Figure;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private sealed partial class MatchHud
        {
            internal sealed class ComparisonView
            {
                private readonly DuelArena owner;
                private readonly RectTransform canvas, stage;
                private readonly DuelHudArt rail;
                private readonly Text title, count, source, reply, timing, leftDetail, rightDetail;
                private readonly Font face, display, number;
                private readonly DuelHudArt[] boxes=new DuelHudArt[8];
                private readonly Text[] controls=new Text[8];
                private readonly Rect[] bounds=new Rect[8];
                private bool dragging;
                private int down=-1, lastMs=-1;
                private int leftHits=-1, rightHits=-1, speed=-1;
                private string leftBefore, rightBefore, leftAfter, rightAfter;

                private Text Add(float x,float y,float w,float h,int size,Color color,string value="",
                    bool bold=false, Font font=null,TextAnchor align=TextAnchor.MiddleCenter) =>
                    MakeText(stage,x,y,w,h,size,color,value,align,bold,font??face,true);

                internal ComparisonView(DuelArena arena)
                {
                    owner=arena;
                    face=DuelInterface.HudFont() ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    display=DisplayFont(face,false);
                    number=DisplayFont(face,true);
                    var root=new GameObject("Motion comparison",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler));
                    canvas=root.GetComponent<RectTransform>();
                    canvas.SetParent(arena.transform,false);
                    var layer=root.GetComponent<Canvas>();
                    layer.renderMode=RenderMode.ScreenSpaceOverlay;
                    layer.pixelPerfect=true;
                    layer.sortingOrder=72;
                    var scaler=root.GetComponent<CanvasScaler>();
                    scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    scaler.referenceResolution=new Vector2(1600,900);
                    scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
                    rail=Wash(canvas,Figure.Compare,0);
                    stage=Group(canvas,"Compare controls",-800,-450,1600,900,Center);
                    Add(614,17,372,61,44,White,"同 招 对 照",true,display);
                    title=Add(628,76,344,43,25,Gold,"",true);
                    count=Add(52,31,135,42,24,Gold,"",false,number,TextAnchor.MiddleLeft);
                    Add(1342,31,206,42,19,Dim,"隐藏界面    H",false,null,TextAnchor.MiddleRight);
                    source=Add(237,21,356,46,29,Mint,"",true);
                    reply=Add(1007,21,356,46,29,Rose,"",true);
                    leftDetail=Add(215,75,400,41,22,White);
                    rightDetail=Add(985,75,400,41,22,White);
                    Add(128,708,533,42,21,Dim,"起手对齐    ·    左右键逐帧",false,null,TextAnchor.MiddleLeft);
                    timing=Add(991,708,481,42,24,Gold,"",false,number,TextAnchor.MiddleRight);
                    Button(0,121,137,"上一招   A",Gold);
                    Button(1,269,166,"暂停   空格",Gold);
                    Button(2,446,139,"下一招   D",Gold);
                    Button(3,600,104,"0.5×",Gold);
                    Button(4,715,156,"相对   C",Gold);
                    Button(5,898,179,"看玩家原招",Mint);
                    Button(6,1088,179,"看心魔回敬",Rose);
                    Button(7,1290,187,"返回回放   M",Gold);
                }

                private void Button(int index,float x,float w,string text,Color c)
                {
                    bounds[index]=new Rect(x,816,w,53);
                    boxes[index]=Art(stage,Figure.FilmControl,x,816,w,53,c);
                    controls[index]=Add(x+3,817,w-6,50,21,c,text,true);
                }

                internal void Visible(bool show)
                {
                    if(canvas.gameObject.activeSelf!=show) canvas.gameObject.SetActive(show);
                    dragging=false;
                    down=-1;
                }

                internal void Bind(DuelFilmComparison pair,int at,int total)
                {
                    title.text=pair.Title;
                    count.text=$"{at+1:00}  /  {total:00}";
                    source.text=pair.Sequence?"玩家  ·  空连示范":"玩家  ·  原招";
                    reply.text="心魔  ·  "+pair.Credit;
                    rail.Form=pair.Form-1;
                    rail.Accent=DuelHudArt.Tone(rail.Form);
                    rail.Lamps=new Vector3(pair.Source.Impact/pair.Duration,pair.Reply.Impact/pair.Duration,pair.Duration);
                    rail.ContactMarkers=pair.Markers;
                    leftBefore=Stamp(pair.Source.Begin);
                    rightBefore=Stamp(pair.Reply.Begin);
                    leftAfter=Caption(leftBefore,pair.Source);
                    rightAfter=Caption(rightBefore,pair.Reply);
                    lastMs=-1;
                    leftHits=rightHits=-1;
                    Refresh();
                }

                private static string Stamp(float t) => DuelFilm.Clock(t)+$".{(int)(t*100)%100:00}";

                private static string Caption(string when,DuelFilmComparison.Track track)
                {
                    var outcome=track.Result switch
                    {
                        StrikeResult.Hit=>"命中", StrikeResult.Dodged=>"被闪过", StrikeResult.Guarded=>"被挡",
                        StrikeResult.Miss=>"落空", StrikeResult.Parried=>"被弹反", StrikeResult.Mikiri=>"被识破",
                        _=>"未判定"
                    };
                    return when+"    ·    "+outcome;
                }

                internal void Refresh()
                {
                    var pair=owner.comparison;
                    float t=owner.comparisonTime;
                    rail.Fill=t/pair.Duration;
                    rail.Clock=owner.comparisonAge;
                    rail.SetVerticesDirty();
                    if(pair.Sequence)
                    {
                        SequenceFeedback(pair.Source,leftDetail,leftBefore,ref leftHits);
                        SequenceFeedback(pair.Reply,rightDetail,rightBefore,ref rightHits);
                    }
                    else
                    {
                        rail.Pulse=Glow(pair.Source);
                        rail.Heat=Glow(pair.Reply);
                        leftDetail.text=Reached(pair.Source)?leftAfter:leftBefore;
                        rightDetail.text=Reached(pair.Reply)?rightAfter:rightBefore;
                    }
                    int ms=Mathf.RoundToInt(t*1000);
                    if(ms!=lastMs)
                    {
                        timing.text=$"{t:0.000} s    /    {pair.Duration:0.000} s";
                        lastMs=ms;
                    }
                    controls[1].text=owner.comparisonPlaying?"暂停   空格":t>=pair.Duration?"重播   空格":"播放   空格";
                    if(speed!=owner.comparisonSpeed)
                    {
                        speed=owner.comparisonSpeed;
                        controls[3].text=Speeds[speed]+"×";
                    }
                    controls[4].text=owner.sameHeading?"切到相对   C":"切到同向   C";
                    bool Reached(DuelFilmComparison.Track track) => t+.0001f>=(track.Impact<0?track.Duration:track.Impact);
                    float Glow(DuelFilmComparison.Track track) =>
                        track.Impact<0 || t<track.Impact || owner.rig.Settings.Impact<=.01f?0:1-Ramp(t-track.Impact,0,.31f);
                    void SequenceFeedback(DuelFilmComparison.Track track,Text target,string time,ref int shownHits)
                    {
                        int hits=0,end=track.At(owner.film,t);
                        float moment=-1;
                        var result=StrikeResult.None;
                        for(int i=track.First;i<=end;i++)
                        {
                            var f=owner.film.frames[i];
                            var contact=track.Player?f.hitLeft:f.hitRight;
                            if(contact!=StrikeResult.None) { moment=f.time-track.Begin; result=contact; }
                            if(contact==StrikeResult.Hit) hits++;
                        }
                        int state=(hits<<8)|(byte)result;
                        if(shownHits!=state)
                        {
                            shownHits=state;
                            string suffix=result switch
                            {
                                StrikeResult.Guarded => "   ·   被挡",
                                StrikeResult.Dodged => "   ·   被闪",
                                StrikeResult.Miss => "   ·   落空",
                                StrikeResult.Parried => "   ·   被弹反",
                                StrikeResult.Mikiri => "   ·   被识破",
                                _ => ""
                            };
                            target.text=(hits>0 ? $"{time}    ·    命中 {hits}" : time)+suffix;
                        }
                        float glow=moment<0 || owner.rig.Settings.Impact<=.01f?0:1-Ramp(t-moment,0,.31f);
                        if(track.Player)rail.Pulse=glow;
                        else rail.Heat=glow;
                    }
                }

                internal void Controls(Mouse mouse)
                {
                    if (mouse==null) return;
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(stage,mouse.position.ReadValue(),null,out var p);
                    p.y=-p.y;
                    bool press=mouse.leftButton.wasPressedThisFrame, release=mouse.leftButton.wasReleasedThisFrame;
                    if(press && new Rect(108,757,1384,51).Contains(p)) dragging=true;
                    if (dragging)
                    {
                        owner.ScrubComparison(Mathf.InverseLerp(130,1470,p.x)*owner.comparison.Duration);
                        if(release || !mouse.leftButton.isPressed)dragging=false;
                    }
                    for(int i=0;i<boxes.Length;i++)
                    {
                        bool inside=bounds[i].Contains(p);
                        var box=boxes[i];
                        float light=inside?1f:i==1?.42f:0;
                        box.Fill=Mathf.MoveTowards(box.Fill,light,Time.unscaledDeltaTime*10f);
                        box.Pulse=down==i?1f:0;
                        box.SetVerticesDirty();
                        if(!inside)continue;
                        if(press)down=i;
                        if(!release || down!=i)continue;
                        switch(i)
                        {
                            case 0: owner.ShowComparison(owner.comparisonIndex-1); break;
                            case 1: owner.ToggleComparison(); break;
                            case 2: owner.ShowComparison(owner.comparisonIndex+1); break;
                            case 3: owner.comparisonSpeed=(owner.comparisonSpeed+1)%Speeds.Length; break;
                            case 4: owner.sameHeading=!owner.sameHeading; break;
                            case 5: owner.LeaveComparison(-1); break;
                            case 6: owner.LeaveComparison(1); break;
                            case 7: owner.LeaveComparison(); break;
                        }
                        break;
                    }
                    if(release || !mouse.leftButton.isPressed)down=-1;
                }
            }
        }
    }
}
