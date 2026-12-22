using System;
using Unity.Cinemachine;
using UnityEngine;

namespace DemonsWithin
{
    [DisallowMultipleComponent]
    public sealed partial class DuelCameraRig : MonoBehaviour
    {
        [Serializable]
        public struct FovSettings
        {
            public float Free, Sprint, Locked, Response, ModeBlend, Impact;
        }

        private const string FovPrefs = "DemonsWithin.CameraFov.v2";
        private const string PreviousFovPrefs = "DemonsWithin.CameraFov.v1";
        private const float FovReduction = 4f;
        [SerializeField] private LayerMask obstructions = 1 << 0;
        private readonly RaycastHit[] cameraHits = new RaycastHit[24];
        private readonly System.Collections.Generic.Dictionary<Collider, bool> invisibleEdges = new();
        [SerializeField, Range(0.03f, 1f)] private float sensitivity = 0.15f;
        [SerializeField, Min(1f)] private float freeDistance = 4.4f;
        [SerializeField, Min(1f)] private float duelDistance = 4.0f;
        [SerializeField, Range(0f, 1.5f)] private float lockedLateralScale = .64f;
        [SerializeField, Range(.1f, 1.5f)] private float lockedDepthScale = .98f;
        [SerializeField, Min(0f)] private float blendTime = 0.35f;
        [SerializeField, Range(25f, 85f)] private float freeVerticalFov = 44f;
        [SerializeField, Range(25f, 85f)] private float runVerticalFov = 50f;
        [SerializeField, Range(25f, 85f)] private float duelVerticalFov = 47f;
        [SerializeField, Range(.5f, 18f)] private float fovResponse = 5.7f;

        private CinemachineBrain brain;
        private CinemachineCamera freeCamera;
        private CinemachineCamera duelCamera;
        private DuelFighter player;
        private DuelFighter opponent;
        private Vector3 duelLine;
        private Vector3 freeFocus;
        private Vector3 duelFocus;
        private Vector3 focusVelocity, trackedGap, gapVelocity;
        private float yawVelocity, armVelocity, framingRange, rangeVelocity;
        private float yaw;
        private float pitch;
        private float side = 1f;
        private float armLength, airBlend, orbitOffset, closeAngle;
        private float lastYawSign = 1f;
        private Vector3 shotForward;
        private float previousCenter, riseSpeed, liftClock;
        private bool locked, spectating;
        private FovSettings defaults;

        public Vector3 MovementForward
        {
            get
            {
                Vector3 orbitForward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                return locked ? FlatDirection(transform.forward, orbitForward) : orbitForward;
            }
        }
        public bool Locked => locked;
        public bool LockRequested { get; private set; }
        private bool SprintView => player.Sprinting && player.CanAct;
        public FovSettings Settings => new()
        {
            Free = freeVerticalFov, Sprint = runVerticalFov, Locked = duelVerticalFov,
            Response = fovResponse, ModeBlend = blendTime, Impact = impactStrength
        };
        public float OutputFov => brain != null && brain.OutputCamera != null ? brain.OutputCamera.fieldOfView : freeVerticalFov;

        public void SetFovSettings(FovSettings settings)
        {
            freeVerticalFov = InRange(settings.Free, defaults.Free, 25f, 85f);
            runVerticalFov = InRange(settings.Sprint, defaults.Sprint, 25f, 85f);
            duelVerticalFov = InRange(settings.Locked, defaults.Locked, 25f, 85f);
            fovResponse = InRange(settings.Response, defaults.Response, .5f, 18f);
            blendTime = InRange(settings.ModeBlend, defaults.ModeBlend, 0f, 1.5f);
            impactStrength = InRange(settings.Impact, defaults.Impact, 0f, 1f);
            UpdateBrainBlend();
        }

        public void RestoreFovDefaults() => SetFovSettings(defaults);

        public void SaveFovSettings()
        {
            PlayerPrefs.SetString(FovPrefs, JsonUtility.ToJson(Settings));
            PlayerPrefs.Save();
        }

