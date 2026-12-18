using System.Collections.Generic;
using RollshadePlain;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelCombatEffects
    {
        private const string WindResources = "AttackWind/";
        private readonly Dictionary<DuelFighter, PlainFxEmitter> emitters = new(2);
        private readonly List<(DuelFighter Fighter, StrikeWind Wind, int Version, DuelStyleEffects.Form Form, int Strike)> pendingSwings = new(2);
        private DuelStyleEffects styleEffects;
        private PlainMove strike, kick, uppercut, heel;

        private void BindWind(DuelFighter player, DuelFighter opponent)
        {
            var prefab = Resources.Load<GameObject>(WindResources + "Plain Combat FX")?.GetComponent<PlainFxEmitter>();
            strike = Resources.Load<PlainMove>(WindResources + "Strike");
            kick = Resources.Load<PlainMove>(WindResources + "Kick");
            uppercut = Resources.Load<PlainMove>(WindResources + "Uppercut");
            heel = Resources.Load<PlainMove>(WindResources + "Heel");
            if (prefab == null || strike == null || kick == null || uppercut == null || heel == null)
            {
                Debug.LogError("The Rollshade Plain combat prefab or move profiles are missing.", this);
                return;
            }
            styleEffects = DuelStyleEffects.Create(transform, view);
            Attach(player);
            Attach(opponent);

            void Attach(DuelFighter fighter)
            {
                if (fighter == null)
                    return;
                PlainFxEmitter emitter = Instantiate(prefab, transform);
                emitter.name = $"Rollshade Plain — {fighter.name}";
                emitter.BeginCast();
                emitters.Add(fighter, emitter);
                fighter.SwingReached += QueueSwing;
                if (Sound != null) fighter.SwingSoundReached += SwingSound;
            }
        }

        private PlainMove WindProfile(StrikeWind wind) => wind switch
        {
            StrikeWind.Kick => kick,
            StrikeWind.Heel => heel,
            StrikeWind.RisingFist => uppercut,
            _ => strike
        };

        private void SwingSound(DuelFighter fighter, DuelActionAsset move)
        {
            if (isActiveAndEnabled) Sound?.Swing(fighter, move, styleEffects?.Resolve(fighter, move) ?? default);
        }

        private void QueueSwing(DuelFighter fighter, DuelActionAsset move)
        {
            StrikeWind wind = move.ResolveWind();
            if (isActiveAndEnabled && wind != StrikeWind.Off)
            {
                var form = styleEffects?.Resolve(fighter, move) ?? default;
                pendingSwings.Add((fighter, wind, fighter.ActionVersion, form,
                    move.StrikeIndexAt(fighter.ActionFrame)));
            }
        }

        internal void WithdrawSwing(DuelFighter actor, int version, int strike, StrikeResult result)
        {
            // A fixed step may both cross the wind marker and resolve a
            // defence before LateUpdate. Do not draw a fresh attack on top.
            for (int i=pendingSwings.Count-1; i>=0; --i)
            {
                var queued = pendingSwings[i];
                if (queued.Fighter == actor && queued.Version == version && queued.Strike == strike)
                    pendingSwings.RemoveAt(i);
            }
            styleEffects?.Dissipate(actor, version, strike, result);
        }

        private void ShowPendingSwings()
        {
            foreach (var (fighter, wind, version, form, index) in pendingSwings)
            {
                if (fighter.ActionVersion != version || !emitters.TryGetValue(fighter, out PlainFxEmitter emitter))
                    continue;

                Pose pose = fighter.GetRenderPose();
                Vector3 forward = pose.rotation * Vector3.forward;
                Vector3 right = pose.rotation * Vector3.right;
                PlainMove profile = WindProfile(wind);
                bool usesFoot = wind is StrikeWind.Kick or StrikeWind.Heel;
                Vector3 end = pose.position + forward * .80f;
                Vector3 origin = pose.position;
                int side = 1;
                if (TryStrikeLimb(fighter, usesFoot, forward, out Vector3 limb))
                {
                    float height = wind == StrikeWind.Kick ? profile.kickHeight : 1.20f;
                    origin.y = limb.y - height;
                    end = limb;
                    side = Vector3.Dot(limb - pose.position, right) >= 0f ? -1 : 1;
                }
                if (form != DuelStyleEffects.Form.None)
                {
                    styleEffects.Swing(form, fighter, pose, end, wind, index);
                    continue;
                }
                emitter.Swing(profile, Beat(profile, PlainCueKind.Swing, PlainHitRole.First, side), origin, end, forward,
                    Vector3.Distance(origin, end));
            }
            pendingSwings.Clear();
            foreach (PlainFxEmitter emitter in emitters.Values)
                emitter.Advance(Time.deltaTime);
        }

        private void PlayStrikeImpact(DuelFighter attacker, CharacterController target, DuelActionAsset move,
            ImpactCue cue, Vector3 contact, Vector3 origin, int strikeIndex)
        {
            if (styleEffects != null && styleEffects.Impact(attacker, move, contact, origin, cue == ImpactCue.Heavy, strikeIndex))
                return;
            if (!emitters.TryGetValue(attacker, out PlainFxEmitter emitter))
                return;
            PlainMove profile = WindProfile(move.ResolveWind());
            PlainHitRole role = cue == ImpactCue.Heavy ? PlainHitRole.Final : PlainHitRole.First;
            Vector3 forward = attacker.transform.forward;
            Vector3 push = profile.id switch
            {
                PlainMoveId.Uppercut => Vector3.up,
                PlainMoveId.Heel => Vector3.down,
                PlainMoveId.Kick => (forward + attacker.transform.right * .72f).normalized,
                _ => forward
            };
            float floor = contact.y - target.height * .5f;
            if (Physics.Raycast(contact + Vector3.up * .05f, Vector3.down, out RaycastHit surface, 20f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                surface.normal.y > .5f && surface.collider is not CharacterController)
                floor = surface.point.y;
            var hit = new PlainHit(profile.id, target, contact, push, profile.power, role, 0f, 0);
            emitter.Impact(profile, Beat(profile, PlainCueKind.Hit, role, 1), hit, forward, target.bounds, floor);
        }

        private static PlainBeat Beat(PlainMove profile, PlainCueKind cue, PlainHitRole role, int side) =>
            new(0f, cue, role, PlainPush.Forward, profile.power, profile.size * .82f, .56f, side);

        internal static bool TryStrikeLimb(DuelFighter fighter, bool foot, Vector3 forward, out Vector3 position)
        {
            position = default;
            Animator animator = fighter.GetComponent<FighterPresentation>()?.VisualAnimator;
            if (animator == null || !animator.isHuman)
                return false;
            Transform left = animator.GetBoneTransform(foot ? HumanBodyBones.LeftFoot : HumanBodyBones.LeftHand);
            Transform right = animator.GetBoneTransform(foot ? HumanBodyBones.RightFoot : HumanBodyBones.RightHand);
            if (left == null || right == null)
                return false;
            Vector3 scoreAxis = forward + Vector3.up * (foot ? .85f : .15f);
            position = Vector3.Dot(left.position - right.position, scoreAxis) > 0f ? left.position : right.position;
            return true;
        }

        private void ClearWind()
        {
            contacts.Clear();
            pendingSwings.Clear();
            styleEffects?.Clear();
            foreach (PlainFxEmitter emitter in emitters.Values)
                emitter.BeginCast();
        }

        private void ReleaseWind()
        {
            styleEffects?.Release();
            foreach (DuelFighter fighter in emitters.Keys)
                if (fighter != null)
                {
                    fighter.SwingReached -= QueueSwing;
                    fighter.SwingSoundReached -= SwingSound;
                }
        }
    }
}
