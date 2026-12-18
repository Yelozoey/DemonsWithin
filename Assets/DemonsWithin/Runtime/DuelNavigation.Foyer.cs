using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static UnityEngine.Mathf;
using Figure = DemonsWithin.DuelHudArt.Figure;
using Art = DemonsWithin.DuelHudArt;

namespace DemonsWithin
{
    public sealed partial class DuelNavigation
    {
        // Use the title's real canvas for every page. Only the current page owns
        // ray targets. Sheet transitions use real time, independent of the arena.
        private sealed partial class Foyer
        {
            private enum Page { None, Opening, Home, Memory, Spectator, Replays, Loading }

            private readonly DuelNavigation n;
            private readonly MainMenuView view;
            private readonly RectTransform canvas;
            private readonly Font font;
            private readonly Image shade;
            private readonly Art wipe;
            private readonly RectTransform stage;
            private static readonly Color Quiet = new(.73f, .765f, .84f);
            private static readonly Color Blue = new(.44f, .876f, .973f);
            private static readonly Color Red = new(1f, .45f, .52f);
            private RectTransform pageRoot;
            private Page current;
            private CanvasGroup opacity;
            private Art orbit, loadingLine;
            private Text service, contents;
            private Selectable first, focus;
            private Vector2 destination;
            private float started;
            private string focusAfter;
            private bool dirty, quitting;
            private DuelUiProfile profile;
            private string lastModelStatus, lastContentStatus;

            internal Foyer(DuelNavigation owner, MainMenuView menu)
            {
                n = owner;
                view = menu;
                canvas = (RectTransform)menu.transform;
                var ui = menu.GetComponentInParent<Canvas>();
                if (ui != null) ui.pixelPerfect = true;
                font = DuelInterface.HudFont() ?? Resources.Load<Font>("DuelWebFont");
                shade = Full("Backdrop shade").gameObject.AddComponent<Image>();
                shade.raycastTarget = false;
                wipe = Full("Scene transition").gameObject.AddComponent<Art>();
                wipe.Design = Figure.Wipe;
                wipe.raycastTarget = true;
                wipe.gameObject.SetActive(false);
                stage = new GameObject("Menu UI", typeof(RectTransform)).GetComponent<RectTransform>();
                stage.SetParent(canvas, false);
                stage.anchorMin = stage.anchorMax = new Vector2(.5f, .5f);
                stage.sizeDelta = new Vector2(1280f, 720f);
                stage.localScale = Vector3.one * 1.5f;

                RectTransform Full(string name)
                {
                    var item = Node(canvas, name, default);
                    Stretch(item);
                    return item;
                }
            }

            private static RectTransform Node(Transform parent, string name, Rect rect)
            {
                var item = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
                item.SetParent(parent, false);
                item.anchorMin = item.anchorMax = new Vector2(0f, 1f);
                item.sizeDelta = rect.size;
                item.anchoredPosition = new Vector2(rect.center.x, -rect.center.y);
                return item;
            }

            private static void Stretch(RectTransform item)
            {
                item.anchorMin = Vector2.zero;
                item.anchorMax = Vector2.one;
                item.offsetMin = item.offsetMax = Vector2.zero;
            }

            private static Art Draw(Transform parent, Figure design, Rect rect, Color color)
            {
                var image = Node(parent, design.ToString(), rect).gameObject.AddComponent<Art>();
                image.Design = design;
                image.Accent = color;
                image.raycastTarget = false;
                return image;
            }

            private Text Label(Transform parent, string caption, Rect rect, int size, Color color,
                TextAnchor align = TextAnchor.MiddleLeft, bool bold = false)
            {
                var label = Node(parent, "Label", rect).gameObject.AddComponent<Text>();
                // Menu artwork uses a 1920 grid. Rasterize text at that same
                // density, including small glyphs in the 1280 design space.
                const float density = 1.5f;
                var textRect = label.rectTransform;
                textRect.sizeDelta = rect.size * density;
                textRect.localScale = Vector3.one / density;
                size = RoundToInt(size * density);
                label.text = caption;
                label.font = font;
                label.fontSize = size;
                label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
                label.color = color;
                label.alignment = align;
                label.resizeTextForBestFit = true;
                label.resizeTextMinSize = Max(14, size - 3);
                label.resizeTextMaxSize = size;
                label.raycastTarget = false;
                return label;
            }

            private Text Copy(string caption, float x, float y, float width, float height, int size,
                Color color, TextAnchor align = TextAnchor.MiddleLeft, bool bold = false) =>
                Label(pageRoot, caption, new Rect(x, y, width, height), size, color, align, bold);

            private void Rule(float x, float y, float w, Color tint, float fraction = .07f)
            {
                Draw(pageRoot, Figure.Divide, new Rect(x, y - 1f, w, 2f), tint).Fill = fraction;
            }

            private DuelMenuChoice Button(string id, string caption, Rect rect, Color color,
                UnityAction action, bool marked = false, int size = 19)
            {
                var art = Draw(pageRoot, Figure.Choice, rect, color);
                art.gameObject.name = id;
                art.raycastTarget = true;
                var label = Label(art.transform, caption, new Rect(13, 1, rect.width - 26, rect.height - 2),
                    size, Art.Ivory, TextAnchor.MiddleCenter, true);
                label.rectTransform.anchorMin = label.rectTransform.anchorMax = new Vector2(.5f, .5f);
                label.rectTransform.anchoredPosition = Vector2.zero;
                var button = art.gameObject.AddComponent<DuelMenuChoice>();
                button.Bind(art, label, color, marked);
                button.onClick.AddListener(action);
                if (first == null) first = button;
                if (id == focusAfter) focus = button;
                return button;
            }