        public void Bind(DuelFighter player, DuelFighter opponent)
        {
            this.player = player;
            this.opponent = opponent;
            defaults = Settings;
            if (!TryGetComponent(out brain))
                brain = gameObject.AddComponent<CinemachineBrain>();
            brain.UpdateMethod = CinemachineBrain.UpdateMethods.ManualUpdate;
            UpdateBrainBlend();
            LoadFovSettings();
            CacheColumns();
            freeCamera = CreateCamera("Free Orbit", freeVerticalFov);
            duelCamera = CreateCamera("Duel Framing", duelVerticalFov);
            ResetRig();
        }

        // The ring has collision for the fighters, but the open colonnade
        // has no solid wall. Hide only a column between this shot and a fighter.
        private sealed class Column
        {
            public Bounds Bounds;
            public Renderer[] Parts;
            public bool Hidden;
        }
        private readonly System.Collections.Generic.List<Column> columns = new();
        private Camera outputCamera;

        private void CacheColumns()
        {
            outputCamera = GetComponent<Camera>();
            if (outputCamera == null || columns.Count != 0) return;
            foreach (var root in gameObject.scene.GetRootGameObjects())
            foreach (var item in root.GetComponentsInChildren<Transform>(false))
            {
                string label = item.name;
                if (label.Length != 9 || !label.StartsWith("Column ", StringComparison.Ordinal) ||
                    !char.IsDigit(label[7]) || !char.IsDigit(label[8])) continue;
                var parts = Array.FindAll(item.GetComponentsInChildren<Renderer>(false), p => !p.forceRenderingOff);
                if (parts.Length == 0) continue;
                var bounds = parts[0].bounds;
                for (int i = 1; i < parts.Length; ++i) bounds.Encapsulate(parts[i].bounds);
                columns.Add(new Column { Parts = parts, Bounds = bounds });
            }
        }

        private void OnEnable()
        {
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += BeforeShot;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering += AfterShot;
        }

        private void OnDisable()
        {
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= BeforeShot;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering -= AfterShot;
            RestoreColumns();
        }

