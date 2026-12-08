using System;
using System.Collections.Generic;
using UniVRM10;
using UnityEngine;

namespace DemonsWithin
{
    public sealed class DuelSkirtFit
    {
        private readonly Transform avatar;
        private readonly Transform hipsBone, leftHand, rightHand, leftFinger, rightFinger;
        private readonly float angle;
        private readonly List<(Transform anchor, Vector3 position, Quaternion rotation, Vector3 radial, float strength)> panels = new();
        private readonly List<(Transform bone, Vector3 rest, float side)> skirtJoints = new();
        private Vector3[] fittedJointPositions;
        private float weight;

        public DuelSkirtFit(Animator actor, float inwardAngle)
        {
            avatar = actor.transform;
            angle = inwardAngle;
            if (angle <= 0f || !actor.isHuman)
                return;

            hipsBone = actor.GetBoneTransform(HumanBodyBones.Hips);
            if (hipsBone == null)
                return;
            leftHand = actor.GetBoneTransform(HumanBodyBones.LeftHand);
            rightHand = actor.GetBoneTransform(HumanBodyBones.RightHand);
            leftFinger = actor.GetBoneTransform(HumanBodyBones.LeftMiddleDistal);
            rightFinger = actor.GetBoneTransform(HumanBodyBones.RightMiddleDistal);
            Vector3 hips = avatar.InverseTransformPoint(hipsBone.position);
            foreach (Transform bone in avatar.GetComponentsInChildren<Transform>(true))
            {
                bool side = bone.name.Contains("_SkirtSide0_", StringComparison.Ordinal);
                if (bone.parent == null || !bone.name.StartsWith("J_Sec_", StringComparison.Ordinal) ||
                    !bone.name.Contains("_Skirt", StringComparison.Ordinal))
                    continue;
                if (!(side || bone.name.Contains("_SkirtFront0_", StringComparison.Ordinal) ||
                    bone.name.Contains("_SkirtBack0_", StringComparison.Ordinal)))
                {
                    skirtJoints.Add((bone, bone.localPosition, bone.name.StartsWith("J_Sec_L_", StringComparison.Ordinal) ? -1f : 1f));
                    continue;
                }
                Vector3 radial = Vector3.ProjectOnPlane(avatar.InverseTransformPoint(bone.position) - hips, Vector3.up).normalized;
                panels.Add((bone, bone.localPosition, bone.localRotation, radial, side ? 1f : .55f));
            }
            fittedJointPositions = new Vector3[skirtJoints.Count];
        }

