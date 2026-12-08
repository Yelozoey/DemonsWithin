using UnityEngine;

namespace DemonsWithin
{
    public sealed class MainMenuView : MonoBehaviour
    {
        private const float Aspect = 16f / 9f;

        [SerializeField] private RectTransform backdrop;
        [SerializeField] private GameObject buttons, wordmark;
        [SerializeField] private MainMenuButton fight, training, settings;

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
            fight.onClick.AddListener(navigation.StartFight);
            training.onClick.AddListener(navigation.StartTraining);
            settings.onClick.AddListener(navigation.OpenSettings);
        }

        internal void SetMenuState(bool visible, bool interactable, bool showWordmark)
        {
            SetInteractable(fight, interactable);
            SetInteractable(training, interactable);
            SetInteractable(settings, interactable);
            if (buttons.activeSelf != visible)
                buttons.SetActive(visible);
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
