using System;
using System.Collections.Generic;
using Verse;
using RimWorld;

namespace AllowEverything
{
    internal struct PendingThing<T> where T : class
    {
        public T Item;
        public int ReadyTick;

        public PendingThing(T item, int readyTick)
        {
            Item = item;
            ReadyTick = readyTick;
        }
    }

    public class AllowEverythingMapComponent : MapComponent
    {
        internal const int k_spawn_delay_ticks = 30;// ~0.5s at 1x speed so SetForbidden(true) after GenSpawn completes first
        internal const int k_num_ticks_delay = 1234;
        internal const int k_corpse_age_delay = k_num_ticks_delay * 2;

        AllowEverythingModSettings _settings = null;
        TickManager _tickManager = null;

        HashSet<Thing> _allowedAlready;// items already allowed so they aren't re-processed on reload
        HashSet<Thing> _notifiedAlready;// items already notified so they aren't re-notified

        readonly List<PendingThing<Thing>> _pending = new List<PendingThing<Thing>>();
        readonly HashSet<Thing> _pendingSet = new HashSet<Thing>();
        List<Thing> _pendingScribe;
        int _nextReadyTick = int.MaxValue;
        bool _initializedOnMap = false;
        bool _subscribed = false;

        // O(1) per-ThingDef category & exclusion caches, invalidated whenever settings change
        readonly Dictionary<ThingDef, bool> _allowDefCache = new Dictionary<ThingDef, bool>();
        readonly Dictionary<ThingDef, bool> _notifyDefCache = new Dictionary<ThingDef, bool>();
        int _cachedSettingsVersion = -1;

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

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            _settings.Validate();

            if (!_subscribed && map?.events != null)
            {
                map.events.ThingSpawned += OnThingSpawned;
                map.events.ThingDespawned += OnThingDespawned;
                map.events.CellFogChanged += OnCellFogChanged;
                _subscribed = true;
            }

            int ticksGame = _tickManager?.TicksGame ?? 0;

            // Restore any pending items saved across reload
            if (_pendingScribe != null)
            {
                for (int i = 0; i < _pendingScribe.Count; i++)
                {
                    Thing t = _pendingScribe[i];
                    if (t != null && !t.Destroyed && t.Spawned)
                    {
                        int readyTick = t is Corpse c
                            ? Math.Max(ticksGame, c.timeOfDeath + k_corpse_age_delay + 1)
                            : ticksGame;
                        EnqueuePending(t, readyTick);
                    }
                }
                _pendingScribe = null;
            }

            // One-time scan when the mod is first introduced to a map (new game or added mid-save)
            if (!_initializedOnMap)
            {
                _initializedOnMap = true;
                Faction playerFaction = Faction.OfPlayer;

                var haulables = map?.listerThings?.ThingsInGroup(ThingRequestGroup.HaulableEver);
                if (haulables != null)
                {
                    for (int i = 0; i < haulables.Count; i++)
                    {
                        Thing t = haulables[i];
                        if (t != null && !t.Destroyed && t.IsForbidden(playerFaction) && !t.Fogged() && !_allowedAlready.Contains(t))
                        {
                            int readyTick = t is Corpse c
                                ? Math.Max(ticksGame, c.timeOfDeath + k_corpse_age_delay + 1)
                                : ticksGame;
                            EnqueuePending(t, readyTick);
                        }
                    }
                }

                if (_settings.allowBlueprints)
                {
                    var blueprints = map?.listerThings?.ThingsInGroup(ThingRequestGroup.Blueprint);
                    if (blueprints != null)
                    {
                        for (int i = 0; i < blueprints.Count; i++)
                        {
                            Thing bp = blueprints[i];
                            if (bp != null && !bp.Destroyed && bp.Faction == playerFaction && bp.IsForbidden(playerFaction) && !bp.Fogged() && !_allowedAlready.Contains(bp))
                                EnqueuePending(bp, ticksGame);
                        }
                    }
                }
            }
        }

        public override void MapRemoved()
        {
            if (_subscribed && map?.events != null)
            {
                map.events.ThingSpawned -= OnThingSpawned;
                map.events.ThingDespawned -= OnThingDespawned;
                map.events.CellFogChanged -= OnCellFogChanged;
                _subscribed = false;
            }
            _pending.Clear();
            _pendingSet.Clear();
            _nextReadyTick = int.MaxValue;
            base.MapRemoved();
        }

