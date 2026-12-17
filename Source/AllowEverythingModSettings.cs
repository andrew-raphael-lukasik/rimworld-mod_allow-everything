using System.Collections.Generic;
using System.Linq;
using Verse;
using RimWorld;

namespace AllowEverything
{
    public class AllowEverythingModSettings : ModSettings
    {
        public HashSet<string> allowByCategory, notifyByCategory;
        public HashSet<string> excludedThingDefs;
        public bool allowBlueprints = false;
        public bool hasInitializedCategories = false;
        internal int settingsVersion = 0;

        internal void MarkChanged() => settingsVersion++;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref hasInitializedCategories, nameof(hasInitializedCategories), defaultValue: false);
            Scribe_Collections.Look(ref allowByCategory, nameof(allowByCategory), LookMode.Value);
            Scribe_Collections.Look(ref notifyByCategory, nameof(notifyByCategory), LookMode.Value);
            Scribe_Collections.Look(ref excludedThingDefs, nameof(excludedThingDefs), LookMode.Value);
            Scribe_Values.Look(ref allowBlueprints, nameof(allowBlueprints), defaultValue: false);

            // Preserve existing user configs saved before hasInitializedCategories existed
            if (!hasInitializedCategories && allowByCategory != null && allowByCategory.Count > 0)
                hasInitializedCategories = true;

            MarkChanged();
            base.ExposeData();
        }

        public void Validate()
            => Validate(ThingCategoryDefOf.Root?.childCategories);

        internal void Validate(IEnumerable<ThingCategoryDef> rootCategories)
        {
            if (notifyByCategory == null)
                notifyByCategory = new HashSet<string>();

            if (excludedThingDefs == null)
                excludedThingDefs = new HashSet<string>();

            if (!hasInitializedCategories)
            {
                if (rootCategories != null)
                {
                    allowByCategory = new HashSet<string>();
                    foreach (var cat in rootCategories)
                        AllowEverythingMod.SetCategoryAndDescendants(cat, true, allowByCategory);

                    if (allowByCategory.Count > 0)
                        hasInitializedCategories = true;
                }
                else if (allowByCategory == null)
                {
                    allowByCategory = new HashSet<string>();
                }
            }
            else if (allowByCategory == null)
            {
                allowByCategory = new HashSet<string>();
            }
        }

    }
}
