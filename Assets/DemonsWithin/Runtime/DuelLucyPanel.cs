using System;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed class DuelLucyPanel : MonoBehaviour
    {
        private static readonly string[] Categories = CategoryNames();
        private string[] roles, displayCategories;
        private DuelUiProfile uiProfile;
        private DuelArena arena;
        private LucyCombatLibrary library;
        private LucyCombatEntry selected;
        private string search = "";
        private int category;
        private Vector2 scroll;
        private bool useDemon;
        private float previousTimeScale;

        public bool IsOpen { get; private set; }

        public void Bind(DuelArena owner, LucyCombatLibrary catalog)
        {
            arena = owner;
            library = catalog;
        }

        public void Toggle()
        {
            if (IsOpen)
            {
                Close();
                return;
            }

            if (!DuelUi.Visible("combat.library"))
                return;
            previousTimeScale = Time.timeScale;
            Time.timeScale = 0f;
            Cursor.lockState = CursorLockMode.None;
            IsOpen = true;
        }

        private void OnDisable() => Close();

        private void Close()
        {
            if (!IsOpen)
                return;
            IsOpen = false;
            if (Time.timeScale == 0f)
                Time.timeScale = previousTimeScale;
        }

        private void OnGUI()
        {
            if (!IsOpen)
                return;

            float width = Mathf.Min(750f, Screen.width - 24f);
            float height = Mathf.Min(610f, Screen.height - 24f);
            var bounds = new Rect((Screen.width - width) / 2f, (Screen.height - height) / 2f, width, height);
            using var layout = new DuelUi.Layout("combat.library", bounds);
            if (uiProfile != DuelHotUpdate.Ui)
            {
                uiProfile = DuelHotUpdate.Ui;
                roles = new[] { DuelArena.PlayerHudName, DuelArena.DemonHudName };
                displayCategories = new string[Categories.Length];
                for (int i = 0; i < Categories.Length; i++)
                    displayCategories[i] = DuelUi.Text($"library.category.{i}", Categories[i]);
            }
            Color previousContentColor = GUI.contentColor;
            GUI.contentColor = DuelUi.Color("library.text", previousContentColor);
            GUI.Box(bounds, GUIContent.none, GUI.skin.window);
            var content = new Rect(bounds.x + 14, bounds.y + 17, bounds.width - 28, bounds.height - 28);
            using (new GUILayout.AreaScope(content))
            {
                using (new GUILayout.HorizontalScope())
                {
                    GUILayout.Label(DuelUi.Format("library.title", "Lucy   ·   {0} 个战斗片段", library.Entries.Count));
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(DuelUi.Text("library.close", "关闭  F4"), GUILayout.Width(85f)))
                        Close();
                }

                int columns = width < 520f ? 3 : 5;
                int newCategory = GUILayout.SelectionGrid(category, displayCategories, columns);
                GUI.SetNextControlName("LucyAnimationSearch");
                string newSearch = GUILayout.TextField(search);
                if (newCategory != category || newSearch != search)
                {
                    category = newCategory;
                    search = newSearch;
                    scroll = Vector2.zero;
                }

                using (var list = new GUILayout.ScrollViewScope(scroll))
                {
                    scroll = list.scrollPosition;
                    foreach (LucyCombatEntry entry in library.Entries)
                    {
                        if (category != 0 && (int)entry.Kind != category - 1 ||
                            entry.Source.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        if (GUILayout.Toggle(selected == entry, entry.Source, GUI.skin.button))
                            selected = entry;
                    }
                }

                using (new GUILayout.HorizontalScope())
                {
                    if (!arena.IsComboTraining)
                        useDemon = GUILayout.SelectionGrid(useDemon ? 1 : 0, roles, 2, GUILayout.Width(140)) == 1;
                    bool trainingPair = arena.IsComboTraining && selected?.Partner != null;
                    using (new GuiEnabledScope(selected?.Clip != null && !trainingPair))
                    {
                        if (GUILayout.Button(selected?.Partner != null ? DuelUi.Text("library.pair", "双人演示") : DuelUi.Text("library.preview", "场景演示")))
                        {
                            arena.DemonstrateLucy(selected, useDemon);
                            Close();
                        }
                    }
                    if (selected?.Action?.Attack != true)
                    {
                        using (new GuiEnabledScope(selected?.CanEquip == true && !trainingPair))
                        {
                            if (GUILayout.Button(selected?.Kind == LucyCombatKind.Execution ? DuelUi.Text("library.equip_finisher", "装备终结演出并重开") : DuelUi.Text("library.equip", "装备并重开")))
                            {
                                arena.EquipLucy(selected, useDemon);
                                Close();
                            }
                        }
                    }
                    if (GUILayout.Button(DuelUi.Text("library.reset", "恢复基础动作")))
                    {
                        arena.ClearLucy();
                        Close();
                    }
                }

                GUILayout.Label(selected == null ? DuelUi.Text("library.hint", "选择片段。按名称搜索，例如 Kick、FightAvoid 或 Execution。") :
                    DuelUi.Format("library.detail", "{0}   ·   {1}   ·   {2} 帧", DuelUi.Text($"library.category.{(int)selected.Kind + 1}", LucyCombatEntry.Label(selected.Kind)), selected.Take, selected.Action.Length));
            }
            GUI.contentColor = previousContentColor;
        }

        private static string[] CategoryNames()
        {
            LucyCombatKind[] kinds = (LucyCombatKind[])Enum.GetValues(typeof(LucyCombatKind));
            var names = new string[kinds.Length + 1];
            names[0] = "全部";
            foreach (LucyCombatKind kind in kinds)
                names[(int)kind + 1] = LucyCombatEntry.Label(kind);
            return names;
        }

        private readonly struct GuiEnabledScope : IDisposable
        {
            private readonly bool previous;

            public GuiEnabledScope(bool enabled)
            {
                previous = GUI.enabled;
                GUI.enabled = previous && enabled;
            }

            public void Dispose() => GUI.enabled = previous;
        }
    }
}
