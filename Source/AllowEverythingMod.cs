using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
using RimWorld;

namespace AllowEverything
{
    public class AllowEverythingMod : Mod
    {
        enum SettingsTab
        {
            Categories,
            ExcludedItems
        }

        Vector2 _scrollPositionAllow, _scrollPositionNotify, _scrollPositionExcluded;
        SettingsTab _activeTab = SettingsTab.Categories;
        string _excludedSearch = "";
        AllowEverythingModSettings _settings;

        public AllowEverythingMod(ModContentPack content)
            : base(content)
        {
            _settings = GetSettings<AllowEverythingModSettings>();
        }

        public override string SettingsCategory() => "Allow Everything";

        internal const float SettingsReservedHeight = 238f;
        internal const float MinScrollHeight = 80f;

        internal static float CalculateScrollHeight(float rectHeight)
            => Mathf.Max(MinScrollHeight, (rectHeight - SettingsReservedHeight) * 0.5f);

        internal static float CalculateContentHeight(float scrollHeight, float lineHeight, float verticalSpacing, int numCategories)
            => Mathf.Max(scrollHeight, (lineHeight + verticalSpacing) * numCategories + 8f);

        internal static List<ThingDef> FilterExcludedCandidates(
            IEnumerable<ThingDef> allDefs,
            string search,
            HashSet<string> excludedDefs)
        {
            string query = (search ?? "").Trim();
            return allDefs
                .Where(d => d != null && d.EverHaulable && !string.IsNullOrEmpty(d.defName))
                .Where(d => string.IsNullOrEmpty(query)
                    || (d.label != null && d.label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    || d.defName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(d => excludedDefs != null && excludedDefs.Contains(d.defName))
                .ThenBy(d => d.label ?? d.defName)
                .ToList();
        }

        public override void DoSettingsWindowContents(Rect rect)
        {
            _settings.Validate();

            Rect tabRow = new Rect(rect.x, rect.y, rect.width, 30f);
            if (Widgets.ButtonText(tabRow.LeftHalf().ContractedBy(2f), _activeTab == SettingsTab.Categories ? "[ Categories ]" : "Categories"))
                _activeTab = SettingsTab.Categories;
            if (Widgets.ButtonText(tabRow.RightHalf().ContractedBy(2f), _activeTab == SettingsTab.ExcludedItems ? $"[ Excluded Items ({_settings.excludedThingDefs.Count}) ]" : $"Excluded Items ({_settings.excludedThingDefs.Count})"))
                _activeTab = SettingsTab.ExcludedItems;

            Rect contentRect = new Rect(rect.x, rect.y + 36f, rect.width, rect.height - 36f);

            if (_activeTab == SettingsTab.Categories)
                DrawCategoriesTab(contentRect, rect.height);
            else
                DrawExcludedItemsTab(contentRect);

            base.DoSettingsWindowContents(rect);
        }

        void DrawCategoriesTab(Rect rect, float fullRectHeight)
        {
            List<ThingCategoryDef> rootCategories = ThingCategoryDefOf.Root.childCategories.OrderBy(c => c.label).ToList();
            int numCategories = 0;
            foreach (var cat in rootCategories)
                count_descendants(cat, ref numCategories);

            float scrollHeight = CalculateScrollHeight(fullRectHeight);

            var listing = new Listing_Standard();
            listing.Begin(rect);
            {
                listing.CheckboxLabeled("Auto-allow forbidden blueprints (e.g. auto-rebuild walls)", ref _settings.allowBlueprints);
                listing.GapLine();
                draw_category_list(listing, $"[{_settings.allowByCategory.Count}/{numCategories}]\tAllow By Category:", ref _scrollPositionAllow, _settings.allowByCategory, scrollHeight);
                listing.GapLine();
                draw_category_list(listing, $"[{_settings.notifyByCategory.Count}/{numCategories}]\tNotify By Category:", ref _scrollPositionNotify, _settings.notifyByCategory, scrollHeight);
                listing.GapLine();
            }
            listing.End();

            // local methods
            void draw_category_list(Listing_Standard parentListing, string title, ref Vector2 scrollPosition, HashSet<string> categorySet, float listHeight)
            {
                parentListing.Label(title);

                Rect scrollViewRect = parentListing.GetRect(listHeight);
                float contentHeight = CalculateContentHeight(listHeight, Text.LineHeight, parentListing.verticalSpacing, numCategories);
                Rect viewRect = new Rect(0f, 0f, scrollViewRect.width - 16f, contentHeight);

                Widgets.BeginScrollView(scrollViewRect, ref scrollPosition, viewRect);
                {
                    var categoryListing = new Listing_Standard();
                    categoryListing.Begin(viewRect);

                    for (int i = 0; i < rootCategories.Count; i++)
                    {
                        var child = rootCategories[i];
                        bool isLast = i == rootCategories.Count - 1;
                        draw_category(categoryListing, child, "", isLast, categorySet);
                    }

                    categoryListing.End();
                }
                Widgets.EndScrollView();

                Rect buttonRect = parentListing.GetRect(30f);
                Rect leftButtonRect = buttonRect.LeftHalf().ContractedBy(2f);
                Rect rightButtonRect = buttonRect.RightHalf().ContractedBy(2f);
                if (Widgets.ButtonText(leftButtonRect, "Select everything"))
                {
                    foreach (var catDef in rootCategories)
                        SetCategoryAndDescendants(catDef, true, categorySet);
                    _settings.MarkChanged();
                }
                if (Widgets.ButtonText(rightButtonRect, "Select nothing"))
                {
                    categorySet.Clear();
                    _settings.MarkChanged();
                }
            }
            void draw_category(Listing_Standard lst, ThingCategoryDef catDef, string parentPrefix, bool isLast, HashSet<string> categorySet)
            {
                bool isEnabled = categorySet.Contains(catDef.defName);
                bool tempIsEnabled = isEnabled;

                var linePrefix = new System.Text.StringBuilder(parentPrefix);
                linePrefix.Append(isLast ? "└─ " : "├─ ");

                string label = linePrefix.ToString() + catDef.LabelCap;
                lst.CheckboxLabeled(label, ref tempIsEnabled, catDef.defName);

                if (tempIsEnabled != isEnabled)
                {
                    SetCategoryAndDescendants(catDef, tempIsEnabled, categorySet);
                    _settings.MarkChanged();
                }

                string childPrefix = parentPrefix + (isLast ? "      " : "│   ");

                var children = catDef.childCategories.OrderBy(c => c.label).ToList();
                for (int i = 0; i < children.Count; i++)
                {
                    var child = children[i];
                    bool isLastChild = i == children.Count - 1;
                    draw_category(lst, child, childPrefix, isLastChild, categorySet);
                }
            }
            void count_descendants(ThingCategoryDef cat, ref int count)
            {
                count++;
                foreach (var child in cat.childCategories.OrderBy(c => c.label))
                    count_descendants(child, ref count);
            }
        }

        void DrawExcludedItemsTab(Rect rect)
        {
            var listing = new Listing_Standard();
            listing.Begin(rect);
            {
                listing.Label("Checked items are never auto-allowed or notified (e.g. Insect jelly):");
                _excludedSearch = listing.TextEntryLabeled("Search:", _excludedSearch ?? "");
                listing.Gap(4f);

                var matches = FilterExcludedCandidates(DefDatabase<ThingDef>.AllDefsListForReading, _excludedSearch, _settings.excludedThingDefs);

                float listHeight = Mathf.Max(120f, rect.height - 110f);
                Rect scrollViewRect = listing.GetRect(listHeight);
                float rowHeight = Text.LineHeight + 2f;
                Rect viewRect = new Rect(0f, 0f, scrollViewRect.width - 16f, Mathf.Max(listHeight, matches.Count * rowHeight + 8f));

                Widgets.BeginScrollView(scrollViewRect, ref _scrollPositionExcluded, viewRect);
                {
                    var itemListing = new Listing_Standard();
                    itemListing.Begin(viewRect);
                    foreach (var def in matches)
                    {
                        bool isExcluded = _settings.excludedThingDefs.Contains(def.defName);
                        bool updated = isExcluded;
                        string display = string.IsNullOrEmpty(def.label) ? def.defName : $"{def.LabelCap} ({def.defName})";
                        itemListing.CheckboxLabeled(display, ref updated, def.defName);
                        if (updated != isExcluded)
                        {
                            if (updated) _settings.excludedThingDefs.Add(def.defName);
                            else _settings.excludedThingDefs.Remove(def.defName);
                            _settings.MarkChanged();
                        }
                    }
                    itemListing.End();
                }
                Widgets.EndScrollView();

                if (listing.ButtonText("Clear all exclusions"))
                {
                    _settings.excludedThingDefs.Clear();
                    _settings.MarkChanged();
                }
            }
            listing.End();
        }

        public static void SetCategoryAndDescendants(ThingCategoryDef cat, bool b, HashSet<string> set)
        {
            if (b) set.Add(cat.defName);
            else set.Remove(cat.defName);

            foreach (var child in cat.childCategories)
                SetCategoryAndDescendants(child, b, set);
        }

    }
}