        private void BeforeShot(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
        {
            if (camera != outputCamera || columns.Count == 0 || !player || !opponent) return;
            Vector3 eye = camera.transform.position;
            Vector3 a = player.GetRenderPose().position + Vector3.up;
            Vector3 b = opponent.GetRenderPose().position + Vector3.up;
            foreach (var column in columns)
            {
                var bounds = column.Bounds;
                bounds.Expand(1.15f);
                if (!Blocks(a) && !Blocks(b) && !Blocks((a + b) * .5f)) continue;
                column.Hidden = true;
                foreach (var part in column.Parts) if (part) part.forceRenderingOff = true;
                bool Blocks(Vector3 point) => bounds.IntersectRay(new Ray(eye, point - eye), out float hit) &&
                    hit < (point - eye).magnitude - .15f;
            }
        }

        private void AfterShot(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
        {
            if (camera == outputCamera) RestoreColumns();
        }

        private void RestoreColumns()
        {
            foreach (var column in columns)
            {
                if (!column.Hidden) continue;
                foreach (var part in column.Parts) if (part) part.forceRenderingOff = false;
                column.Hidden = false;
            }
        }

        private void LoadFovSettings()
        {
            bool migrate = !PlayerPrefs.HasKey(FovPrefs);
            string saved = PlayerPrefs.GetString(migrate ? PreviousFovPrefs : FovPrefs);
            if (string.IsNullOrEmpty(saved))
                return;

            try
            {
                FovSettings stored = JsonUtility.FromJson<FovSettings>(saved);
                if (!saved.Contains("\"Impact\"")) stored.Impact = defaults.Impact;
                if (!(stored.Free >= 25f && stored.Sprint >= 25f && stored.Locked >= 25f && stored.Response >= .5f))
                    return;
                if (migrate)
                {
                    stored.Free -= FovReduction;
                    stored.Sprint -= FovReduction;
                    stored.Locked -= FovReduction;
                }
                SetFovSettings(stored);
                if (migrate)
                    SaveFovSettings();
            }
            catch (ArgumentException) { RestoreFovDefaults(); }
        }

        public void ResetRig()
        {
            ClearImpact();
            focusVelocity = trackedGap = gapVelocity = Vector3.zero;
            yawVelocity = armVelocity = framingRange = rangeVelocity = 0f;
            yaw = player.transform.eulerAngles.y;
            pitch = 17f;
            LockRequested = locked = true;
            side = lastYawSign = 1f;
            armLength = airBlend = orbitOffset = closeAngle = liftClock = 0f;
            shotForward = Vector3.zero;
            Vector3 first = player.transform.position;
            Vector3 second = opponent.transform.position;
            freeFocus = first + Vector3.up * 1.25f;
            duelFocus = (first + second) * 0.5f + Vector3.up * 1.10f;
            duelLine = FlatDirection(second - first, MovementForward);
            freeCamera.Lens.FieldOfView = freeVerticalFov;
            duelCamera.Lens.FieldOfView = duelVerticalFov;
            UpdatePose(1f);
        }

        public void SetLocked(bool value)
        {
            LockRequested = value;
            RefreshLockView();
        }

        internal void SetSpectating()
        {
            spectating = true;
            ResetRig();
        }

        internal void RefreshLockView()
        {
            bool value = spectating || LockRequested;
            if (value == locked)
                return;
            if (value)
            {
                Vector3 first = player.transform.position;
                Vector3 second = opponent.transform.position;
                duelLine = FlatDirection(second - first, MovementForward);
                Vector3 right = Vector3.Cross(Vector3.up, duelLine);
                side = Vector3.Dot(transform.position - first, right) < -0.1f ? -1f : 1f;
                orbitOffset = 0f;
                armLength = 0f;
                duelFocus = (first + second) * 0.5f + Vector3.up * 1.10f;
            }
            else
            {
                Vector3 sight = FlatDirection(transform.forward, MovementForward);
                yaw = Quaternion.LookRotation(sight).eulerAngles.y;
            }

            locked = value;
        }

        public void Look(Vector2 mouseDelta)
        {
            if (locked)
            {
                if (!spectating)
                    orbitOffset = Mathf.Clamp(orbitOffset + mouseDelta.x * sensitivity, -32f, 32f);
                return;
            }
            yaw += mouseDelta.x * sensitivity;
            pitch = Mathf.Clamp(pitch - mouseDelta.y * sensitivity, -5f, 50f);
        }

        private void LateUpdate()
        {
            if (brain == null)
                return;
            RefreshLockView();
            AdvanceImpact(Time.deltaTime);
            UpdatePose(1f - Mathf.Exp(-9f * Time.deltaTime));
            UpdateFov(Time.deltaTime);
            brain.ManualUpdate();
            transform.rotation = Quaternion.LookRotation(transform.forward, Vector3.up);
        }

        private void UpdatePose(float blend)
        {
            Vector3 first = player.GetRenderPose().position;
            Vector3 second = opponent.GetRenderPose().position;
            Vector3 playerChest = first + Vector3.up * 1.25f;
            freeFocus = Vector3.Lerp(freeFocus, playerChest, blend);
            Quaternion orbit = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 shoulder = Quaternion.Euler(0f, yaw, 0f) * Vector3.right * 0.70f;
            Pose(freeCamera, freeFocus, freeFocus - orbit * Vector3.forward * freeDistance + shoulder);

            Vector3 separation = second - first;
            Vector3 line = FlatDirection(separation, duelLine);
            if (spectating && Vector3.Dot(line, duelLine) < 0f)
                line = -line;
            Vector3 desired;
            float aspect = brain.OutputCamera != null ? brain.OutputCamera.aspect : 16f / 9f;
            if (spectating)
            {
                duelLine = Vector3.Slerp(duelLine, line, blend);
                Vector3 lateral = Vector3.Cross(Vector3.up, duelLine) * side;
                duelFocus = Vector3.Lerp(duelFocus, (first + second) * .5f + Vector3.up * 1.1f, blend);
                float horizontalTangent = Mathf.Tan(duelVerticalFov * .5f * Mathf.Deg2Rad) * Mathf.Max(.35f, aspect);
                float framing = Mathf.Max(4.3f, (separation.magnitude + 2f) * .5f / horizontalTangent);
                desired = duelFocus + lateral * framing - duelLine * .7f + Vector3.up * (framing * .32f);
            }
            else
                desired = TrackDuel(first, second, aspect, Time.deltaTime, blend >= .9999f);
            Pose(duelCamera, duelFocus, desired);

            freeCamera.Priority = locked ? 10 : 20;
            duelCamera.Priority = locked ? 20 : 10;
        }

        // Keep the camera on the same side of the room through a crossover. Either
        // shoulder may cover the fight. Hysteresis avoids changing sides on a short lunge.
        private Vector3 FrameAxis(Vector3 gap, float range, float angle, float dt, bool snap)
        {
            Vector3 line = gap.normalized;
            if (snap || shotForward.sqrMagnitude < .01f)
            {
                if (range > .25f) duelLine = line;
                return shotForward = Quaternion.AngleAxis(-side * angle + orbitOffset, Vector3.up) * duelLine;
            }
            if (victor != null && impactStrength > .35f && locked) return shotForward;
            if (range > .45f)
            {
                // Follow the recent bearing through a tight orbit. No movement intent
                // is sampled. Avoid extrapolating a crossover through zero distance.
                float angularSpeed = Vector3.Dot(Vector3.Cross(Vector3.up,line),gapVelocity) /
                    Mathf.Max(.68f,range) * Mathf.Rad2Deg;
                float lead = Mathf.Clamp(angularSpeed * .124f,-12f,12f) *
                    Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(.45f,.77f,range));
                duelLine = Quaternion.AngleAxis(lead, Vector3.up) * line;
            }
            Vector3 Axis(float shoulder) =>
                Quaternion.AngleAxis(-shoulder * angle + orbitOffset, Vector3.up) * duelLine;
            float turn = Vector3.SignedAngle(shotForward, Axis(side), Vector3.up);
            if (range < 3.6f && Mathf.Abs(orbitOffset) < 6f && Mathf.Abs(turn) > 94f)
            {
                float other = Vector3.SignedAngle(shotForward, Axis(-side), Vector3.up);
                if (Mathf.Abs(other) + 44f < Mathf.Abs(turn))
                {
                    side = -side;
                    turn = other;
                    yawVelocity = 0f;
                }
            }
            if (Mathf.Abs(turn) > 170f) turn = lastYawSign * Mathf.Abs(turn);
            else if (Mathf.Abs(turn) > 4f) lastYawSign = Mathf.Sign(turn);
            float outside = Mathf.Sign(turn) * Mathf.Max(0f, Mathf.Abs(turn) - 3.1f);
            float limit = Mathf.Lerp(98f, 68f, airBlend);
            float change = Mathf.SmoothDamp(0f, outside, ref yawVelocity, .185f, limit, dt);
            change = Mathf.Clamp(change, -limit * dt, limit * dt);
            return shotForward = (Quaternion.AngleAxis(change, Vector3.up) * shotForward).normalized;
        }

        // Give a confirmed lift some headroom during hit stop. Estimate vertical speed
        // from rendered positions, independent of foot sway and the attack clip.
        private void TrackHeight(float y, float dt, bool snap, bool air)
        {
            if (snap || dt <= .00001f)
            {
                if (!snap) return;
                previousCenter = y;
                duelFocus.y = y;
                riseSpeed = focusVelocity.y = 0f;
                return;
            }
            float speed = Mathf.Clamp((y - previousCenter) / dt, -13f, 16f);
            previousCenter = y;
            riseSpeed = Mathf.Lerp(riseSpeed, speed, 1f - Mathf.Exp(-32f * dt));
            liftClock = Mathf.Max(0f, liftClock - dt);
            bool follow = air || airBlend > .23f || liftClock > 0;
            float rise = .35f * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.08f, .37f, liftClock));
            float lead = Mathf.Clamp(riseSpeed * .052f, -.44f, .68f);
            if (!follow && Mathf.Abs(duelFocus.y - y) < .14f)
            {
                focusVelocity.y = 0f;
                return;
            }
            float target = y + (follow ? rise + lead : 0f);
            duelFocus.y = Mathf.SmoothDamp(duelFocus.y, target, ref focusVelocity.y,
                follow ? riseSpeed > 0f ? .078f : .102f : .2f, 24f, dt);
            if (air) duelFocus.y = Mathf.Clamp(duelFocus.y, y - .46f, y + .54f);
        }

