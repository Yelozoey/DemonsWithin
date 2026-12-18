using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // Playback never runs gameplay. A track is one uninterrupted, witnessed
    // action from the film; the end pose holds while the other track finishes.
    internal sealed class DuelFilmComparison
    {
        internal readonly struct Track
        {
            internal readonly int First, Last;
            internal readonly float Begin, Duration, Impact;
            internal readonly StrikeResult Result;
            internal readonly Vector3 Origin, Displacement;
            internal readonly float BaseYaw, Climb, Drop;
            internal readonly bool Player;
            internal Track(List<DuelFilm.Frame> frames, int start, int end, bool left)
            {
                Player = left;
                First = start;
                Last = end;
                Begin = frames[start].time;
                Duration = frames[end].time - Begin;
                var anchor = left ? frames[start].left : frames[start].right;
                Origin = anchor.position;
                BaseYaw = anchor.rotation.eulerAngles.y;
                Result = StrikeResult.None;
                Impact = -1f;
                Climb = Drop = 0;
                Displacement = Vector3.zero;
                for (int i = start; i <= end; ++i)
                {
                    var f = frames[i];
                    var hit = left ? f.hitLeft : f.hitRight;
                    if (hit != StrikeResult.None && (Result == StrikeResult.None ||
                        hit == StrikeResult.Hit && Result != StrikeResult.Hit))
                    {
                        Impact = f.time - Begin;
                        Result = hit;
                    }
                    Vector3 delta = (left ? f.left : f.right).position - Origin;
                    Climb = Mathf.Max(Climb, delta.y);
                    Drop = Mathf.Max(Drop, -delta.y);
                    delta.y = 0;
                    if (delta.sqrMagnitude > Displacement.sqrMagnitude) Displacement = delta;
                }
            }

            internal int At(DuelFilm film, float elapsed) =>
                Mathf.Clamp(film.IndexAt(Begin + Mathf.Clamp(elapsed, 0, Duration)), First, Last);

            internal void Sample(DuelFilm film, float elapsed, out DuelFilm.Frame a, out DuelFilm.Frame b, out float t)
            {
                int index = At(film, elapsed);
                a = film.frames[index];
                b = film.frames[Math.Min(index + 1, Last)];
                t = Mathf.InverseLerp(a.time,b.time,Begin + elapsed);
            }

            internal Pose Place(Vector3 center, Quaternion heading, DuelFilm.Frame a, DuelFilm.Frame b, float alpha)
            {
                var first = Player ? a.left : a.right;
                var next = Player ? b.left : b.right;
                Quaternion align = heading * Quaternion.AngleAxis(-BaseYaw,Vector3.up);
                var offset = Vector3.Lerp(first.position, next.position, alpha) - Origin - Displacement*.5f;
                return new Pose(center + align * offset, align * Quaternion.Slerp(first.rotation, next.rotation, alpha));
            }
        }

        internal readonly Track Source, Reply;
        internal readonly string Title, Credit;
        internal float Duration => Mathf.Max(Source.Duration,Reply.Duration);
        internal float Rise => Mathf.Max(Source.Climb,Reply.Climb);
        internal float Fall => Mathf.Max(Source.Drop,Reply.Drop);
        internal float Travel => Mathf.Max(Source.Displacement.magnitude,Reply.Displacement.magnitude);
        internal readonly int Form;
        internal readonly Vector2[] Markers;
        internal bool Sequence => Markers != null;

        private DuelFilmComparison(List<DuelFilm.Frame> frames, int left, int right, int endLeft, int endRight,
            int segments = 1)
        {
            Source = new Track(frames,left,endLeft,true);
            Reply = new Track(frames,right,endRight,false);
            var original = frames[left];
            var copy = frames[right];
            Form = original.leftForm;
            string style = Form switch { 1=>"拳势", 2=>"弹踢", 3=>"旋踢", 4=>"扫踢", _=>"" };
            string type = original.leftKind switch
            {
                DuelFilm.MoveKind.Launch => "挑空",
                DuelFilm.MoveKind.Dive => "下砸",
                DuelFilm.MoveKind.Air => "空中追击",
                DuelFilm.MoveKind.Thrust => "直刺",
                DuelFilm.MoveKind.Delayed => "延迟出招",
                DuelFilm.MoveKind.Blink => "瞬身",
                _ => copy.tactic == OpponentTactic.Continuation ? "地面续招" : "地面起手"
            };
            Title = style.Length > 0 ? style + "  ·  " + type : type;
            Credit = copy.tactic switch
            {
                OpponentTactic.ModelImitation => "模型回敬",
                OpponentTactic.Continuation => "模仿续招",
                _ => "模仿起手"
            };
            if (segments > 1)
            {
                Title = style + (style.Length>0 ? "  ·  " : "") + segments + " 段空连";
                Credit = "空连回敬";
                Markers = new Vector2[segments];
                int l=0,r=0;
                for(int j=0;j<segments;j++) Markers[j]=new Vector2(-1,-1);
                for(int i=left;i<=endLeft && l<segments;i++)
                    if(frames[i].hitLeft!=StrikeResult.None) Markers[l++].x=frames[i].time-Source.Begin;
                for(int i=right;i<=endRight && r<segments;i++)
                    if(frames[i].hitRight!=StrikeResult.None) Markers[r++].y=frames[i].time-Reply.Begin;
            }
        }

        internal static void Collect(DuelFilm film, Dictionary<int,int> originals,
            List<int> attempts, List<DuelFilmComparison> pairs)
        {
            pairs.Clear();
            if (film == null || film.info.bots) return;
            var frames = film.frames;
            foreach (int right in attempts)
            {
                var copy = frames[right];
                if (copy.rightAction == 0 || copy.learnedFrom <= 0 ||
                    copy.tactic is not (OpponentTactic.Imitation or OpponentTactic.ModelImitation or OpponentTactic.Continuation) ||
                    !originals.TryGetValue(copy.learnedFrom,out int left) || left >= right) continue;
                var example = frames[left];
                if (example.leftAction != copy.rightAction || example.demonstration != copy.learnedFrom ||
                    copy.step <= example.step || example.demonstration > example.step ||
                    (film.info.clipped && left == 0)) continue;
                int endLeft = left;
                int endRight = right;
                while (endLeft+1 < right && frames[endLeft+1].demonstration == copy.learnedFrom &&
                    frames[endLeft+1].leftAction == example.leftAction) endLeft++;
                while (endRight+1 < frames.Count && frames[endRight+1].learnedFrom == copy.learnedFrom &&
                    frames[endRight+1].rightAction == copy.rightAction) endRight++;
                // Do not display a single interrupted sample as a full motion.
                if (endLeft-left < 2 || endRight-right < 2) continue;
                var pair = new DuelFilmComparison(frames,left,right,endLeft,endRight);
                if (pair.Duration <= 6f && pair.Travel < 4.4f && pair.Rise + pair.Fall < 6f)
                    pairs.Add(pair);
            }
            // The preferred opener may be different from the older example
            // used to teach its links. Never stitch that later opener onto an
            // earlier chain. Resolve the anchor that was frozen by Air.Arm.
            for(int i=pairs.Count-2;i>=0;i--)
            {
                var first=pairs[i];
                var next=frames[pairs[i+1].Reply.First];
                if (next.sourceLaunch<=0 || next.exampleNumber!=2 ||
                    !originals.TryGetValue(next.sourceLaunch,out int left) ||
                    left>=pairs[i+1].Source.First || (film.info.clipped && left==0)) continue;
                int right=first.Reply.First;
                var example=frames[left];
                if (example.leftKind!=DuelFilm.MoveKind.Launch ||
                    example.leftAction!=frames[right].rightAction || example.step>=frames[right].step) continue;
                int previousLeft=left, previousRight=right, end=i;
                for(int j=i+1;j<pairs.Count;j++)
                {
                    var link=pairs[j];
                    var reply=frames[link.Reply.First];
                    if(reply.sourceLaunch!=next.sourceLaunch || reply.exampleNumber!=j-i+1 ||
                        link.Source.First<=previousLeft || link.Reply.First<=previousRight ||
                        link.Source.First>=right ||
                        !Connected(previousLeft,link.Source.First,true) ||
                        !Connected(previousRight,link.Reply.First,false)) break;
                    end=j;
                    previousLeft=link.Source.First;
                    previousRight=link.Reply.First;
                }
                if (end==i) continue;
                var whole=new DuelFilmComparison(frames,left,right,pairs[end].Source.Last,pairs[end].Reply.Last,end-i+1);
                if (whole.Duration<9f && whole.Travel<4.4f && whole.Rise+whole.Fall<7f)
                    pairs.Insert(i,whole);
            }

            bool Connected(int start,int next,bool left)
            {
                if(frames[next].time-frames[start].time>2.5f) return false;
                bool hit=false;
                var id=left?frames[start].demonstration:frames[start].learnedFrom;
                for(int i=start;i<next;i++)
                {
                    var f=frames[i];
                    var step=left?f.demonstration:f.learnedFrom;
                    if(step>0 && id!=step || (left?f.hitRight:f.hitLeft)==StrikeResult.Hit) return false;
                    if((left?f.hitLeft:f.hitRight)==StrikeResult.Hit) hit=true;
                }
                return hit;
            }
        }
    }
}
