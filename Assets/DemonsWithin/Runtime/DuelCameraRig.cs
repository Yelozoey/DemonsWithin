using System;
using Unity.Cinemachine;
using UnityEngine;

namespace DemonsWithin
{
    [DisallowMultipleComponent]
    public sealed class DuelCameraRig : MonoBehaviour
    {
        [Serializable]
        public struct FovSettings
        {
            public float Free, Sprint, Locked, Response, ModeBlend;
        }

        private const string FovPrefs = "DemonsWithin.CameraFov.v2";
        private const string PreviousFovPrefs = "DemonsWithin.CameraFov.v1";
        private const float FovReduction = 4f;
        [SerializeField] private LayerMask obstructions = 1 << 0;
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
        private float yaw;
        private float pitch;
        private float side = 1f;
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
            Response = fovResponse, ModeBlend = blendTime
        };
        public float OutputFov => brain != null && brain.OutputCamera != null ? brain.OutputCamera.fieldOfView : freeVerticalFov;

        public void SetFovSettings(FovSettings settings)
        {
            freeVerticalFov = InRange(settings.Free, defaults.Free, 25f, 85f);
            runVerticalFov = InRange(settings.Sprint, defaults.Sprint, 25f, 85f);
            duelVerticalFov = InRange(settings.Locked, defaults.Locked, 25f, 85f);
            fovResponse = InRange(settings.Response, defaults.Response, .5f, 18f);
            blendTime = InRange(settings.ModeBlend, defaults.ModeBlend, 0f, 1.5f);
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
            freeCamera = CreateCamera("Free Orbit", freeVerticalFov);
            duelCamera = CreateCamera("Duel Framing", duelVerticalFov);
            ResetRig();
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
            yaw = player.transform.eulerAngles.y;
            pitch = 17f;
            LockRequested = locked = spectating;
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
            bool value = spectating || (LockRequested && !SprintView);
            if (value == locked)
                return;
            if (value)
            {
                Vector3 first = player.transform.position;
                Vector3 second = opponent.transform.position;
                duelLine = FlatDirection(second - first, MovementForward);
                Vector3 right = Vector3.Cross(Vector3.up, duelLine);
                side = Vector3.Dot(transform.position - first, right) < -0.1f ? -1f : 1f;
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
                return;
            yaw += mouseDelta.x * sensitivity;
            pitch = Mathf.Clamp(pitch - mouseDelta.y * sensitivity, -5f, 50f);
        }

        private void LateUpdate()
        {
            if (brain == null)
                return;
            RefreshLockView();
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
            duelLine = Vector3.Slerp(duelLine, line, blend);
            Vector3 lateral = Vector3.Cross(Vector3.up, duelLine) * side;
            Vector3 center = Vector3.Lerp(first, second, spectating ? .5f : .46f) + Vector3.up * 1.10f;
            duelFocus = Vector3.Lerp(duelFocus, center, blend);
            float distance = duelDistance + Mathf.Clamp(separation.magnitude - 2f, 0f, 8f) * 0.75f;
            Vector3 desired = duelFocus + lateral * (distance * lockedLateralScale) -
                duelLine * (distance * lockedDepthScale) + Vector3.up * 1.65f;
            if (spectating)
            {
                float aspect = brain.OutputCamera != null ? brain.OutputCamera.aspect : 16f / 9f;
                float horizontalTangent = Mathf.Tan(duelVerticalFov * .5f * Mathf.Deg2Rad) * Mathf.Max(.35f, aspect);
                float framing = Mathf.Max(4.3f, (separation.magnitude + 2f) * .5f / horizontalTangent);
                desired = duelFocus + lateral * framing - duelLine * .7f + Vector3.up * (framing * .32f);
            }
            Pose(duelCamera, duelFocus, desired);

            freeCamera.Priority = locked ? 10 : 20;
            duelCamera.Priority = locked ? 20 : 10;
        }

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
            Vector3 arm = desired - pivot;
            if (Physics.SphereCast(pivot, 0.18f, arm.normalized, out RaycastHit hit, arm.magnitude,
                    obstructions, QueryTriggerInteraction.Ignore))
                desired = pivot + arm.normalized * Mathf.Max(0.35f, hit.distance - 0.12f);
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
