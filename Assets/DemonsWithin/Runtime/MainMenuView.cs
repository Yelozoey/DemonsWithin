using UnityEngine;
using UnityEngine.UI;

namespace DemonsWithin
{
    public sealed class MainMenuView : MonoBehaviour
    {
        private const float Aspect = 16f / 9f;

        [SerializeField] private RectTransform backdrop;
        [SerializeField] private GameObject buttons, wordmark;
        [SerializeField] private MainMenuButton fight, training, settings;
        private MainMenuButton practice, films;

        internal MainMenuButton FirstChoice => fight;
        internal MainMenuButton Settings => settings;
        internal MainMenuButton Practice => practice;
        internal MainMenuButton Replays => films;

        private void OnEnable() => ResizeBackdrop();

        private void OnRectTransformDimensionsChange() => ResizeBackdrop();

        private void ResizeBackdrop()
        {
            if (backdrop == null)
                return;
            Vector2 canvasSize = ((RectTransform)transform).rect.size;
            if (canvasSize.x <= 0f || canvasSize.y <= 0f)
                return;
            float height = Mathf.Max(canvasSize.y, canvasSize.x / Aspect);
            backdrop.sizeDelta = new Vector2(height * Aspect, height);
        }

        internal void Bind(DuelNavigation navigation)
        {
            // Reuse the original animated plates and their three visual states.
            var stack = (RectTransform)buttons.transform;
            stack.anchoredPosition = new Vector2(784f, -472f);
            stack.sizeDelta = new Vector2(408f, 478f);
            stack.localScale = Vector3.one * .86f;
            practice = NewChoice("Spectator", "AI 对练", 2);
            films = NewChoice("Replays", "对局回放", 3);
            fight.onClick.AddListener(navigation.StartFight);
            training.onClick.AddListener(navigation.StartTraining);
            practice.onClick.AddListener(navigation.OpenSpectator);
            films.onClick.AddListener(navigation.OpenReplays);
            settings.onClick.AddListener(navigation.OpenSettings);
        }

        private MainMenuButton NewChoice(string id, string caption, int index)
        {
            var copy = Instantiate(training, training.transform.parent, false);
            copy.name = id;
            copy.transform.SetSiblingIndex(index);
            var font = Resources.Load<Font>("DuelWebFont");
            foreach (var image in copy.GetComponentsInChildren<Image>(true))
            {
                if (image.name != "Caption") continue;
                image.enabled = false;
                var text = new GameObject("Label", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
                text.transform.SetParent(image.transform, false);
                text.rectTransform.sizeDelta = new Vector2(224, 66);
                text.rectTransform.anchoredPosition = new Vector2(20, 0);
                text.raycastTarget = false;
                text.font = font;
                text.fontSize = 40;
                text.fontStyle = FontStyle.Bold;
                text.alignment = TextAnchor.MiddleLeft;
                string state = image.GetComponentInParent<CanvasGroup>(true).name;
                text.color = state == "pressed" ? new Color32(17, 18, 28, 255) :
                    state == "hover" ? new Color32(183, 243, 250, 255) : new Color32(248, 244, 235, 255);
                text.text = caption;
            }
            return copy;
        }

        internal void SetMenuState(bool visible, bool interactable, bool showWordmark)
        {
            SetInteractable(fight, interactable);
            SetInteractable(training, interactable);
            SetInteractable(practice, interactable);
            SetInteractable(films, interactable);
            SetInteractable(settings, interactable);
            if (buttons.activeSelf != visible)
            {
                buttons.SetActive(visible);
                if (visible)
                {
                    fight.Enter(0);
                    training.Enter(1);
                    practice.Enter(2);
                    films.Enter(3);
                    settings.Enter(4);
                }
            }
            if (wordmark != null && wordmark.activeSelf != showWordmark)
                wordmark.SetActive(showWordmark);
        }

        private static void SetInteractable(MainMenuButton button, bool interactable)
        {
            if (button.interactable == interactable)
                return;
            button.interactable = interactable;
            button.targetGraphic.raycastTarget = interactable;
        }
    }
}
