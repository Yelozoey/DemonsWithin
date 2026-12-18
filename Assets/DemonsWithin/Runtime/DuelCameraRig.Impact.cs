using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelCameraRig
    {
        private float impactStrength = .72f;
        private float elapsedImpact, impulse, span;
        private Vector3 travel;
        private DuelFighter victor;
        private Vector3 curtainView;
        private float curtainSide;
        private Animator fallenVisual;
        private float revealDistance, revealSpeed;
        internal bool ResultOnLeft => locked && victor != null && impactStrength > .35f && curtainSide < 0f;

        private void ClearImpact()
        {
            impulse = span = elapsedImpact = 0f;
            travel = Vector3.zero;
            curtainSide = 0f;
            curtainView = Vector3.zero;
            fallenVisual = null;
            revealDistance = revealSpeed = 0f;
            victor = null;
        }

        internal void Impact(DuelFighter source, DuelFighter target, ImpactCue cue, bool lift, bool slam, bool final)
        {
            float power = final ? 1.35f : slam || cue == ImpactCue.Break ? 1.05f :
                lift || cue is ImpactCue.Mikiri or ImpactCue.Parry ? .86f :
                cue == ImpactCue.Heavy ? .68f : cue == ImpactCue.Guard ? .21f : .34f;
            // A trade is one accent. Resolve both fighters before choosing the closing composition.
            if (elapsedImpact <= 0f && power < impulse) return;
            victor = final ? source : null;
            if (final)
            {
                fallenVisual = target.GetComponent<FighterPresentation>()?.VisualAnimator;
                revealDistance = revealSpeed = 0f;
            }
            curtainSide = 0f;
            if (lift && !final && target.IsAirborne) liftClock = .56f;
            else if (final || slam) liftClock = 0f;
            impulse = power;
            span = .145f + .135f * power;
            elapsedImpact = 0f;
            travel = Vector3.ProjectOnPlane(target.transform.position - source.transform.position, Vector3.up).normalized;
            if (cue is ImpactCue.Mikiri or ImpactCue.Parry) travel *= -1f;
            travel += Vector3.up * (lift ? 1.25f : slam ? -1.4f : .18f);
        }

        private void AdvanceImpact(float dt)
        {
            if (impulse <= 0f && victor == null) return;
            elapsedImpact += dt;
            if (elapsedImpact >= span) impulse = 0f;
            if (victor != null && victor.Health <= 0) victor = null;
        }

        private void ComposeImpact(bool duel, ref Vector3 pivot, ref Vector3 desired)
        {
            if (impactStrength <= 0f || (impulse <= 0f && victor == null)) return;
            Vector3 arm = desired - pivot;
            if (arm.sqrMagnitude < .1f) return;
            if (impulse > 0f)
            {
                // Closed-form displacement returns to zero. Neither the tracking filter nor the
                // steering direction consumes shake, even when several hits land close together.
                float t = Mathf.Clamp01(elapsedImpact / span);
                float kick = Mathf.Sin(t * Mathf.PI * 2f) * (1f - t) * (1f - t) * impulse * impactStrength;
                Vector3 push = travel * (.092f * kick);
                pivot += push;
                desired += push - arm.normalized * (.39f * kick);
            }

            if (victor == null || !duel || !locked) return;
            float tClose = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.2f, 2.2f, elapsedImpact)) *
                Mathf.Clamp01(impactStrength * 1.42f);
            Vector3 line = Vector3.ProjectOnPlane(arm, Vector3.up).normalized;
            if (line.sqrMagnitude < .01f) return;
            var defeated = victor == player ? opponent : player;
            Vector3 at = victor.GetRenderPose().position;
            Vector3 fight = FlatDirection(defeated.GetRenderPose().position - at, victor.transform.forward);
            if (curtainSide == 0f)
            {
                curtainSide = Vector3.Dot(Vector3.Cross(line, Vector3.up), fight) < 0f ? -1f : 1f;
                curtainView = Quaternion.AngleAxis(78f * curtainSide, Vector3.up) * fight;
            }
            else if (elapsedImpact < 1.35f)
                curtainView = Vector3.Slerp(curtainView, Quaternion.AngleAxis(78f * curtainSide, Vector3.up) * fight,
                    1f - Mathf.Exp(-6f * Time.deltaTime)).normalized;
            // Avoid crossing the axis of action in a close-up. Slide in front of the
            // winner's shoulder and leave room on the other side for the recap.
            Vector3 direction = Vector3.Slerp(line, curtainView, tClose).normalized;
            Vector3 right = Vector3.Cross(direction, Vector3.up);
            float height = Mathf.Tan(duelVerticalFov * .5f * Mathf.Deg2Rad);
            float reach = Mathf.Clamp(1.48f / height, 2.55f, 7.4f);
            float aspect = brain.OutputCamera != null ? brain.OutputCamera.aspect : 16f/9f;
            Vector3 close = at + Vector3.up * .80f;
            // Measure the silhouette only for the closing shot. No animated joint is
            // coupled to gameplay steering, tracking or hit tests.
            if (fallenVisual != null && fallenVisual.isHuman && elapsedImpact >= .46f)
            {
                Vector3 back = (curtainView + Vector3.up * .16f).normalized;
                Vector3 across = Vector3.Cross(curtainView, Vector3.up);
                Vector3 vertical = Vector3.Cross(across, back);
                void Include(HumanBodyBones joint)
                {
                    Transform bone = fallenVisual.GetBoneTransform(joint);
                    if (!bone) return;
                    Vector3 q = bone.position - close;
                    float z = Vector3.Dot(q, back);
                    float y = (Mathf.Abs(Vector3.Dot(q, vertical)) + .17f) / (.85f * height) + z;
                    float x = (Vector3.Dot(q, across) * curtainSide + .21f) / (aspect * height);
                    reach = Mathf.Max(reach, Mathf.Max(y, (x + .89f * z) / 1.31f));
                }
                Include(HumanBodyBones.Head);
                Include(HumanBodyBones.Hips);
                Include(HumanBodyBones.LeftFoot);
                Include(HumanBodyBones.RightFoot);
                Include(HumanBodyBones.LeftHand);
                Include(HumanBodyBones.RightHand);
            }
            if (revealDistance <= 0f) revealDistance = reach;
            reach = revealDistance = Mathf.SmoothDamp(revealDistance, Mathf.Min(reach, 9f), ref revealSpeed,
                .25f, 6f, Time.deltaTime);
            close += right * (curtainSide * reach * height * aspect * .42f);
            Vector3 drift = desired - pivot;
            pivot = Vector3.Lerp(pivot, close, tClose);
            desired = pivot + direction * Mathf.Lerp(Vector3.ProjectOnPlane(drift, Vector3.up).magnitude, reach, tClose)
                + Vector3.up * Mathf.Lerp(drift.y, .16f * reach, tClose);
        }
    }
}
