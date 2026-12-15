using System.Collections.Generic;
using Verse;
using RimWorld;

namespace AllowEverything
{
    public class AllowEverythingMapComponent : MapComponent
    {
        const int k_num_ticks_delay = 1234;// scan runs once every this num of ticks
        int _ticks = 0;
        AllowEverythingModSettings _settings = null;
        TickManager _tickManager = null;
        HashSet<Thing> _allowedAlready;// list items that were allowed already so we don't do that again
        HashSet<Thing> _notifiedAlready;// list items that were notified already so we don't do that again

        public AllowEverythingMapComponent(Map map)
            : base(map)
        {
            _settings = LoadedModManager
                .GetMod<AllowEverythingMod>()
                .GetSettings<AllowEverythingModSettings>();
            _allowedAlready = new HashSet<Thing>();
            _notifiedAlready = new HashSet<Thing>();
            _tickManager = Find.TickManager;
        }

        public override void MapComponentTick()
        {
            if (++_ticks >= k_num_ticks_delay)
            {
                _ticks = 0;
                ScanAndAllow();
            }
        }

        void ScanAndAllow()
        {
            _settings.Validate();

            bool allowEnabled = _settings.allowByCategory.Count > 0;
            bool notifyEnabled = _settings.notifyByCategory.Count > 0;
            if (!allowEnabled && !notifyEnabled)
                return;

            // Prune items that were destroyed or picked up/equipped so re-dropped items can be auto-allowed again
            _allowedAlready.RemoveWhere(t => t == null || t.Destroyed || !t.Spawned);
            _notifiedAlready.RemoveWhere(t => t == null || t.Destroyed || !t.Spawned);

            Faction playerFaction = Faction.OfPlayer;
            int ticksGame = _tickManager.TicksGame;
            var haulables = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);

            for (int i = 0; i < haulables.Count; i++)
            {
                Thing thing = haulables[i];
                if (
                        thing != null
                    &&  !thing.Destroyed
                    &&  thing.IsForbidden(playerFaction)
                    &&  !thing.Fogged()
                    &&  (!(thing is Corpse corpse) || ticksGame - corpse.timeOfDeath > k_num_ticks_delay * 2)// fixes: corpses being eaten by predators losing their allowed status
                )
                {
                    if (allowEnabled && !_allowedAlready.Contains(thing) && IsCategorySet(thing.def, _settings.allowByCategory))
                    {
                        _allowedAlready.Add(thing);
                        thing.SetForbidden(value: false, warnOnFail: false);
                    }

                    if (notifyEnabled && !_notifiedAlready.Contains(thing) && IsCategorySet(thing.def, _settings.notifyByCategory))
                    {
                        _notifiedAlready.Add(thing);
                        Messages.Message(text: $"Spotted: {thing.LabelShort}", lookTargets: thing, def: MessageTypeDefOf.NeutralEvent);
                    }
                }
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
            base.ExposeData();
        }

        static bool IsCategorySet(in ThingDef thingDef, in HashSet<string> enabledDefs)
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
