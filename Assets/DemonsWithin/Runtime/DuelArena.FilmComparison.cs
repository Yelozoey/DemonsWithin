using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private readonly List<DuelFilmComparison> comparisons = new();
        private DuelFilmComparison comparison;
        private MatchHud.ComparisonView comparisonHud;
        private int comparisonIndex, comparisonSpeed = 1;
        private float comparisonTime, comparisonAge;
        private bool comparisonPlaying, sameHeading = true, hideComparison;

        private void StartComparison(bool preferSequence = false)
        {
            if (filmPath == null || comparisons.Count == 0) return;
            int nearest=0;
            float best=float.MaxValue;
            for (int i=0; i<comparisons.Count; ++i)
            {
                if (preferSequence && comparisons[i].Sequence) { nearest=i; break; }
                var clip=comparisons[i].Reply;
                float gap=Mathf.Abs(Mathf.Clamp(playhead,clip.Begin,clip.Begin+clip.Duration)-playhead);
                if (gap<best) { best=gap; nearest=i; }
            }
            comparisonHud ??= new MatchHud.ComparisonView(this);
            hideComparison=false;
            ShowComparison(nearest);
        }

        private void ShowComparison(int index)
        {
            comparisonIndex=(index+comparisons.Count)%comparisons.Count;
            comparison=comparisons[comparisonIndex];
            comparisonTime=comparisonAge=0;
            comparisonPlaying=true;
            effects?.Sound?.Clear();
            comparisonHud.Bind(comparison,comparisonIndex,comparisons.Count);
            comparisonHud.Visible(!hideComparison);
        }

        private void LeaveComparison(int jump = 0)
        {
            if (jump!=0)
            {
                float start=jump<0 ? comparison.Source.Begin : comparison.Reply.Begin;
                SeekFilm(Mathf.Max(0,start-.32f));
                playing=true;
                returnToCopy=-1;
                cleanView=false;
            }
            comparison=null;
            comparisonHud.Visible(false);
            effects?.Sound?.Clear();
            ApplySample();
        }

        private void ToggleComparison()
        {
            if (comparisonTime>=comparison.Duration)
            {
                comparisonTime=0;
                comparisonAge=.10f;
            }
            comparisonPlaying=!comparisonPlaying;
        }

        private void ScrubComparison(float time)
        {
            comparisonPlaying=false;
            comparisonTime=Mathf.Clamp(time,0,comparison.Duration);
            effects?.Sound?.Clear();
        }

        private void NudgeComparison(int direction)
        {
            float next=direction>0 ? comparison.Duration : 0;
            Consider(comparison.Source);
            Consider(comparison.Reply);
            ScrubComparison(next);
            void Consider(DuelFilmComparison.Track track)
            {
                int at=track.At(film,comparisonTime);
                for (int i=at;i>=track.First && i<=track.Last;i+=direction)
                {
                    float time=film.frames[i].time-track.Begin;
                    if (direction*(time-comparisonTime)<.0001f) continue;
                    next=direction>0 ? Mathf.Min(next,time) : Mathf.Max(next,time);
                    return;
                }
            }
        }

        private void UpdateComparison(Keyboard keys)
        {
            if (keys!=null)
            {
                if (keys.escapeKey.wasPressedThisFrame || keys.mKey.wasPressedThisFrame)
                {
                    LeaveComparison();
                    return;
                }
                if (keys.spaceKey.wasPressedThisFrame) ToggleComparison();
                if (keys.cKey.wasPressedThisFrame) sameHeading=!sameHeading;
                if (keys.aKey.wasPressedThisFrame) ShowComparison(comparisonIndex-1);
                if (keys.dKey.wasPressedThisFrame) ShowComparison(comparisonIndex+1);
                if (keys.leftArrowKey.wasPressedThisFrame) NudgeComparison(-1);
                if (keys.rightArrowKey.wasPressedThisFrame) NudgeComparison(1);
                if (keys.hKey.wasPressedThisFrame)
                {
                    hideComparison=!hideComparison;
                    comparisonHud.Visible(!hideComparison);
                }
            }
            if (!hideComparison) comparisonHud.Controls(Mouse.current);
            if (comparison==null) return;
            float delta=Time.unscaledDeltaTime;
            comparisonAge+=delta;
            if (comparisonPlaying && comparisonAge>.1f)
            {
                float before=comparisonTime;
                comparisonTime=Mathf.Min(comparison.Duration,before+delta*Speeds[comparisonSpeed]);
                if (effects?.Sound is DuelSound sound)
                {
                    Replay(comparison.Source,player);
                    Replay(comparison.Reply,demon);
                    void Replay(DuelFilmComparison.Track track,DuelFighter actor)
                    {
                        for (int i=track.At(film,before)+1;i<=track.At(film,comparisonTime);i++)
                        {
                            var old=film.frames[i-1];
                            var f=film.frames[i];
                            bool left=track.Player;
                            var point=actor.transform.position+Vector3.up;
                            sound.ReplayStrike(left ? f.hitLeft : f.hitRight,point,
                                left ? old.hpRight : old.hpLeft,left ? f.hpRight : f.hpLeft,left);
                        }
                    }
                }
                if (comparisonTime>=comparison.Duration) comparisonPlaying=false;
            }
            if (!hideComparison) comparisonHud.Refresh();
        }

        private void ApplyComparison()
        {
            var source=comparison.Source;
            var reply=comparison.Reply;
            source.Sample(film,comparisonTime,out var a,out var b,out float t);
            reply.Sample(film,comparisonTime,out var c,out var d,out float u);
            // The two performances share the stage and lens, never a target,
            // a simulated controller, a combat timer, or each other's bones.
            float aspect=Mathf.Max(.4f,duelCamera.aspect);
            // Move with the arc instead of leaving the peak of a future jump
            // empty above both actors. Filtering in clip time makes scrubbing
            // deterministic and keeps the camera independent of playback speed.
            float originalY=Follow(source), copyY=Follow(reply);
            float height=Mathf.Max(3.25f+Mathf.Abs(originalY-copyY)*1.55f,
                (1.92f+comparison.Travel)*1.91f/aspect);
            float half=height*Mathf.Min(1.78f,aspect)*.24f;
            var center=(playerSpawn.position+demonSpawn.position)*.5f;
            center.y=(originalY+copyY)*.5f+.74f;
            var yaw=Quaternion.AngleAxis(-21f,Vector3.up);
            Quaternion cameraRotation=yaw*Quaternion.AngleAxis(6.5f,Vector3.right);
            var side=yaw*Vector3.right*half;
            var l=center-side; l.y=source.Origin.y;
            var r=center+side; r.y=reply.Origin.y;
            var lp=source.Place(l,yaw*Quaternion.AngleAxis(119f,Vector3.up),a,b,(a.hidden&1)!=0?0:t);
            var rp=reply.Place(r,yaw*Quaternion.AngleAxis(sameHeading?119f:-119f,Vector3.up),c,d,(c.hidden&2)!=0?0:u);
            player.transform.SetPositionAndRotation(lp.position,lp.rotation);
            demon.transform.SetPositionAndRotation(rp.position,rp.rotation);
            skeleton.ApplyPair(a.joints,b.joints,t,c.joints,d.joints,u);
            leftVisual.ReplayHidden((a.hidden&1)!=0);
            rightVisual.ReplayHidden((c.hidden&2)!=0);
            duelCamera.fieldOfView=34f;
            float distance=height*.5f/Mathf.Tan(17f*Mathf.Deg2Rad);
            duelCamera.transform.SetPositionAndRotation(center-cameraRotation*Vector3.forward*distance,cameraRotation);
            float Follow(DuelFilmComparison.Track track)
            {
                float total=0f;
                for (int i=-2; i<=2; i++)
                {
                    track.Sample(film,comparisonTime+i*.042f,out var prev,out var next,out float blend);
                    float y=track.Player ? Mathf.Lerp(prev.left.position.y,next.left.position.y,blend)
                        : Mathf.Lerp(prev.right.position.y,next.right.position.y,blend);
                    total+=(3-Mathf.Abs(i))*y;
                }
                return total/9f;
            }
        }
    }
}