        private Vector3 TrackDuel(Vector3 a, Vector3 b, float aspect, float dt, bool snap)
        {
            // Filter the fight axis separately from the midpoint. Root motion at contact
            // must not act as a camera impulse or a momentary change of lens distance.
            Vector3 rawGap = Vector3.ProjectOnPlane(b - a, Vector3.up);
            snap |= armLength <= 0f;
            if (snap)
            {
                trackedGap = rawGap;
                framingRange = rawGap.magnitude;
                gapVelocity = focusVelocity = Vector3.zero;
                armVelocity = rangeVelocity = yawVelocity = 0f;
            }
            Vector3 gap = trackedGap = Vector3.SmoothDamp(trackedGap, rawGap, ref gapVelocity, .135f, 12f, dt);
            float range = gap.magnitude;
            bool air = player.IsAirborne || opponent.IsAirborne;
            airBlend = Mathf.Lerp(airBlend, air ? 1f : 0f, snap ? 1f : 1f - Mathf.Exp(-(air ? 7f : 4f) * dt));
            orbitOffset *= Mathf.Exp(-2.4f * dt);
            framingRange = Mathf.SmoothDamp(framingRange, range, ref rangeVelocity, .31f, 9f, dt);
            float spread = Mathf.InverseLerp(1.2f, 7f, framingRange);
            float shoulder = Mathf.Atan2(lockedLateralScale, lockedDepthScale) * Mathf.Rad2Deg;
            // Begin making room while the fighters are closing. Waiting for the
            // dolly spring would leave one silhouette behind the other at contact.
            float closing = Mathf.Clamp(-Vector3.Dot(gapVelocity,gap.normalized),0f,6.5f);
            float entrance = Mathf.Min(framingRange,range-closing*.21f);
            float near = 1f - Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(1.65f,4.55f,entrance));
            closeAngle = snap ? near : Mathf.MoveTowards(closeAngle,near,dt*(near > closeAngle ? 2.5f : 1.35f));
            float azimuth = Mathf.Lerp(Mathf.Lerp(shoulder+12f,shoulder-7f,spread),78f,closeAngle);
            Vector3 forward = FrameAxis(gap, range, azimuth, dt, snap);
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            forward = Quaternion.AngleAxis(Mathf.Lerp(15f, 7f, airBlend), right) * forward;
            Vector3 up = Vector3.Cross(forward, right);
            Vector3 focus = (a + b) * .5f + Vector3.up * 1.02f;
            TrackHeight(focus.y, dt, snap, air);
            float drift = air ? .17f : .235f;
            duelFocus.x = snap ? focus.x : Mathf.SmoothDamp(duelFocus.x, focus.x, ref focusVelocity.x, drift, 14f, dt);
            duelFocus.z = snap ? focus.z : Mathf.SmoothDamp(duelFocus.z, focus.z, ref focusVelocity.z, drift, 14f, dt);

