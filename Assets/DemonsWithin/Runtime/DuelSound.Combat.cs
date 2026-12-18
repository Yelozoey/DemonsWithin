using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelSound
    {
        private struct Footwork
        {
            internal Vector3 Last;
            internal float Travel, Rest;
            internal bool Bound, Airborne;
            internal int Version, Sole;
        }

        private Footwork playerSounds, demonSounds;
        private int strikeVariation;
        private string result;
        private float resultDelay;

        internal void Swing(DuelFighter actor, DuelActionAsset move, DuelStyleEffects.Form form)
        {
            if (finishing) return;
            string sound = move.Space == ActionSpace.GroundLaunch ? "up0" :
                move.Action == DuelAction.AirDive ? "down0" : form switch
                {
                    DuelStyleEffects.Form.Fist => "glove0",
                    DuelStyleEffects.Form.Snap => "snap0",
                    DuelStyleEffects.Form.Spin => "wheel0",
                    DuelStyleEffects.Form.Sweep => "low0",
                    _ => move.ResolveWind() switch
                    {
                        StrikeWind.Kick => "snap0",
                        StrikeWind.Heel => "low0",
                        StrikeWind.RisingFist => "up0",
                        _ => "glove0"
                    }
                };
            intensity = Mathf.Max(intensity,.53f);
            Play(sound, move.HeavyImpact ? .197f : .153f, 2, Position(actor.transform.position), Pitch(.088f));
        }

        internal void Contact(DuelFighter target, DuelActionAsset move, ImpactCue cue,
            bool launch, bool slam, bool final, bool playerWins)
        {
            bool kick = move.ResolveWind() is StrikeWind.Kick or StrikeWind.Heel;
            Contact(target.transform.position, cue, launch, slam, kick, final, playerWins);
        }

        private void Contact(Vector3 point, ImpactCue cue, bool launch, bool slam, bool kick,
            bool final, bool playerWins)
        {
            bool heavy = launch || slam || cue is ImpactCue.Heavy or ImpactCue.Break;
            bool alt = (++strikeVariation & 1) == 0;
            string clip = final ? alt ? "finish1" : "finish0" : cue switch
            {
                ImpactCue.Guard => alt ? "check1" : "check0",
                ImpactCue.Parry => alt ? "parry1" : "parry0",
                ImpactCue.Mikiri => alt ? "step1" : "step0",
                ImpactCue.Break => alt ? "shatter1" : "shatter0",
                _ when slam => alt ? "dive1" : "dive0",
                _ when launch => alt ? "rise1" : "rise0",
                _ when heavy => alt ? "heavy1" : "heavy0",
                _ when kick => alt ? "heel1" : "heel0",
                _ => alt ? "tap1" : "tap0"
            };
            float gain = final ? .64f : heavy ? .546f : cue == ImpactCue.Guard ? .356f : .485f;
            bool rapid = dip > .57f && !final;
            Play(clip, rapid ? .77f*gain : gain, final ? 6 : 4, Position(point), Pitch(final ? .019f : .055f));
            dip = heavy || final ? 1f : .68f;
            strings = Mathf.Min(1f,strings + (heavy ? .91f : .49f));
            intensity = 1f;
            if (!final || finishing) return;
            finishing = true;
            result = playerWins ? "won0" : "lost0";
            resultDelay = .855f;
        }

        internal void Dodge(Vector3 point)
        {
            intensity = Mathf.Max(intensity,.59f);
            Play("slip0",.248f,3,Position(point),Pitch(.046f));
        }

        // The same local step must identify a started action. Selecting a plan has no sound.
        internal void Answer(Vector3 point)
        {
            reflected = 1f;
            if (echoCooldown > 0 || finishing) return;
            echoCooldown = 1.73f;
            Play("echo0",.16f,3,Position(point));
        }

        internal void Movement(DuelFighter left, DuelFighter right, float delta)
        {
            if (finishing) return;
            Follow(left,ref playerSounds,delta);
            Follow(right,ref demonSounds,delta);
        }

        private void Follow(DuelFighter actor, ref Footwork feet, float dt)
        {
            Vector3 at = actor.transform.position;
            Vector3 distance = at-feet.Last;
            distance.y = 0;
            feet.Last = at;
            if (!feet.Bound)
            {
                feet.Bound = true;
                feet.Airborne = actor.IsAirborne;
                feet.Travel = .26f;
                feet.Version = -1;
                distance = default;
            }
            if (feet.Version != actor.ActionVersion)
            {
                feet.Version = actor.ActionVersion;
                var action = actor.CurrentAction;
                if (actor.Phase == FighterPhase.Dodge)
                    Play("evade0",.161f,2,Position(at),Pitch(.076f));
                else if (action != null && action.Action == DuelAction.BlinkStrike)
                    Play("rush0",.205f,2,Position(at),Pitch(.062f));
                else if (action != null && action.Action == DuelAction.Jump)
                    Play("jump0",.135f,1,Position(at),Pitch(.071f));
            }
            if (feet.Airborne && !actor.IsAirborne)
            {
                Play(feet.Sole%3 == 0 ? "land0" : feet.Sole%3 == 1 ? "land1" : "land2",
                    dip > .3f ? .074f : .136f, 1, Position(at), Pitch(.075f));
                feet.Rest = .21f;
                feet.Travel = 0;
            }
            feet.Airborne = actor.IsAirborne;
            feet.Rest -= dt;
            if (actor.IsAirborne || actor.Phase != FighterPhase.Ready ||
                distance.sqrMagnitude > .52f || distance.sqrMagnitude < .000012f)
            {
                feet.Travel = Mathf.MoveTowards(feet.Travel,0f,dt*1.78f);
                return;
            }
            feet.Travel += distance.magnitude;
            float stride = actor.Sprinting ? 1.51f : actor.Running ? 1.04f : .56f;
            if (feet.Travel < stride || feet.Rest > 0f) return;
            feet.Travel = 0;
            feet.Rest = actor.Running ? .174f : .262f;
            int n = ++feet.Sole%3;
            string clip = actor.Running ? n==0 ? "sole0" : n==1 ? "sole1" : "sole2" :
                n==0 ? "scuff0" : n==1 ? "scuff1" : "scuff2";
            Play(clip,actor.Sprinting ? .117f : actor.Running ? .085f : .051f,0,Position(at),Pitch(.084f));
        }

        // Playback has no live attacks. Read only the recorded events traversed at play speed.
        // Manual seeking, scrubbing and jumping to an example remain silent.
        internal void Replay(DuelFilm.Frame before, DuelFilm.Frame sample)
        {
            if (sample.learnedFrom > 0 && sample.learnedFrom != before.learnedFrom)
                Answer(sample.right.position);
            ReplayStrike(sample.hitLeft,sample.right.position,before.hpRight,sample.hpRight,true);
            ReplayStrike(sample.hitRight,sample.left.position,before.hpLeft,sample.hpLeft,false);
        }

        internal void ReplayStrike(StrikeResult hit, Vector3 point, int was, int now, bool playerWins)
        {
            if (hit == StrikeResult.None) return;
            if (hit == StrikeResult.Dodged) { Dodge(point); return; }
            if (hit == StrikeResult.Miss) { Play("glove0",.14f,1,Position(point)); return; }
            var cue = hit switch
            {
                StrikeResult.Guarded => ImpactCue.Guard,
                StrikeResult.Mikiri => ImpactCue.Mikiri,
                StrikeResult.Parried => ImpactCue.Parry,
                _ => was-now >= 24 ? ImpactCue.Heavy : ImpactCue.Light
            };
            Contact(point,cue,false,false,false,was > 0 && now <= 0, playerWins);
        }
    }
}
