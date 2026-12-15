using System;
using System.Collections.Generic;
using Verse;
using RimWorld;

namespace AllowEverything
{
    public class AllowEverythingMapComponent : MapComponent
    {
        internal const int k_num_ticks_delay = 1234;// scan runs once every this num of ticks
        internal const int k_corpse_age_delay = k_num_ticks_delay * 2;
        int _ticks = 0;
        AllowEverythingModSettings _settings = null;
        TickManager _tickManager = null;
        HashSet<Thing> _allowedAlready;// list items that were allowed already so we don't do that again
        HashSet<Thing> _notifiedAlready;// list items that were notified already so we don't do that again
        HashSet<Thing> _seenAllowed;// in-memory set of items previously seen as allowed so first manual forbid is respected

        public AllowEverythingMapComponent(Map map)
            : base(map)
        {
            _settings = LoadedModManager
                .GetMod<AllowEverythingMod>()
                .GetSettings<AllowEverythingModSettings>();
            _allowedAlready = new HashSet<Thing>();
            _notifiedAlready = new HashSet<Thing>();
            _seenAllowed = new HashSet<Thing>();
            _tickManager = Find.TickManager;
        }

        public override void MapComponentTick()
        {
            if (AdvanceTick(ref _ticks))
                ScanAndAllow();
        }

        internal static bool AdvanceTick(ref int ticks)
        {
            if (++ticks >= k_num_ticks_delay)
            {
                ticks = 0;
                return true;
            }
            return false;
        }

        internal static bool ShouldConsiderThing(
            bool isDestroyed,
            bool isForbidden,
            bool isFogged,
            bool isCorpse,
            int ticksGame,
            int timeOfDeath)
        {
            return !isDestroyed
                && isForbidden
                && !isFogged
                && (!isCorpse || ticksGame - timeOfDeath > k_corpse_age_delay);// fixes: corpses being eaten by predators losing their allowed status
        }

        internal static void ProcessThings<T>(
            IReadOnlyList<T> items,
            HashSet<T> allowedAlready,
            HashSet<T> notifiedAlready,
            HashSet<string> allowByCategory,
            HashSet<string> notifyByCategory,
            Predicate<T> shouldPrune,
            Func<T, bool> shouldConsider,
            Func<T, ThingDef> getDef,
            Action<T> allowAction,
            Action<T> notifyAction,
            HashSet<string> excludedThingDefs = null,
            HashSet<T> seenAllowed = null,
            Func<T, bool> isForbidden = null) where T : class
        {
            bool allowEnabled = allowByCategory.Count > 0;
            bool notifyEnabled = notifyByCategory.Count > 0;
            if (!allowEnabled && !notifyEnabled)
                return;

            // Prune items that were destroyed or picked up/equipped so re-dropped items can be auto-allowed again
            allowedAlready.RemoveWhere(shouldPrune);
            notifiedAlready.RemoveWhere(shouldPrune);
            seenAllowed?.RemoveWhere(shouldPrune);

            for (int i = 0; i < items.Count; i++)
            {
                T item = items[i];
                if (item == null)
                    continue;

                if (seenAllowed != null && isForbidden != null)
                {
                    if (!isForbidden(item))
                    {
                        seenAllowed.Add(item);
                        continue;
                    }
                    if (seenAllowed.Remove(item))
                    {
                        allowedAlready.Add(item);
                        continue;
                    }
                }

                if (shouldConsider(item))
                {
                    ThingDef def = getDef(item);
                    if (IsExcludedThingDef(def, excludedThingDefs))
                        continue;

                    if (allowEnabled && !allowedAlready.Contains(item) && IsCategorySet(def, allowByCategory))
                    {
                        allowedAlready.Add(item);
                        allowAction(item);
                    }

                    if (notifyEnabled && !notifiedAlready.Contains(item) && IsCategorySet(def, notifyByCategory))
                    {
                        notifiedAlready.Add(item);
                        notifyAction(item);
                    }
                }
            }
        }

