using UnityEngine;
using UnityEngine.UI;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private MatchHud matchHud;
        private RoundRecap recap = new();
        private static string LocalStyle(string name) => name switch
        {
            "Fist" => "拳势", "Snap Kick" => "弹踢", "Spin Kick" => "旋踢", "Sweep Kick" => "扫踢", _ => name
        };
        private static string LocalMoveText(string text) => text?.Replace("Snap Kick", "弹踢")
            .Replace("Sweep Kick", "扫踢").Replace("Spin Kick", "旋踢").Replace("Fist", "拳势");

        // Sample once per actual start, before an opposing strike can interrupt the move.
        // One held input, one model plan, and one animation can all span multiple steps.
        private sealed class RoundRecap
        {
            private readonly int[] styleStarts = new int[4];
            internal int Openers, Launches, LaunchHits, LaunchGuards, LaunchDodges, Copies, Followups, Slides, Plans;
            internal int ValidPlans, ActivePlans;
            private int resolvedLaunch = -1;
            internal int Event, StrikeStep, Chain, LastDamage, ChainDamage;
            internal bool PlayerHit, Broke, Perfect, Airborne, GuardHeld, CrossedLaunch, Engaged;
            internal DuelActionAsset Last;
            internal StrikeResult Resolution;
            internal void Exchange(int step, bool player, DuelActionAsset clip, StrikeResult result, bool broken,
                bool perfect, DuelHitString stringOfHits, int lost, bool crossedLaunch)
            {
                ++Event;
                CrossedLaunch = crossedLaunch;
                PlayerHit = player;
                StrikeStep = step;
                Last = clip;
                Broke = broken;
                Perfect = perfect;
                Resolution = result;
                Chain = stringOfHits.Hits;
                ChainDamage = stringOfHits.Damage;
                Airborne = stringOfHits.Air;
                LastDamage = lost;
            }

            internal void CountLaunch(int version, StrikeResult result)
            {
                if (version == resolvedLaunch || result == StrikeResult.None) return;
                resolvedLaunch = version;
                if (result == StrikeResult.Hit) LaunchHits++;
                else if (result == StrikeResult.Guarded) LaunchGuards++;
                else if (result == StrikeResult.Dodged) LaunchDodges++;
            }

            internal void Step(DuelFighter p, DuelFighter d, DuelOpponent bot, int pv, int dv)
            {
                ValidPlans=bot.Tactics.SelectedCount;
                ActivePlans=bot.Tactics.AppliedCount;
                if (p.ActionVersion != pv && p.IsGroundOpener)
                {
                    var move = p.Move;
                    Openers++;
                    for (int i = 0; i < p.StyleCount && i < styleStarts.Length; i++)
                    {
                        var style = p.Loadout.Styles[i];
                        if (style?.Ground != move && style?.Launch != move) continue;
                        styleStarts[i]++;
                        break;
                    }
                }
                if (p.ActionVersion != pv && p.Move?.Space == ActionSpace.GroundLaunch) Launches++;
                if (d.ActionVersion == dv) return;
                if (d.IsSliding && d.Phase == FighterPhase.Dodge && bot.SlideSource == DuelSlideSource.Imitation &&
                    bot.Imitation.UsedSlideStep > 0) Slides++;
                if (d.Move == null) return;
                var pick = bot.LastChoice;
                if (pick.Tactic == OpponentTactic.LlmPlan && pick.PlanId > 0) Plans++;
                if (pick.Tactic == OpponentTactic.Continuation && bot.ContinuationExample > 0) Followups++;
                else if (!bot.SamePairOpener && bot.LastLesson.Step > 0 && bot.LastLesson.FromRound == 0 && bot.LastLesson.Asset == d.Move &&
                    (pick.Tactic == OpponentTactic.Imitation || pick.Tactic == OpponentTactic.LlmPlan &&
                    pick.PlanTactic is "mirror_opener" or LlmTacticsPlanner.GuardEcho or LlmTacticsPlanner.PairEcho
                        or LlmTacticsPlanner.SequenceEcho)) Copies++;
            }

            internal string Opening(DuelFighter player)
            {
                int best = -1, count = 0;
                for (int i = 0; i < styleStarts.Length; i++)
                {
                    if (styleStarts[i] > count) { best = i; count = styleStarts[i]; }
                    else if (styleStarts[i] == count) best = -1;
                }
                if (count == 0) return $"地面起手 {Openers} 次    ·    没有流式起手";
                string frequent = best < 0 ? "多种流式并列" :
                    $"{LocalStyle(player.Loadout.Styles[best].Name)}最多，{count} 次";
                return $"地面起手 {Openers} 次    ·    {frequent}";
            }

            internal string Insight(DuelRecording log)
            {
                var beats = log.Mirror?.Cadence;
                var launches = log.Launches;
                if (Launches >= 2 && LaunchHits * 3 < Launches)
                {
                    if (launches.RangeMisses >= 2 && launches.RangeMisses > Mathf.Max(LaunchGuards, LaunchDodges))
                        return $"有 {launches.RangeMisses} 次挑空差在距离。先走近，等对手停步再按 V。";
                    if (LaunchDodges > LaunchGuards && LaunchDodges >= 2)
                        return $"挑空被闪过 {LaunchDodges} 次。试试先贴近，等它迈出闪步再按 V。";
                    if (LaunchGuards >= 2)
                        return $"挑空被挡 {LaunchGuards} 次。先逼它出手，再抓收招的空隙。";
                }
                if (log.Mirror?.Air is { Links: > 0 } air)
                    return air.Dives > 0 ? $"心魔学会了你的下砸收尾。空中续招 {air.Links} 次，命中 {air.Hits} 次。" :
                        $"模仿空中续招 {air.Links} 次，命中 {air.Hits} 次。下次试试下砸收尾。";
                if (beats?.Predictions > 0)
                    return beats.Tricked > 0
                        ? $"心魔预判 {beats.Predictions} 次，你有 {beats.Tricked} 次打乱了它的判断。"
                        : $"心魔抢先防了 {beats.Predictions} 次，化解 {beats.Correct} 次。下次试着慢半拍。";
                if (launches.Opportunities >= 2 && launches.FirstStarted == 0)
                    return $"这局有 {launches.Opportunities} 次空连机会。挑空打中时就能点左键，接着用右键下砸。";
                int early = 0, observations = 0, attempts = 0, hits = 0;
                foreach (var entry in log.Replies.Snapshot())
                {
                    if (entry.sample == "rush") early++;
                    if (entry.sample is "rush" or "no_early_attack") observations++;
                    if (!entry.committed) continue;
                    attempts++;
                    if (entry.firstResult == "Hit" || entry.secondResult == "Hit") hits++;
                }
                if (attempts > 0)
                    return $"心魔预判你会抢攻，实际出手 {attempts} 次，其中 {hits} 次命中。";
                if (observations >= 2)
                    return $"心魔落空后，你有 {observations} 次出手机会，其中 {early} 次在 0.16 秒内抢攻。";
                if (Followups > 0)
                    return "心魔接出了你示范过的后续招式。下局试试同样起手，换一种收尾。";
                if (Copies + Slides > 0)
                    return "回看这局，找找心魔学会了你的哪一招。";
                if (Launches >= 2)
                    return $"挑空命中 {LaunchHits} 次，遭格挡 {LaunchGuards} 次，遭闪避 {LaunchDodges} 次。";
                return "还没有足够证据判断你的习惯。下局试试重复同一种起手。";
            }
        }
        private float hudElapsed;
        private bool UseMatchHud => !comboTraining && !IsSpectating && filmPath == null && !lucyDemo &&
            !showTree && !cameraSettingsOpen && !showDetails && (lucyPanel == null || !lucyPanel.IsOpen);

        private void LateUpdate()
        {
            if (effects?.Sound is DuelSound sound)
            {
                sound.Advance(paused || filmPath != null && !playing);
                if (filmPath == null && !paused && !Finished && hitStopRemaining <= 0f)
                    sound.Movement(player, demon, Time.deltaTime);
            }
            if (filmPath == null && !paused && !Finished) hudElapsed += Time.deltaTime;
            bool visible = UseMatchHud && !hideHud && !paused;
            if (matchHud == null && visible) matchHud = new MatchHud(this);
            if (matchHud == null) return;
            matchHud.Root.SetActive(visible);
            if (!visible) return;
            matchHud.Refresh();
            if (DuelUi.Visible("combat.ai") && !Finished && matchHud.ReadDue) DrawLearningReadout();
        }

        private sealed partial class MatchHud
        {
            private void EndCard(bool finished)
            {
                if(!finished)
                {
                    Show(reportFade,0f);
                    return;
                }
                bool recapLeft=arena.rig.ResultOnLeft;
                var p=arena.player;
                var d=arena.demon;
                if (shown!=current)
                {
                    shown=current;
                    bool draw=p.Health==d.Health, win=d.Health==0;
                    result.text=draw?"不分胜负":win?"玩家胜利":"心魔胜利";
                    sealWord.text=draw?"和":win?"胜":"败";
                    report.Accent=result.color=draw?Gold:win?Mint:Rose;
                    best.text=$"连续命中   {arena.leftString.Best}   ·   单套最高伤害   {arena.leftString.PeakDamage}";
                    opening.text=shown.Opening(p);
                    var log=arena.recording.Launches;
                    launch.text=shown.Launches==0 ? "本局未使用" : log.Opportunities>0 ?
                        $"命中 {shown.LaunchHits}/{shown.Launches}  ·  可追 {log.Opportunities}  ·  追中 {log.FirstConnected}" :
                        $"命中 {shown.LaunchHits}/{shown.Launches}   ·   被挡 {shown.LaunchGuards}   ·   被闪 {shown.LaunchDodges}";
                    imitation.text=$"起手 {shown.Copies}    ·    续招 {shown.Followups}    ·    滑步 {shown.Slides}";
                    int steps=arena.recording.Mirror?.Cadence.ModelSteps??0;
                    model.text=shown.ValidPlans>0 ?
                        $"有效 {shown.ValidPlans}    ·    采纳 {shown.ActivePlans}    ·    出招 {shown.Plans}"+
                        (steps>0 ? $"    ·    侧步 {steps}" : "") : arena.opponent.IsLlmMode ?
                        "未取得有效方案，本地决策" : "本局使用本地决策";
                    summary.text=shown.Insight(arena.recording);
                }
                var done=arena.opponent.Tactics.CompletedMoves;
                if (done!=null && done!=resultMoves && done.portrait!=null)
                {
                    if (done.Tallied)
                    {
                        resultMoves=done;
                        model.text=$"答完 {done.complete}/{done.moves.Count}    ·    采纳 {done.adopted}    ·    执行 {done.executed}";
                        if (done.portrait.selected!=null) summary.text="Qwen  ·  "+done.portrait.selected;
                    }
                    else model.text=$"已记录 {done.moves.Count} 招   ·   正在汇总";
                }
                replayHint.text=arena.loadingReplay ? "正在载入回放" :
                    arena.roundReplay==null ? (arena.film!=null || arena.pendingFilmSave!=null ? "正在保存回放" : "本局回放不可用") :
                    arena.comparisons.Count>0 ? "P  回放     M  同招对照" : "P  回看本局";
                float ready=soft?1f:Ramp(closingAge,.94f,1.52f);
                outcome.anchorMin=outcome.anchorMax=new Vector2(recapLeft ? 0f : 1f,1f);
                float scale=Mathf.Min(1.15f,ReadingScale);
                outcome.localScale=Vector3.one*scale;
                outcome.anchoredPosition=new Vector2(recapLeft ? 44-38*(1-ready):-44-554*scale+38*(1-ready),-129);
                if(ready<1f || report.Pulse>0f)
                {
                    report.Pulse=ready>=1?0f:ready;
                    report.SetVerticesDirty();
                }
                Show(reportFade,DuelUi.Visible("combat.result")?ready:0f);
            }

            private void Ceremony(bool finished, bool bars)
            {
                float t=finished ? closingAge : arena.hudElapsed;
                bool enabled=finished?DuelUi.Visible("combat.result"):bars && current.Event==0;
                float alpha=soft||!enabled?0f:Ramp(t,.02f,.24f)*(1-Ramp(t,finished?.68f:.72f,finished?1.14f:1.24f));
                if (!finished) alpha*=1f-entranceSkip;
                if(alpha>0f)
                {
                    bool won=arena.demon.Health<=0, draw=arena.player.Health==arena.demon.Health;
                    string title=finished?draw?"和 局":won?"破 境":"心 蚀":"心 魔";
                    if(calligraphy.text!=title)
                    {
                        calligraphy.text=title;
                        seal.Accent=finished?draw?Gold:won?Mint:Rose:Gold;
                        endTitle.text=finished ? draw?"不分胜负":won?"玩家胜利":"心魔胜利":"镜   中   对   决";
                    }
                    float size=1.27f-.29f*Ramp(t,.01f,.28f)+.08f*Ramp(t,.23f,1.18f);
                    openingSeal.localScale=Vector3.one*size;
                    openingSeal.anchoredPosition=new Vector2(-184*size,143*size+8*(1-alpha));
                    seal.Clock=t;
                    seal.SetVerticesDirty();
                }
                Show(introFade,alpha);
                field.Fill=soft?0f:finished?Ramp(t,.04f,.43f)*(1f-.58f*Ramp(t,1.1f,1.95f)):
                    enabled?.79f*(1-Ramp(t,.53f,1.32f))*(1f-entranceSkip):0f;
            }

            internal void Refresh()
            {
                var p=arena.player;
                var d=arena.demon;
                bool reset=current!=arena.recap;
                if(reset) BeginRound();
                bool finished=arena.Finished;
                bool bars=DuelUi.Visible("combat.status");
                soft=arena.rig.Settings.Impact<=.01f;
                float dt=Mathf.Min(Time.deltaTime,.1f);
                clockTime+=dt;
                impactAge+=dt;
                comboAge+=dt;
                if(finished) closingAge+=dt;
                int seconds=(int)arena.hudElapsed;
                if(seconds!=wholeSeconds)
                {
                    clock.text=$"{seconds/60:00}:{seconds%60:00}";
                    wholeSeconds=seconds;
                }
                if(d.Move!=null)
                {
                    if (d.ActionVersion!=sourceVersion)
                    {
                        sourceVersion=d.ActionVersion;
                        var bot=arena.opponent;
                        bool model=bot.LastChoice.Tactic==OpponentTactic.LlmPlan;
                        bool copy=bot.LastLesson is { FromRound:0, Step:>0 } learned && learned.Asset==d.Move;
                        previousSource=copy ? (model ? "模型回敬" : "模仿") + $" · 你的第 {bot.LastLesson.Number} 次起手" :
                            bot.LastChoice.Tactic switch
                            {
                                OpponentTactic.Continuation=>d.Move.Action==DuelAction.AirDive ?
                                    "模仿续招  ·  下砸收尾" : $"模仿续招  ·  第 {d.ComboLength} 段",
                                OpponentTactic.Remembered=>"记忆起手", OpponentTactic.LlmPlan=>"模型战术", _=>"自主出招"
                            };
                    }
                    sourceUntil=arena.hudElapsed+.78f;
                }
                left.Update(p,dt,clockTime,reset,p.AirWindow>0 && p.CarryingAirTarget?"空中追击":null);
                right.Update(d,dt,clockTime,reset,arena.hudElapsed<sourceUntil?previousSource:null);
                int mirrorCount=current.Copies+current.Followups;
                if (mirrorCount!=reflected)
                {
                    reflected=mirrorCount;
                    mirrorStart=arena.hudElapsed;
                    reflection.Accent=DuelHudArt.Tone(right.Index);
                }
                if (reflection.Fill<1f || arena.hudElapsed-mirrorStart<.92f)
                {
                    reflection.Fill=soft || finished ? 1f : Mathf.Clamp01((arena.hudElapsed-mirrorStart)/.92f);
                    reflection.SetVerticesDirty();
                }
                if(current.Event!=eventId) Contact(current);
                dial.Fill=arena.hudElapsed%60f/60f;
                dial.Pulse=Mathf.Max(0,dial.Pulse-dt*2.6f);
                dial.SetVerticesDirty();
                if(current.Engaged)
                    entranceSkip=Mathf.MoveTowards(entranceSkip,1f,dt*9f);
                float reveal=soft || current.Openers>0 || arena.hudElapsed>1.22f?1f:
                    Mathf.Max(entranceSkip,Ramp(arena.hudElapsed,.80f,1.20f));
                float live=finished ? (soft?0f:1f-Ramp(closingAge,0f,.31f)):reveal;
                top.anchoredPosition=new Vector2(-800,-4*(1-reveal));
                Show(liveTop,bars?live:0);
                ActionFeedback(dt,bars && !finished);
                Reading(dt,!finished && DuelUi.Visible("combat.ai"));
                Ceremony(finished,bars);
                EndCard(finished);
                field.Pulse=Mathf.Max(0f,field.Pulse-dt*2.36f);
                float hp=p.Health/(float)Mathf.Max(1,p.MaxHealth);
                field.Heat=soft||finished||hp>.27f?0:Mathf.Clamp01(1f-hp/.27f)*(.42f+.10f*Mathf.Sin(clockTime*4f));
                if(field.Heat>0) field.Accent=Rose;
                field.SetVerticesDirty();

            }

            private RoundRecap shown, current;
            private int eventId, wholeSeconds=-1, lastVersion=-1, lastRange=-1, lastRead=-1;
            private string previousSource;
            private int sourceVersion, reflected, lastReadEvent;
            private DuelMoveReport resultMoves;
            private int lastAnswerId = -1;
            private float mirrorStart, entranceSkip;
            private float sourceUntil, nextRead, impactAge, comboAge, closingAge, clockTime;
            private bool incoming, guardPrompt;
            private FightCue lastCue;
            private bool soft;
            private float ReadingScale => Mathf.Clamp(.76f / Mathf.Max(.2f,layer.scaleFactor),1f,1.18f);
            internal bool ReadDue => lastReadEvent != eventId || arena.hudElapsed >= nextRead ||
                lastVersion != arena.demon.ActionVersion && arena.hudElapsed >= nextRead-.12f;

            private static float Ease(float t) => Mathf.SmoothStep(0f,1f,t);
            private static float Ramp(float t,float start,float end) => Ease(Mathf.InverseLerp(start,end,t));
            private static void Show(CanvasGroup group,float opacity)
            {
                var go=group.gameObject;
                bool active=opacity>.001f;
                if(go.activeSelf!=active) go.SetActive(active);
                if(active) group.alpha=opacity;
            }

            private void BeginRound()
            {
                current=arena.recap;
                shown=null;
                previousSource=null;
                reflected=lastReadEvent=0;
                resultMoves=null;
                lastAnswerId=-1;
                sourceVersion=-1;
                mirrorStart=-1f;
                entranceSkip=0f;
                reflection.Fill=1f;
                reflection.SetVerticesDirty();
                guardPrompt=false;
                lastVersion=lastRead=lastRange=wholeSeconds=-1;

                sourceUntil=nextRead=eventId=0;
                impactAge=comboAge=10f;
                clockTime=closingAge=0f;
                mind.Lamps=Vector3.zero;
                lastCue=FightCue.None;
                exchange.text="";
            }

            private void Contact(RoundRecap r)
            {
                eventId=r.Event;
                impactAge=0;
                incoming=!r.PlayerHit;
                bool hit=r.Resolution==StrikeResult.Hit;
                bool launchClip=r.Last?.Space==ActionSpace.GroundLaunch;
                bool dive=r.Last?.Action==DuelAction.AirDive;
                string who=incoming ? "心魔" : "你";
                Color tone=DuelHudArt.Tone((incoming?right:left).Index);
                Color side=incoming ? Rose : Mint;
                field.Accent=incoming?Rose:tone;
                field.Pulse=soft ? 0f : hit ? incoming ? .48f : dive ? .28f : .105f :
                    r.Perfect ? .27f : .04f;
                dial.Pulse=hit ? .8f : .32f;
                dial.Accent=side;
                bool defended=r.Resolution is StrikeResult.Guarded or StrikeResult.Dodged or StrikeResult.Parried or StrikeResult.Mikiri;
                exchange.color=r.Perfect||r.Broke||r.CrossedLaunch?Gold:hit?side:defended ? incoming ? Mint:Rose:White;
                exchange.text=r.CrossedLaunch ? "挑空相撞  ·  双方受击" :
                    r.Perfect ? "完美闪避" : r.Broke ? arena.lastExchange :
                    launchClip && !incoming ? r.Resolution switch {
                        StrikeResult.Guarded=>"挑空被挡", StrikeResult.Dodged=>"挑空被闪开",
                        StrikeResult.Hit=> "挑空命中", StrikeResult.Miss=>arena.recording.Launches.LastMiss switch
                        {
                            DuelFighter.Clearance.Range => "挑空落空  ·  再近一步",
                            DuelFighter.Clearance.Side => "挑空落空  ·  侧面错开",
                            DuelFighter.Clearance.Behind => "挑空落空  ·  调整朝向",
                            DuelFighter.Clearance.Height => "挑空落空  ·  高度错开",
                            DuelFighter.Clearance.Wall => "挑空被障碍挡住",
                            _ => "挑空落空"
                        }, _=>arena.lastExchange } :
                    r.Resolution==StrikeResult.Guarded ? incoming ? "你挡住了这一击" : "心魔挡住了这一击" :
                    r.Resolution==StrikeResult.Dodged ? incoming ? "你闪过了这一击" : "心魔闪开了" :
                    dive && hit ? who+"  ·  下砸" : hit && r.Chain>1 ? "" : arena.lastExchange;
                if(hit && r.Chain>0)
                {
                    comboAge=0;
                    totalHits.text=r.Chain.ToString();
                    chainLabel.text=incoming ? "心魔连击" : dive ? "下砸" : r.Airborne ? "空连" : "连击";
                    chainLabel.color=incoming?Rose:tone;
                    damage.text=incoming ? $"承伤   {r.ChainDamage}" : $"伤害   {r.ChainDamage}";
                    chainArt.Form=r.Chain;
                    chainArt.Accent=incoming?Rose:tone;
                }
            }

            private void ActionFeedback(float dt,bool bars)
            {
                bool chain=bars && current.Chain>=2 && comboAge<1.58f;
                Show(chainFade,chain ? 1f-Ramp(comboAge,1.20f,1.58f) : 0);
                if(chain)
                {
                    float pulse=soft ? 0f : 1f-Ramp(comboAge,0,.24f);
                    combo.anchoredPosition=new Vector2(33-10*pulse,-198+13*pulse);
                    totalHits.rectTransform.localScale=Vector3.one*(1f+.14f*pulse);
                    totalHits.rectTransform.anchoredPosition=new Vector2(16-8f*pulse,-15+8f*pulse);
                    chainArt.Pulse=pulse;
                    chainArt.Clock=clockTime;
                    chainArt.SetVerticesDirty();
                }

                var cue=arena.CurrentFightCue();
                Show(flashFade,bars && cue==FightCue.None && !string.IsNullOrEmpty(exchange.text)
                    ? 1-Ramp(impactAge,.53f,.85f) : 0);
                if(impactAge<.85f)
                    flash.anchoredPosition=new Vector2(-207,-102-(soft?0:9*(1-Ramp(impactAge,0,.22f))));
                Show(noticeFade,bars && cue!=FightCue.None ? 1f : 0f);
                if(cue!=FightCue.None)
                {
                    if(cue!=lastCue)
                    {
                        notice.text=CueLabel(cue);
                        notice.color=warningArt.Accent=cue is FightCue.Thrust or FightCue.Vulnerable?Rose:Mint;
                    }
                    warningArt.Fill=cue==FightCue.Vulnerable ? Mathf.Clamp01(arena.player.SecondsUntilCanDefend/arena.roundRules.PostureBreakDuration) :
                        cue is FightCue.Opening or FightCue.Buffered or FightCue.Broken
                        ? Mathf.Clamp01(arena.demon.SecondsUntilCanDefend/arena.roundRules.PostureBreakDuration) : 0f;
                    warningArt.SetVerticesDirty();
                }
                lastCue=cue;
                var p=arena.player;
                string tip=null;
                bool guardHint=false;
                float open=0;
                Color tint=Gold;
                if(bars && cue==FightCue.None)
                {
                    if(arena.airInputVersion >= 0 && arena.bufferedAction!=DuelAction.None &&
                        p.ConfirmedAirLink(arena.airInputVersion))
                    {
                        tip=arena.bufferedAction==DuelAction.Quick ? "已预输入   ·   空中追击" : "已预输入   ·   空中变招";
                        tint=DuelHudArt.Tone(left.Index);
                    }
                    else if(p.CarryingAirTarget && p.AirWindow>0f)
                    {
                        open=Mathf.Clamp01(p.AirWindow/Mathf.Max(.01f,arena.roundRules.AirFollowupWindow));
                        bool canLink=p.CanContinueAirChain(arena.demon,Vector3.ProjectOnPlane(
                            p.transform.position-arena.demon.transform.position,Vector3.up).magnitude);
                        tip=canLink ? "左键   续接空连          右键   下砸收尾" : "右键   下砸收尾";
                        tint=DuelHudArt.Tone(left.Index);
                    }
                    else if(p.CarryingAirTarget && (p.IsAirborne || p.Move?.Space==ActionSpace.GroundLaunch))
                    {
                        tip=!p.IsAirborne ? "左键   预输入追击" :
                            arena.bufferedAction==DuelAction.Quick ? "已预输入   ·   空中追击" :
                            "左键   空中追击          右键   下砸收尾";
                        tint=DuelHudArt.Tone(left.Index);
                    }
                    else if(current.Last?.Space==ActionSpace.GroundLaunch && current.PlayerHit &&
                        current.Resolution==StrikeResult.Guarded && impactAge<.82f && p.Move==null &&
                        p.Phase is FighterPhase.Landing or FighterPhase.Ready or FighterPhase.Guard)
                    {
                        guardHint = true;
                        tip=current.GuardHeld ? p.Phase==FighterPhase.Guard ? "已架防  ·  等待反击" : "保持右键  ·  落地架防" :
                            p.Phase==FighterPhase.Landing ? "按住右键  ·  落地防反击" : "按住右键  ·  防守";
                        tint=current.GuardHeld ? Mint : Gold;
                    }
                    else if((soft || arena.hudElapsed>.97f) && arena.hudElapsed<6f && current.Openers==0 && !p.IsAirborne &&
                        !arena.demon.IsAirborne && arena.demon.Move==null)
                        tip="左键   攻击       右键   防御       V   挑空       空格   滑步       Esc   操作";
                }
                if(tip!=null)
                {
                    prompt.text=tip;
                    tipArt.Accent=tint;
                    tipArt.Fill=open;
                    tipArt.SetVerticesDirty();
                }
                float amount=tip!=null ? 1f : 0f;
                // Invalidate a stale guard hint on the actual impact, even during hit stop.
                float away=soft || guardHint || guardPrompt || cue!=FightCue.None ? 1f : dt*(tip==null ? 8f : 15f);
                guardPrompt=guardHint;
                float v=Mathf.MoveTowards(strip.gameObject.activeSelf?stripFade.alpha:0,amount,away);
                Show(stripFade,bars?v:0);
                strip.anchoredPosition=new Vector2(-366,91-14f*(1-v));
            }

            private void Reading(float dt,bool enabled)
            {
                var bot=arena.opponent;
                var tactics=bot.Tactics;
                float present=soft ? 1 : Ramp(arena.hudElapsed,.48f,1.04f);
                if(current.Openers>0) present=1f;
                Show(liveMind,enabled?present:0);
                if(!enabled) return;
                float scale=ReadingScale;
                panel.localScale=Vector3.one*scale;
                panel.anchoredPosition=new Vector2(-26-380*scale+(1-present)*26,-121);
                bool waiting=tactics.IsRequestPending||tactics.WarmingUp;
                bool perMove=bot.IsLlmMode && tactics.PerMove;
                bool unavailable=bot.IsLlmMode && (tactics.HasSettingsError || tactics.LastServiceIssue!=null);
                float remaining=tactics.ObservationRemaining;
                mode.text=unavailable ? "本地应对" : !bot.IsLlmMode ? bot.IsAdaptive?"局内学习":"固定策略" :
                    tactics.WarmingUp ? "模型预热中" : perMove ? "逐招  /  " + tactics.DisplayModel + " 1.5B" :
                    "局内学习  /  " + tactics.DisplayModel;
#if UNITY_EDITOR_WIN
                if (perMove && !unavailable && !tactics.WarmingUp)
                    mode.text = "逐招 / " + tactics.DisplayModel + " " + DuelNativeInference.EditorBadge;
#endif
                mode.color=unavailable?Gold:Dim;
                mind.Accent=unavailable?Rose:waiting?Gold:Mint;
                mind.Heat=waiting?1:0;
                mind.Clock=clockTime;
                mind.Fill=bot.IsLlmMode?1f-Mathf.Clamp01(remaining/LlmTacticsPlanner.WindowSeconds):1f;
                if(perMove) mind.Fill=waiting?Mathf.Clamp01(tactics.MoveAge/(float)DuelLocalInference.TargetMs):1f;
                mind.Lamps=Vector3.MoveTowards(mind.Lamps,Vector3.zero,dt*2.5f);
                mind.SetVerticesDirty();
                int digit=Mathf.CeilToInt(remaining*10f);
                bool observing = !waiting && bot.Mirror is { Engaged:false };
                if(perMove && !unavailable && !tactics.WarmingUp)
                {
                    var row=tactics.LastReading;
                    int count=tactics.PendingMoves;
                    if(lastAnswerId!=tactics.LastSeenId || lastRead!=count)
                    {
                        lastAnswerId=tactics.LastSeenId;
                        lastRead=count;
                        status.text=count>0 ? $"研判中  ·  第 {lastAnswerId+1} 招" :
                            row!=null ? $"第 {row.id} 招  ·  {row.answer.elapsedMs} ms" : "观察中  ·  留意距离";
                    }
                }
                else if(digit!=lastRead || waiting || unavailable || observing)
                {
                    status.text=!bot.IsLlmMode?"本地决策":tactics.HasSettingsError?"模型不可用 · 本地决策":
                        unavailable ? waiting?"正在重试 · 本地应对":tactics.LastServiceIssue+" · 本地应对":
                        observing ? "对峙  ·  观察步法" :
                        tactics.WarmingUp?"正在预热":waiting?"模型正在选招":$"下轮观察   {digit*.1f:0.0} s";
                    lastRead=waiting||unavailable||observing?-1:digit;
                }
                int gap=Mathf.RoundToInt(Vector3.ProjectOnPlane(arena.player.transform.position-
                    arena.demon.transform.position,Vector3.up).magnitude*10f);
                if(gap!=lastRange) { range.text=$"{gap*.1f:0.0} m"; lastRange=gap; }
            }

            internal void Readout(string seen,string detail,string evidence,string decision,string reason,string next,
                string action,string effect)
            {
                if (!ReadDue) return;
                lastVersion=arena.demon.ActionVersion;
                lastReadEvent=eventId;
                nextRead=arena.hudElapsed+.20f;
                int first=seen.IndexOf(" · ",System.StringComparison.Ordinal);
                int last=seen.LastIndexOf(" · ",System.StringComparison.Ordinal);
                string observation=first>0 && last>first ? seen.Substring(0,first)+seen.Substring(last) : seen;
                bool personal=arena.opponent.Mirror is { } m &&
                    (m.Personality?.Stable==true || m.Cadence.Showing || m.Cadence.OnBeat || m.Cadence.ReturnLesson);
                void Pair(int i,string title,string sub)
                {
                    string value=LocalMoveText(title)??"";
                    if(rows[i*2].text!=value && !soft) mind.Lamps[i]=1f;
                    rows[i*2].text=value;
                    rows[i*2+1].text=LocalMoveText(sub)??"";
                }
                string basis = personal ? detail : evidence;
                arena.ExplainExchange(ref observation,ref basis,ref decision,ref reason,ref action,ref effect);
                var planner=arena.opponent.Tactics;
                if (planner.PerMove && planner.LastReading is { selection: not null } row &&
                    arena.combatStep-row.step<150)
                {
                    observation=row.selection.focus;
                    basis=row.selection.evidence;
                    decision=row.selection.reply;
                    string state=row.usedAt>0 ? "已执行" : row.appliedAt>0 ?
                        row.verdict==null ? row.interruption==null ? "已采纳" : "暂缓" : "已结束" :
                        string.IsNullOrEmpty(row.verdict) ? "待判断" : "未采纳";
                    string who=row.spacingOf>0 ? "复判" : row.player ? "你" : "心魔";
                    reason=$"{who} · {row.action}  /  {state}";
                    if (row.travel is { } route && planner.ActivePlanId==row.id)
                    {
                        if (planner.PauseReason!=null || !string.IsNullOrEmpty(route.wait))
                            reason="暂缓 · "+DuelMoveReport.Row.Translate(planner.PauseReason ?? route.wait);
                        else if (route.lastInput==arena.combatStep && route.lastStep<arena.combatStep &&
                            route.setupSeconds>0 && !arena.demon.WantsMovement && arena.demon.CanAct)
                        {
                            action="收步观察";
                            effect=$"停步 {route.setupSeconds:F2} 秒";
                        }
                        else if (route.movedSteps>0 && route.lastStep==arena.combatStep &&
                            arena.demon.WantsMovement && arena.demon.CanAct && !arena.demon.IsAirborne)
                        {
                            action=route.Caption;
                            effect=$"实移 {route.path:F1} 米 · {route.moved:F1} 秒";
                        }
                    }
                    else if (row.selection.tactic==DuelApproach.Blink && row.usedAt==0)
                    {
                        if (row.verdict!=null) reason=DuelMoveReport.Row.Translate(row.verdict);
                        else if (!string.IsNullOrEmpty(row.entryWait))
                            reason="暂缓 · "+DuelMoveReport.Row.Translate(row.entryWait);
                    }
                    if (row.usedAt>0 && arena.combatStep-row.usedAt<36 &&
                        row.used is LlmTacticsPlanner.CoverString or LlmTacticsPlanner.LeaveString)
                    {
                        action=row.used==LlmTacticsPlanner.CoverString?"架防":"侧闪";
                        effect=row.contactAt>0 ? "接触结果  ·  "+row.Note : "等连段空档脱身";
                    }
                }
                Pair(0,observation,basis);
                Pair(1,decision,string.IsNullOrEmpty(reason)?next:reason);
                if (arena.demon.TurnMotion!=null) Pair(2,"转身","重新面向你。");
                else Pair(2,action,string.IsNullOrEmpty(effect)?arena.DemonPhaseLabel():effect);
            }
        }
    }
}