        void OnThingSpawned(Thing thing)
        {
            if (thing == null || thing.Destroyed || thing.def == null)
                return;

            bool isBlueprint = thing is Blueprint;
            if (!thing.def.EverHaulable && !isBlueprint)
                return;

            if (isBlueprint && !_settings.allowBlueprints)
                return;

            int ticksGame = _tickManager?.TicksGame ?? 0;
            int readyTick = thing is Corpse corpse
                ? Math.Max(ticksGame + k_spawn_delay_ticks, corpse.timeOfDeath + k_corpse_age_delay + 1)
                : ticksGame + k_spawn_delay_ticks;

            EnqueuePending(thing, readyTick);
        }

        void OnThingDespawned(Thing thing)
        {
            if (thing == null)
                return;

            // O(1) cleanup: picked-up weapons/gear are immediately forgotten so if re-dropped later they auto-allow again!
            _allowedAlready.Remove(thing);
            _notifiedAlready.Remove(thing);

            if (_pendingSet.Remove(thing))
            {
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(_pending[i].Item, thing))
                    {
                        _pending.RemoveAt(i);
                        break;
                    }
                }
                if (_pending.Count == 0)
                    _nextReadyTick = int.MaxValue;
            }
        }

        void OnCellFogChanged(IntVec3 cell, bool fogged)
        {
            if (fogged || map == null)
                return;

            var things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
                OnThingSpawned(things[i]);
        }

        void EnqueuePending(Thing thing, int readyTick)
        {
            if (_pendingSet.Add(thing))
            {
                _pending.Add(new PendingThing<Thing>(thing, readyTick));
                if (readyTick < _nextReadyTick)
                    _nextReadyTick = readyTick;
            }
        }

        void EnsureCacheFresh()
        {
            _settings.Validate();
            if (_cachedSettingsVersion != _settings.settingsVersion)
            {
                _allowDefCache.Clear();
                _notifyDefCache.Clear();
                _cachedSettingsVersion = _settings.settingsVersion;
            }
        }

        bool ShouldAllowDefCached(ThingDef def)
        {
            if (def == null)
                return false;
            if (_allowDefCache.TryGetValue(def, out bool cached))
                return cached;

            bool result = !IsExcludedThingDef(def, _settings.excludedThingDefs)
                && IsCategorySet(def, _settings.allowByCategory);
            _allowDefCache[def] = result;
            return result;
        }

        bool ShouldNotifyDefCached(ThingDef def)
        {
            if (def == null)
                return false;
            if (_notifyDefCache.TryGetValue(def, out bool cached))
                return cached;

            bool result = !IsExcludedThingDef(def, _settings.excludedThingDefs)
                && IsCategorySet(def, _settings.notifyByCategory);
            _notifyDefCache[def] = result;
            return result;
        }

        public override void MapComponentTick()
        {
            // Fast path: 0 iterations when nothing is pending
            if (_pending.Count == 0)
                return;

            int ticksGame = _tickManager.TicksGame;
            if (ticksGame < _nextReadyTick)
                return;

            EnsureCacheFresh();

            Faction playerFaction = Faction.OfPlayer;
            bool allowEnabled = _settings.allowByCategory.Count > 0;
            bool notifyEnabled = _settings.notifyByCategory.Count > 0;

            _nextReadyTick = ProcessPendingQueue(
                pending: _pending,
                pendingSet: _pendingSet,
                allowedAlready: _allowedAlready,
                notifiedAlready: _notifiedAlready,
                ticksGame: ticksGame,
                allowEnabled: allowEnabled,
                notifyEnabled: notifyEnabled,
                allowBlueprints: _settings.allowBlueprints,
                isBlueprint: t => t is Blueprint,
                shouldConsiderBlueprint: bp => !bp.Destroyed
                    && bp.Spawned
                    && bp.Faction == playerFaction
                    && bp.IsForbidden(playerFaction)
                    && !bp.Fogged(),
                shouldConsiderItem: thing =>
                {
                    bool isCorpse = thing is Corpse;
                    int timeOfDeath = isCorpse ? ((Corpse)thing).timeOfDeath : 0;
                    return ShouldConsiderThing(
                        isDestroyed: thing.Destroyed || !thing.Spawned,
                        isForbidden: thing.IsForbidden(playerFaction),
                        isFogged: thing.Fogged(),
                        isCorpse: isCorpse,
                        ticksGame: ticksGame,
                        timeOfDeath: timeOfDeath
                    );
                },
                matchesAllow: thing => ShouldAllowDefCached(thing.def),
                matchesNotify: thing => ShouldNotifyDefCached(thing.def),
                allowAction: thing => thing.SetForbidden(value: false, warnOnFail: false),
                notifyAction: thing => Messages.Message(text: $"Spotted: {thing.LabelShort}", lookTargets: thing, def: MessageTypeDefOf.NeutralEvent)
            );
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
                && (!isCorpse || ticksGame - timeOfDeath > k_corpse_age_delay);
        }

        internal static int ProcessPendingQueue<T>(
            List<PendingThing<T>> pending,
            HashSet<T> pendingSet,
            HashSet<T> allowedAlready,
            HashSet<T> notifiedAlready,
            int ticksGame,
            bool allowEnabled,
            bool notifyEnabled,
            bool allowBlueprints,
            Func<T, bool> isBlueprint,
            Func<T, bool> shouldConsiderBlueprint,
            Func<T, bool> shouldConsiderItem,
            Func<T, bool> matchesAllow,
            Func<T, bool> matchesNotify,
            Action<T> allowAction,
            Action<T> notifyAction) where T : class
        {
            int nextReady = int.MaxValue;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                PendingThing<T> entry = pending[i];
                if (entry.ReadyTick > ticksGame)
                {
                    if (entry.ReadyTick < nextReady)
                        nextReady = entry.ReadyTick;
                    continue;
                }

                pending.RemoveAt(i);
                pendingSet.Remove(entry.Item);

                T item = entry.Item;
                if (item == null)
                    continue;

                if (isBlueprint(item))
                {
                    if (allowBlueprints && !allowedAlready.Contains(item) && shouldConsiderBlueprint(item))
                    {
                        allowedAlready.Add(item);
                        allowAction(item);
                    }
                    continue;
                }

                if ((!allowEnabled && !notifyEnabled) || !shouldConsiderItem(item))
                    continue;

                if (allowEnabled && !allowedAlready.Contains(item) && matchesAllow(item))
                {
                    allowedAlready.Add(item);
                    allowAction(item);
                }

                if (notifyEnabled && !notifiedAlready.Contains(item) && matchesNotify(item))
                {
                    notifiedAlready.Add(item);
                    notifyAction(item);
                }
            }

            return nextReady;
        }

        internal static bool IsExcludedThingDef(in ThingDef thingDef, in HashSet<string> excludedDefs)
        {
            return thingDef != null
                && excludedDefs != null
                && excludedDefs.Count > 0
                && !string.IsNullOrEmpty(thingDef.defName)
                && excludedDefs.Contains(thingDef.defName);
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

        public override void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                _allowedAlready?.RemoveWhere(o => o == null || o.Destroyed);
                _notifiedAlready?.RemoveWhere(o => o == null || o.Destroyed);
                _pendingScribe = new List<Thing>(_pending.Count);
                for (int i = 0; i < _pending.Count; i++)
                {
                    Thing t = _pending[i].Item;
                    if (t != null && !t.Destroyed)
                        _pendingScribe.Add(t);
                }
            }

            Scribe_Values.Look(ref _initializedOnMap, nameof(_initializedOnMap), defaultValue: false);
            Scribe_Collections.Look(ref _allowedAlready, false, nameof(_allowedAlready), LookMode.Reference);
            Scribe_Collections.Look(ref _notifiedAlready, false, nameof(_notifiedAlready), LookMode.Reference);
            Scribe_Collections.Look(ref _pendingScribe, nameof(_pendingScribe), LookMode.Reference);

            if (_allowedAlready == null) _allowedAlready = new HashSet<Thing>();
            if (_notifiedAlready == null) _notifiedAlready = new HashSet<Thing>();

            if (Scribe.mode == LoadSaveMode.Saving)
                _pendingScribe = null;

            base.ExposeData();
        }

    }
}