        internal static bool IsExcludedThingDef(in ThingDef thingDef, in HashSet<string> excludedDefs)
        {
            return thingDef != null
                && excludedDefs != null
                && excludedDefs.Count > 0
                && !string.IsNullOrEmpty(thingDef.defName)
                && excludedDefs.Contains(thingDef.defName);
        }

        internal static void ProcessBlueprints<T>(
            IReadOnlyList<T> blueprints,
            HashSet<T> allowedAlready,
            bool allowBlueprints,
            Func<T, bool> shouldAllow,
            Action<T> allowAction) where T : class
        {
            if (!allowBlueprints)
                return;

            for (int i = 0; i < blueprints.Count; i++)
            {
                T bp = blueprints[i];
                if (bp != null && !allowedAlready.Contains(bp) && shouldAllow(bp))
                {
                    allowedAlready.Add(bp);
                    allowAction(bp);
                }
            }
        }

        void ScanAndAllow()
        {
            _settings.Validate();

            Faction playerFaction = Faction.OfPlayer;
            int ticksGame = _tickManager.TicksGame;
            var haulables = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);

            ProcessThings(
                items: haulables,
                allowedAlready: _allowedAlready,
                notifiedAlready: _notifiedAlready,
                allowByCategory: _settings.allowByCategory,
                notifyByCategory: _settings.notifyByCategory,
                shouldPrune: t => t == null || t.Destroyed || !t.Spawned,
                shouldConsider: thing =>
                {
                    bool isCorpse = thing is Corpse;
                    int timeOfDeath = isCorpse ? ((Corpse)thing).timeOfDeath : 0;
                    return ShouldConsiderThing(
                        isDestroyed: thing.Destroyed,
                        isForbidden: thing.IsForbidden(playerFaction),
                        isFogged: thing.Fogged(),
                        isCorpse: isCorpse,
                        ticksGame: ticksGame,
                        timeOfDeath: timeOfDeath
                    );
                },
                getDef: thing => thing.def,
                allowAction: thing => thing.SetForbidden(value: false, warnOnFail: false),
                notifyAction: thing => Messages.Message(text: $"Spotted: {thing.LabelShort}", lookTargets: thing, def: MessageTypeDefOf.NeutralEvent),
                excludedThingDefs: _settings.excludedThingDefs,
                seenAllowed: _seenAllowed,
                isForbidden: thing => thing.IsForbidden(playerFaction)
            );

            if (_settings.allowBlueprints)
            {
                var blueprints = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint);
                ProcessBlueprints(
                    blueprints: blueprints,
                    allowedAlready: _allowedAlready,
                    allowBlueprints: true,
                    shouldAllow: bp => !bp.Destroyed
                        && bp.Faction == playerFaction
                        && bp.IsForbidden(playerFaction)
                        && !bp.Fogged(),
                    allowAction: bp => bp.SetForbidden(value: false, warnOnFail: false)
                );
            }
        }

        public override void ExposeData()
        {
            _allowedAlready?.RemoveWhere(o => o == null || o.Destroyed);
            _notifiedAlready?.RemoveWhere(o => o == null || o.Destroyed);
            Scribe_Collections.Look(ref _allowedAlready, false, nameof(_allowedAlready), LookMode.Reference);
            Scribe_Collections.Look(ref _notifiedAlready, false, nameof(_notifiedAlready), LookMode.Reference);
            if (_allowedAlready == null) _allowedAlready = new HashSet<Thing>();
            if (_notifiedAlready == null) _notifiedAlready = new HashSet<Thing>();
            if (_seenAllowed == null) _seenAllowed = new HashSet<Thing>();
            base.ExposeData();
        }

        internal static bool IsCategorySet(in ThingDef thingDef, in HashSet<string> enabledDefs)
        {
            if (thingDef?.thingCategories == null) return false;

            foreach (var cat in thingDef.thingCategories)
            {
                var current = cat;
                while (current != null)
                {
                    if (enabledDefs.Contains(current.defName))
                        return true;
                    current = current.parent;
                }
            }

            return false;
        }

    }
}
