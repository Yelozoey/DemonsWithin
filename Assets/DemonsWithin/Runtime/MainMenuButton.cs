using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DemonsWithin
{
    [AddComponentMenu("Demons Within/Main Menu Button")]
    public sealed class MainMenuButton : Button
    {
        private const float HoverDuration = .14f;
        private const float RestDuration = .12f;
        private static readonly Vector2 HoverOffset = new(9f, 0f);
        private static readonly Vector2 PressOffset = new(0f, -2f);

        [SerializeField] private RectTransform visual;
        [SerializeField] private CanvasGroup idle;
        [SerializeField] private CanvasGroup hover;
        [SerializeField] private CanvasGroup pressed;

        private bool pointerInside, pointerDown, keyboardFocus;
        private Vector2 origin, offsetFrom, offsetTo;
        private Vector3 weightsFrom, weightsTo;
        private float elapsed, duration, targetOpacity = 1f;
        private CanvasGroup entrance;
        private float revealTime;
        private Vector2 revealOffset;

        internal void Enter(int index)
        {
            if (entrance == null && !visual.TryGetComponent(out entrance))
                entrance = visual.gameObject.AddComponent<CanvasGroup>();
            revealTime = -.041f * index;
            AnimateEntrance(0f);
        }

        private void AnimateEntrance(float dt)
        {
            revealTime = Mathf.Min(revealTime + dt, .21f);
            float t = Mathf.Clamp01(revealTime / .21f);
            entrance.alpha = Mathf.SmoothStep(0f, 1f, t);
            Vector2 slide = new(-22f * Mathf.Pow(1f - t, 3f), 0f);
            visual.anchoredPosition += slide - revealOffset;
            revealOffset = slide;
        }

        protected override void Awake()
        {
            base.Awake();
            if (visual != null)
                origin = visual.anchoredPosition;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            DoStateTransition(currentSelectionState, true);
        }

        protected override void OnDisable()
        {
            pointerInside = pointerDown = keyboardFocus = false;
            base.OnDisable();
        }

        public override void OnPointerEnter(PointerEventData eventData)
        {
            pointerInside = true;
            base.OnPointerEnter(eventData);
        }

        public override void OnPointerExit(PointerEventData eventData)
        {
            pointerInside = false;
            base.OnPointerExit(eventData);
        }

        public override void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && IsInteractable())
            {
                pointerDown = true;
                keyboardFocus = false;
            }
            base.OnPointerDown(eventData);
        }

        public override void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
                pointerDown = false;
            base.OnPointerUp(eventData);
        }

        public override void OnSelect(BaseEventData eventData)
        {
            keyboardFocus = eventData is AxisEventData;
            base.OnSelect(eventData);
        }

        public override void OnDeselect(BaseEventData eventData)
        {
            keyboardFocus = false;
            base.OnDeselect(eventData);
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            if (visual == null || idle == null || hover == null || pressed == null)
                return;

            bool disabled = state == SelectionState.Disabled;
            bool held = !disabled && state == SelectionState.Pressed && (!pointerDown || pointerInside);
            bool highlighted = !disabled && !held && (pointerInside || keyboardFocus);
            Vector3 weights = held ? Vector3.forward : highlighted ? Vector3.up : Vector3.right;
            Vector2 offset = held ? PressOffset : highlighted ? HoverOffset : Vector2.zero;
            float opacity = disabled ? .52f : 1f;
            if (!instant && weights == weightsTo && offset == offsetTo && opacity == targetOpacity)
                return;

            weightsFrom = new Vector3(idle.alpha, hover.alpha, pressed.alpha);
            offsetFrom = visual.anchoredPosition - origin - revealOffset;
            weightsTo = weights;
            offsetTo = offset;
            targetOpacity = opacity;
            elapsed = 0f;
            duration = highlighted ? HoverDuration : RestDuration;
            if (held || instant)
            {
                elapsed = duration;
                Apply(1f);
            }
        }

        private void Update()
        {
            if (entrance != null && revealTime < .21f)
                AnimateEntrance(Time.unscaledDeltaTime);
            if (elapsed >= duration)
                return;
            elapsed = Mathf.Min(elapsed + Time.unscaledDeltaTime, duration);
            float progress = elapsed / duration;
            Apply(1f - Mathf.Pow(1f - progress, 3f));
        }

        private void Apply(float progress)
        {
            Vector3 weights = Vector3.LerpUnclamped(weightsFrom, weightsTo * targetOpacity, progress);
            idle.alpha = weights.x;
            hover.alpha = weights.y;
            pressed.alpha = weights.z;
            visual.anchoredPosition = origin + revealOffset + Vector2.LerpUnclamped(offsetFrom, offsetTo, progress);
        }
    }
}