            // Fit feet and head separately in camera space, including near-side perspective.
            float halfY = Mathf.Tan(duelVerticalFov * .5f * Mathf.Deg2Rad) * .81f;
            float halfX = halfY * Mathf.Max(.35f, aspect);
            float Fit(Vector3 feet)
            {
                Vector3 center = feet + Vector3.up * .96f - duelFocus;
                float x = (Mathf.Abs(Vector3.Dot(center, right)) + .58f) / halfX;
                float yFit = (Mathf.Abs(Vector3.Dot(center, up)) + 1.12f) / halfY;
                return Mathf.Max(x, yFit) - Vector3.Dot(center, forward) + .32f;
            }
            float fit = Mathf.Max(Fit(a), Fit(b));
            float wanted = Mathf.Max(fit, duelDistance + .7f - .32f * closeAngle + .48f * Mathf.Max(0, framingRange - 1.65f) +
                .35f * airBlend + (SprintView ? .55f : 0f));
            // Keep the lens still inside a small margin. Unequal push/pull damping
            // would otherwise ratchet outward on alternating foot contacts.
            if (!snap && armLength > 0f)
            {
                float excess = wanted - armLength;
                wanted = armLength + Mathf.Sign(excess) * Mathf.Max(0f, Mathf.Abs(excess) - .13f);
            }
            armLength = armLength <= 0f || snap ? wanted : Mathf.SmoothDamp(armLength, wanted,
                ref armVelocity, wanted > armLength ? .19f : .46f, 10f, dt);
            // Spend part of the framing margin on short lunges before moving the camera.
            armLength = Mathf.Max(armLength, fit - .68f);
            return duelFocus - forward * armLength;
        }