        public void FitBesideHands(bool staticPreview = false)
        {
            if (weight <= 0f || skirtJoints.Count == 0 || leftHand == null || rightHand == null)
                return;

            if (staticPreview)
            {
                // A sampled pose has no preceding wrist trajectory for the spring solver.
                float center = avatar.InverseTransformPoint(hipsBone.position).x;
                float width = Mathf.Min(angle * .003f, .075f) * weight;
                foreach (var (anchor, _, _, _, _) in panels)
                {
                    float side = avatar.InverseTransformPoint(anchor.position).x - center;
                    float inset = Mathf.Sign(side) * Mathf.Min(width, Mathf.Abs(side) * .75f);
                    anchor.localPosition -= anchor.parent.InverseTransformVector(avatar.TransformVector(Vector3.right * inset));
                }
                return;
            }

            Vector3 left = avatar.InverseTransformPoint(leftHand.position);
            Vector3 right = avatar.InverseTransformPoint(rightHand.position);
            Vector3 leftTip = leftFinger != null ? avatar.InverseTransformPoint(leftFinger.position) : left;
            Vector3 rightTip = rightFinger != null ? avatar.InverseTransformPoint(rightFinger.position) : right;
            for (int i = 0; i < skirtJoints.Count; i++)
            {
                var (bone, _, side) = skirtJoints[i];
                Vector3 start = side < 0f ? left : right;
                Vector3 tip = side < 0f ? leftTip : rightTip;
                Vector3 point = avatar.InverseTransformPoint(bone.position);
                Vector2 palm = new(tip.y - start.y, tip.z - start.z);
                Vector2 relative = new(point.y - start.y, point.z - start.z);
                float along = Mathf.Clamp01(Vector2.Dot(relative, palm) / Mathf.Max(.0001f, palm.sqrMagnitude));
                float distance = (relative - palm * along).magnitude;
                float influence = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.075f, .17f, distance));
                float palmEdge = Mathf.Lerp(start.x, tip.x, along) - side * .075f;
                float overlap = Mathf.Clamp((point.x - palmEdge) * side, 0f, .11f);
                point.x -= side * overlap * influence * weight;
                fittedJointPositions[i] = avatar.TransformPoint(point);
            }
            // Write absolute results in rig order so moving an upper joint does not double the correction lower down.
            for (int i = 0; i < skirtJoints.Count; i++)
                skirtJoints[i].bone.position = fittedJointPositions[i];
        }

        public void Apply(bool relaxed, float delta)
        {
            ApplyWeight(Mathf.MoveTowards(weight, relaxed ? 1f : 0f, 7f * delta));
        }

        public void ApplyWeight(float fraction)
        {
            weight = Mathf.Clamp01(fraction);
            foreach (var (bone, rest, _) in skirtJoints)
                bone.localPosition = rest;
            foreach (var (bone, position, rotation, radial, strength) in panels)
            {
                Vector3 localAxis = Vector3.Cross(radial, Vector3.up);
                Vector3 axis = bone.parent.InverseTransformDirection(avatar.TransformDirection(localAxis));
                float fit = weight * strength;
                // The narrow part of the dress beside the wrist needs clearance at the spring anchor too.
                Vector3 inset = avatar.TransformVector(radial * (Mathf.Min(angle * .002f, .045f) * fit));
                bone.localPosition = position - bone.parent.InverseTransformVector(inset);
                bone.localRotation = Quaternion.AngleAxis(-angle * fit, axis) * rotation;
            }
        }

        public static void AttachLimbCollisions(Animator actor, Vrm10Instance vrm)
        {
            if (vrm == null || !actor.isHuman)
                return;

            var skirts = vrm.SpringBone.Springs.FindAll(spring => spring.Joints.Count > 0 &&
                spring.Joints[0] != null && spring.Joints[0].name.Contains("_Skirt", StringComparison.Ordinal));
            if (skirts.Count == 0)
                return;

            var group = new GameObject("Skirt limb collision").AddComponent<VRM10SpringBoneColliderGroup>();
            group.transform.SetParent(vrm.transform, false);
            group.Name = "Skirt limbs";
            AddCapsule(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, .052f, .10f);
            AddCapsule(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, .052f, .10f);
            AddCapsule(HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleDistal, .054f, 0f);
            AddCapsule(HumanBodyBones.RightHand, HumanBodyBones.RightMiddleDistal, .054f, 0f);
            AddCapsule(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, .062f, .25f);
            AddCapsule(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, .062f, .25f);
            AddCapsule(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, .057f, 0f);
            AddCapsule(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, .057f, 0f);
            AddCapsule(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, .061f, 0f);
            AddCapsule(HumanBodyBones.RightFoot, HumanBodyBones.RightToes, .061f, 0f);

            // FighterPresentation binds this before UniVRM builds its runtime collider buffer.
            vrm.SpringBone.ColliderGroups.Add(group);
            foreach (var spring in skirts)
            {
                spring.ColliderGroups.Add(group);
                foreach (var joint in spring.Joints)
                    if (joint != null)
                        joint.m_jointRadius = Mathf.Max(joint.m_jointRadius, .023f);
            }

            void AddCapsule(HumanBodyBones start, HumanBodyBones end, float radius, float inset)
            {
                Transform joint = actor.GetBoneTransform(start);
                Transform tail = actor.GetBoneTransform(end);
                if (joint == null)
                    return;
                var capsule = joint.gameObject.AddComponent<VRM10SpringBoneCollider>();
                capsule.ColliderType = VRM10SpringBoneColliderTypes.Capsule;
                capsule.Tail = tail != null ? joint.InverseTransformPoint(tail.position) :
                    joint.InverseTransformVector(actor.transform.TransformVector(Vector3.forward * .09f));
                capsule.Offset = capsule.Tail * inset;
                capsule.Radius = radius;
                group.Colliders.Add(capsule);
            }
        }
    }
}
