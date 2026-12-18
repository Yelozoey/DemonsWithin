using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DemonsWithin
{
    // The keyboard and pointer share focus. A pressed plate keeps a distinct
    // response even when changing a persistent selection (memory or mode).
    internal sealed class DuelMenuChoice : Button
    {
        private DuelHudArt plate;
        private Text caption;
        private bool focused, down;
        private float heat, pulse;
        private Color accent;
        private bool marked;

        internal void Bind(DuelHudArt graphic, Text label, Color tint, bool selected)
        {
            plate = graphic;
            caption = label;
            accent = tint;
            marked = selected;
            transition = Transition.None;
            targetGraphic = graphic;
            Refresh();
        }

        public override void OnPointerEnter(PointerEventData data)
        {
            base.OnPointerEnter(data);
            if (IsInteractable() && EventSystem.current != null &&
                !EventSystem.current.alreadySelecting)
                EventSystem.current.SetSelectedGameObject(gameObject, data);
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            focused = state == SelectionState.Highlighted || state == SelectionState.Selected || state == SelectionState.Pressed;
            down = state == SelectionState.Pressed;
            if (instant)
            {
                heat = focused ? 1 : 0;
                pulse = down ? 1 : 0;
            }
            Refresh();
        }

        private void Update()
        {
            float next = Mathf.MoveTowards(heat, focused ? 1f : 0f, Time.unscaledDeltaTime * (focused ? 9f : 6f));
            float press = down ? 1f : Mathf.MoveTowards(pulse, 0f, 8f * Time.unscaledDeltaTime);
            if (heat == next && pulse == press) return;
            heat = next;
            pulse = press;
            Refresh();
        }

        private void Refresh()
        {
            if (plate == null || caption == null) return;
            plate.Heat = heat;
            plate.Pulse = pulse;
            plate.Accent = accent;
            plate.Fill = marked ? 1 : 0;
            plate.SetVerticesDirty();
            caption.color = Color.Lerp(marked ? accent : DuelHudArt.Ivory, Color.white, heat);
            caption.rectTransform.anchoredPosition = new Vector2(2f * heat, -1.8f * pulse);
        }
    }
}