#if UNITY_EDITOR
        internal Pose SampleFlow(float aspect, float delta, bool snap)
        {
            Vector3 view = TrackDuel(player.transform.position, opponent.transform.position, aspect, delta, snap);
            return new Pose(view, Quaternion.LookRotation(duelFocus - view, Vector3.up));
        }
#endif

        private void UpdateFov(float delta)
        {
            float weight = 1f - Mathf.Exp(-fovResponse * delta);
            freeCamera.Lens.FieldOfView = Mathf.Lerp(freeCamera.Lens.FieldOfView,
                SprintView ? runVerticalFov : freeVerticalFov, weight);
            duelCamera.Lens.FieldOfView = duelVerticalFov;
        }

        private void UpdateBrainBlend()
        {
            if (brain != null)
                brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, blendTime);
        }

        private static float InRange(float candidate, float fallback, float min, float max) =>
            Mathf.Clamp(float.IsFinite(candidate) ? candidate : fallback, min, max);

        private void Pose(CinemachineCamera camera, Vector3 pivot, Vector3 desired)
        {
            ComposeImpact(camera == duelCamera, ref pivot, ref desired);
            Vector3 arm = desired - pivot;
            float distance = arm.magnitude;
            Vector3 direction = arm.normalized;
            int count = Physics.SphereCastNonAlloc(pivot, .18f, direction, cameraHits, distance,
                obstructions, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                // The arena's invisible ring constrains fighters only. Still check for
                // solid scenery behind it. NonAlloc hits are in no particular order.
                RaycastHit hit = cameraHits[i];
                Collider obstacle = hit.collider;
                if (!invisibleEdges.TryGetValue(obstacle, out bool edge))
                {
                    edge = obstacle is BoxCollider && obstacle.name.StartsWith("Boundary ", StringComparison.Ordinal)
                        && !obstacle.TryGetComponent<Renderer>(out _);
                    invisibleEdges.Add(obstacle, edge);
                }
                if (!edge) distance = Mathf.Min(distance, Mathf.Max(.35f, hit.distance - .12f));
            }
            desired = pivot + direction * distance;
            camera.transform.SetPositionAndRotation(desired, Quaternion.LookRotation(pivot - desired, Vector3.up));
        }

        private CinemachineCamera CreateCamera(string name, float fieldOfView)
        {
            var rig = new GameObject(name);
            // The Brain updates its own Transform, so the shots live beside the output camera.
            rig.transform.SetParent(transform.parent, false);
            var camera = rig.AddComponent<CinemachineCamera>();
            camera.Lens.FieldOfView = fieldOfView;
            camera.Lens.NearClipPlane = 0.08f;
            camera.StandbyUpdate = CinemachineVirtualCameraBase.StandbyUpdateMode.Always;
            return camera;
        }

        private void OnDestroy()
        {
            if (freeCamera != null)
                Destroy(freeCamera.gameObject);
            if (duelCamera != null)
                Destroy(duelCamera.gameObject);
        }

        private static Vector3 FlatDirection(Vector3 direction, Vector3 fallback)
        {
            Vector3 flat = Vector3.ProjectOnPlane(direction, Vector3.up);
            return flat.sqrMagnitude > 0.01f ? flat.normalized : fallback;
        }
    }
}