            private void Refresh(string id)
            {
                n.menuSound?.Select();
                dirty = true;
                focusAfter = id;
            }

            internal void Input()
            {
                if (n.checkingStartup || n.loading) return;
                var keyboard = Keyboard.current;
                var pad = Gamepad.current;
                if (keyboard?.escapeKey.wasPressedThisFrame == true || pad?.buttonEast.wasPressedThisFrame == true)
                {
                    if (n.confirmForget) { n.confirmForget = false; Refresh("Forget"); }
                    else if (quitting) { quitting = false; Refresh("Quit"); }
                    else if (current != Page.Home) Back();
                    else n.OpenSettings();
                    return;
                }
                if (EventSystem.current == null || EventSystem.current.currentSelectedGameObject != null) return;
                if (keyboard?.downArrowKey.wasPressedThisFrame == true || keyboard?.upArrowKey.wasPressedThisFrame == true ||
                    keyboard?.tabKey.wasPressedThisFrame == true || pad?.dpad.IsPressed() == true)
                    Select(current == Page.Home ? view.FirstChoice : first);
            }

            private static void Select(Selectable option)
            {
                var ui = EventSystem.current;
                if (option != null && ui != null && !ui.alreadySelecting)
                    ui.SetSelectedGameObject(option.gameObject, new AxisEventData(ui));
            }

            private void Back()
            {
                quitting = false;
                n.confirmForget = false;
                n.films = n.otherFilms = null;
                n.spectateOpen = false;
                if (n.settingsOpen) n.CloseSettings();
                else
                {
                    n.menuSound?.Select();
                    n.UpdateMenuState();
                }
            }

            private Page Desired =>
                n.loading ? Page.Loading : n.checkingStartup ? Page.Opening :
                n.settingsOpen ? Page.Memory : n.spectateOpen ? Page.Spectator :
                n.films != null ? Page.Replays : Page.Home;

            internal void Update()
            {
                if (Desired != current || dirty || profile != DuelHotUpdate.Ui) Rebuild();
                float age = Max(0, Time.unscaledTime - started);
                float reveal = 1f - Pow(1f - Clamp01(age / .235f), 3);
                bool home = current == Page.Home, opening = current == Page.Opening, loading = current == Page.Loading;
                if (home)
                {
                    // Keep the footer at the screen edge on taller and ultrawide displays.
                    Vector2 extent = canvas.rect.size / 1.5f;
                    pageRoot.sizeDelta = new Vector2(extent.x, 115f);
                    destination = new Vector2(640f, -360f - extent.y * .5f + 57.5f);
                }
                shade.color = new Color(.009f, .016f, .046f, home ? 0f : loading ? .22f :
                    opening ? .29f * reveal : .64f * reveal);
                shade.enabled = !home;
                opacity.alpha = loading ? InverseLerp(.065f, .17f, age) : reveal;
                opacity.interactable = reveal > .65f;
                opacity.blocksRaycasts = reveal > .65f;
                pageRoot.anchoredPosition = destination + Vector2.down * ((1f - reveal) * (home ? 13f : 21f));
                if (orbit != null)
                {
                    orbit.Clock = Time.unscaledTime;
                    orbit.SetVerticesDirty();
                }
                if (loading)
                {
                    wipe.Fill = SmoothStep(0f, 1f, Clamp01(age / .235f));
                    wipe.SetVerticesDirty();
                }
                if (loadingLine != null)
                {
                    loadingLine.Fill = .26f + .32f * (1f - Cos(age * 3f));
                    loadingLine.SetVerticesDirty();
                }
                if (current == Page.Memory && fullScreen != Screen.fullScreen) SetDisplayText();
                UpdateStatus();
            }

            private void Rebuild()
            {
                Page old = current;
                current = Desired;
                profile = DuelHotUpdate.Ui;
                started = old == current ? Time.unscaledTime - 1f : Time.unscaledTime;
                if (pageRoot != null)
                {
                    pageRoot.gameObject.SetActive(false);
                    Destroy(pageRoot.gameObject);
                }
                dirty = false;
                orbit = loadingLine = null;
                service = contents = null;
                lastModelStatus = lastContentStatus = null;
                first = focus = null;
                pageRoot = Node(stage, current.ToString(), new Rect(0,0,1280,720));
                opacity = pageRoot.gameObject.AddComponent<CanvasGroup>();
                wipe.gameObject.SetActive(current == Page.Loading);
                switch (current)
                {
                    case Page.Home:
                        Home();
                        if (old == Page.Memory) Select(view.Settings);
                        else if (old == Page.Spectator) Select(view.Practice);
                        else if (old == Page.Replays) Select(view.Replays);
                        break;
                    case Page.Loading:
                    case Page.Opening: Loading(); break;
                    case Page.Memory: Memory(); break;
                    case Page.Spectator: Spectator(); break;
                    case Page.Replays: Replays(); break;
                }
                if (focus != null || first != null) Select(focus ?? first);
                focusAfter = null;
                destination = pageRoot.anchoredPosition;
            }
        }
    }
}
