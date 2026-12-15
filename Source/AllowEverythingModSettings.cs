using System.Collections.Generic;
using System.Linq;
using Verse;
using RimWorld;

namespace AllowEverything
{
    public class AllowEverythingModSettings : ModSettings
    {
        public HashSet<string> allowByCategory, notifyByCategory;

        public override void ExposeData()
        {
            Validate();

            Scribe_Collections.Look(ref allowByCategory, nameof(allowByCategory), LookMode.Value);
            Scribe_Collections.Look(ref notifyByCategory, nameof(notifyByCategory), LookMode.Value);

            Validate();

            base.ExposeData();
        }

        public void Validate()
            => Validate(ThingCategoryDefOf.Root?.childCategories);

        internal void Validate(IEnumerable<ThingCategoryDef> rootCategories)
        {
            if (allowByCategory == null)
            {
                allowByCategory = new HashSet<string>();
                if (rootCategories != null)
                {
                    foreach (var cat in rootCategories)
                        AllowEverythingMod.SetCategoryAndDescendants(cat, true, allowByCategory);
                }
            }

            if (notifyByCategory == null)
                notifyByCategory = new HashSet<string>();
        }

    }
}
