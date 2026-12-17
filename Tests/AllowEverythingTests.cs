using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using RimWorld;
using Verse;
using Xunit;

namespace AllowEverything.Tests
{
	public class AllowEverythingTests
	{
		static readonly string ModRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

		static void EnsurePrefsInitialized()
		{
			var dataField = typeof(Prefs).GetField("data", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
			if (dataField != null && dataField.GetValue(null) == null)
				dataField.SetValue(null, Activator.CreateInstance(dataField.FieldType));
		}

		static (ThingCategoryDef root, ThingCategoryDef weapons, ThingCategoryDef weaponsMelee, ThingCategoryDef foods, ThingCategoryDef insectJellyCat) CreateCategoryTree()
		{
			var root = new ThingCategoryDef { defName = "Root", label = "root" };
			var weapons = new ThingCategoryDef { defName = "Weapons", label = "weapons", parent = root };
			var weaponsMelee = new ThingCategoryDef { defName = "WeaponsMelee", label = "melee weapons", parent = weapons };
			var foods = new ThingCategoryDef { defName = "Foods", label = "foods", parent = root };
			var insectJellyCat = new ThingCategoryDef { defName = "FoodRaw", label = "raw food", parent = foods };

			root.childCategories.Add(weapons);
			root.childCategories.Add(foods);
			weapons.childCategories.Add(weaponsMelee);
			foods.childCategories.Add(insectJellyCat);

			return (root, weapons, weaponsMelee, foods, insectJellyCat);
		}

		// ============================================================
		// 1. Category hierarchy & SetCategoryAndDescendants
		// ============================================================

		[Fact]
		public void IsCategorySet_MatchesDirectCategoryAndAncestors()
		{
			var (_, weapons, weaponsMelee, foods, _) = CreateCategoryTree();
			var monosword = new ThingDef { defName = "MeleeWeapon_MonoSword", thingCategories = new List<ThingCategoryDef> { weaponsMelee } };

			Assert.True(AllowEverythingMapComponent.IsCategorySet(monosword, new HashSet<string> { "WeaponsMelee" }));
			Assert.True(AllowEverythingMapComponent.IsCategorySet(monosword, new HashSet<string> { "Weapons" }));
			Assert.True(AllowEverythingMapComponent.IsCategorySet(monosword, new HashSet<string> { "Root" }));
			Assert.False(AllowEverythingMapComponent.IsCategorySet(monosword, new HashSet<string> { foods.defName }));
			Assert.False(AllowEverythingMapComponent.IsCategorySet(monosword, new HashSet<string>()));
		}

		[Fact]
		public void IsCategorySet_NullDefOrNullCategories_ReturnsFalseSafely()
		{
			ThingDef nullDef = null!;
			var noCatDef = new ThingDef { defName = "MysteryItem", thingCategories = null };
			var enabled = new HashSet<string> { "Root", "Weapons" };

			Assert.False(AllowEverythingMapComponent.IsCategorySet(nullDef, enabled));
			Assert.False(AllowEverythingMapComponent.IsCategorySet(noCatDef, enabled));
		}

		[Fact]
		public void SetCategoryAndDescendants_TogglesEntireSubtreeWithoutAffectingSiblings()
		{
			var (root, weapons, weaponsMelee, foods, foodRaw) = CreateCategoryTree();
			var set = new HashSet<string>();

			AllowEverythingMod.SetCategoryAndDescendants(root, true, set);
			Assert.Contains(weapons.defName, set);
			Assert.Contains(weaponsMelee.defName, set);
			Assert.Contains(foods.defName, set);
			Assert.Contains(foodRaw.defName, set);

			AllowEverythingMod.SetCategoryAndDescendants(foods, false, set);
			Assert.DoesNotContain(foods.defName, set);
			Assert.DoesNotContain(foodRaw.defName, set);
			Assert.Contains(weapons.defName, set);
			Assert.Contains(weaponsMelee.defName, set);
		}

		// ============================================================
		// 2. Scan workflow, dropped weapon re-allow, permanent forbid, corpse delay
		// ============================================================

		sealed class FakeThing
		{
			public ThingDef Def = null!;
			public bool Destroyed = false;
			public bool Spawned = true;
			public bool Forbidden = true;
			public bool Fogged = false;
			public bool IsCorpse = false;
			public int TimeOfDeath = 0;
		}

		[Fact]
		public void ProcessThings_DroppedWeaponPickedUpAndReDropped_IsAllowedAgain()
		{
			// Directly tests the #1 Steam bug report: colonist picks up a previously allowed weapon,
			// later gets hurt / panics and drops it forbidden -> mod MUST allow it again!
			var (_, _, weaponsMelee, _, _) = CreateCategoryTree();
			var swordDef = new ThingDef { defName = "MeleeWeapon_MonoSword", thingCategories = new List<ThingCategoryDef> { weaponsMelee } };

			var sword = new FakeThing { Def = swordDef, Spawned = true, Forbidden = true };
			var allowedAlready = new HashSet<FakeThing>();
			var notifiedAlready = new HashSet<FakeThing>();
			var allowCats = new HashSet<string> { "Weapons" };
			var notifyCats = new HashSet<string> { "Weapons" };

			int allowCalls = 0, notifyCalls = 0;

			void RunCycle(int ticksGame, params FakeThing[] spawnedOnMap)
			{
				AllowEverythingMapComponent.ProcessThings(
					items: spawnedOnMap,
					allowedAlready: allowedAlready,
					notifiedAlready: notifiedAlready,
					allowByCategory: allowCats,
					notifyByCategory: notifyCats,
					shouldPrune: t => t == null || t.Destroyed || !t.Spawned,
					shouldConsider: t => AllowEverythingMapComponent.ShouldConsiderThing(t.Destroyed, t.Forbidden, t.Fogged, t.IsCorpse, ticksGame, t.TimeOfDeath),
					getDef: t => t.Def,
					allowAction: t => { t.Forbidden = false; allowCalls++; },
					notifyAction: t => { notifyCalls++; }
				);
			}

			// Cycle 1: sword dropped by raider -> allowed & notified
			RunCycle(5000, sword);
			Assert.False(sword.Forbidden);
			Assert.Equal(1, allowCalls);
			Assert.Equal(1, notifyCalls);
			Assert.Contains(sword, allowedAlready);

			// Colonist equips the sword -> no longer spawned on map
			sword.Spawned = false;

			// Cycle 2: pruning cleans up unspawned sword from _allowedAlready & _notifiedAlready
			RunCycle(6234);
			Assert.DoesNotContain(sword, allowedAlready);
			Assert.DoesNotContain(sword, notifiedAlready);

			// Later colonist gets downed / flees and drops the sword as forbidden
			sword.Spawned = true;
			sword.Forbidden = true;

			// Cycle 3: sword is auto-allowed again!
			RunCycle(7468, sword);
			Assert.False(sword.Forbidden);
			Assert.Equal(2, allowCalls);
			Assert.Equal(2, notifyCalls);
		}

		[Fact]
		public void ProcessThings_PermanentForbidOnGround_NeverReAllows()
		{
			var (_, _, _, _, foodRaw) = CreateCategoryTree();
			var jellyDef = new ThingDef { defName = "InsectJelly", thingCategories = new List<ThingCategoryDef> { foodRaw } };

			var jelly = new FakeThing { Def = jellyDef, Spawned = true, Forbidden = true };
			var allowedAlready = new HashSet<FakeThing>();
			var notifiedAlready = new HashSet<FakeThing>();
			var allowCats = new HashSet<string> { "Foods" };
			var notifyCats = new HashSet<string>();

			int allowCalls = 0;

			void RunCycle()
			{
				AllowEverythingMapComponent.ProcessThings(
					items: new[] { jelly },
					allowedAlready: allowedAlready,
					notifiedAlready: notifiedAlready,
					allowByCategory: allowCats,
					notifyByCategory: notifyCats,
					shouldPrune: t => t == null || t.Destroyed || !t.Spawned,
					shouldConsider: t => AllowEverythingMapComponent.ShouldConsiderThing(t.Destroyed, t.Forbidden, t.Fogged, t.IsCorpse, 5000, 0),
					getDef: t => t.Def,
					allowAction: t => { t.Forbidden = false; allowCalls++; },
					notifyAction: _ => { }
				);
			}

			// Cycle 1: allowed
			RunCycle();
			Assert.False(jelly.Forbidden);
			Assert.Equal(1, allowCalls);

			// Player manually forbids it while it stays on the ground (Spawned == true)
			jelly.Forbidden = true;

			// Cycle 2 & 3: stays forbidden permanently!
			RunCycle();
			RunCycle();
			Assert.True(jelly.Forbidden);
			Assert.Equal(1, allowCalls);
		}

		[Fact]
		public void ShouldConsiderThing_RespectsCorpseAgeDelayOnlyForCorpses()
		{
			int delay = AllowEverythingMapComponent.k_corpse_age_delay;

			// Non-corpse item: allowed immediately even at age 0
			Assert.True(AllowEverythingMapComponent.ShouldConsiderThing(false, true, false, isCorpse: false, ticksGame: 100, timeOfDeath: 100));

			// Corpse: skipped at age <= delay, allowed at age > delay
			Assert.False(AllowEverythingMapComponent.ShouldConsiderThing(false, true, false, isCorpse: true, ticksGame: 5000, timeOfDeath: 5000 - delay));
			Assert.True(AllowEverythingMapComponent.ShouldConsiderThing(false, true, false, isCorpse: true, ticksGame: 5000, timeOfDeath: 5000 - delay - 1));

			// Destroyed, not forbidden, or fogged -> rejected
			Assert.False(AllowEverythingMapComponent.ShouldConsiderThing(true, true, false, false, 5000, 0));
			Assert.False(AllowEverythingMapComponent.ShouldConsiderThing(false, false, false, false, 5000, 0));
			Assert.False(AllowEverythingMapComponent.ShouldConsiderThing(false, true, true, false, 5000, 0));
		}

		[Fact]
		public void ProcessThings_BothCategorySetsEmpty_DoesNothingAndDoesNotPrune()
		{
			var dummy = new FakeThing { Spawned = false };
			var allowedAlready = new HashSet<FakeThing> { dummy };
			var notifiedAlready = new HashSet<FakeThing>();
			int calls = 0;

			AllowEverythingMapComponent.ProcessThings(
				items: new[] { dummy },
				allowedAlready: allowedAlready,
				notifiedAlready: notifiedAlready,
				allowByCategory: new HashSet<string>(),
				notifyByCategory: new HashSet<string>(),
				shouldPrune: t => !t.Spawned,
				shouldConsider: _ => true,
				getDef: t => t.Def,
				allowAction: _ => calls++,
				notifyAction: _ => calls++
			);

			Assert.Equal(0, calls);
			Assert.Contains(dummy, allowedAlready);
		}

		[Fact]
		public void ProcessThings_ExcludedThingDefBlacklist_BlocksInsectJellyWhileAllowingOtherFoods()
		{
			var (_, _, _, _, foodRaw) = CreateCategoryTree();
			var jellyDef = new ThingDef { defName = "InsectJelly", label = "insect jelly", thingCategories = new List<ThingCategoryDef> { foodRaw } };
			var berriesDef = new ThingDef { defName = "RawBerries", label = "berries", thingCategories = new List<ThingCategoryDef> { foodRaw } };

			var jelly = new FakeThing { Def = jellyDef, Spawned = true, Forbidden = true };
			var berries = new FakeThing { Def = berriesDef, Spawned = true, Forbidden = true };
			var allowedAlready = new HashSet<FakeThing>();
			var notifiedAlready = new HashSet<FakeThing>();
			var allowCats = new HashSet<string> { "Foods" };
			var notifyCats = new HashSet<string> { "Foods" };
			var excluded = new HashSet<string> { "InsectJelly" };
			int notifyCalls = 0;

			AllowEverythingMapComponent.ProcessThings(
				items: new[] { jelly, berries },
				allowedAlready: allowedAlready,
				notifiedAlready: notifiedAlready,
				allowByCategory: allowCats,
				notifyByCategory: notifyCats,
				shouldPrune: t => !t.Spawned,
				shouldConsider: t => t.Forbidden,
				getDef: t => t.Def,
				allowAction: t => t.Forbidden = false,
				notifyAction: _ => notifyCalls++,
				excludedThingDefs: excluded
			);

			Assert.True(jelly.Forbidden);
			Assert.False(berries.Forbidden);
			Assert.Equal(1, notifyCalls);
			Assert.DoesNotContain(jelly, allowedAlready);
		}

		[Fact]
		public void FilterExcludedCandidates_SearchesByLabelAndDefNameAndSortsExcludedFirst()
		{
			var jelly = new ThingDef { defName = "InsectJelly", label = "insect jelly", category = ThingCategory.Item, alwaysHaulable = true };
			var berries = new ThingDef { defName = "RawBerries", label = "berries", category = ThingCategory.Item, alwaysHaulable = true };
			var wall = new ThingDef { defName = "Wall", label = "wall", category = ThingCategory.Building, alwaysHaulable = false };

			var excluded = new HashSet<string> { "InsectJelly" };

			var all = AllowEverythingMod.FilterExcludedCandidates(new[] { berries, wall, jelly }, "", excluded);
			Assert.Equal(new[] { "InsectJelly", "RawBerries" }, all.Select(d => d.defName));

			var filtered = AllowEverythingMod.FilterExcludedCandidates(new[] { berries, wall, jelly }, "jelly", excluded);
			Assert.Single(filtered);
			Assert.Equal("InsectJelly", filtered[0].defName);
		}

		[Fact]
		public void ProcessBlueprints_AllowsForbiddenPlayerBlueprintsOnceAndRespectsToggle()
		{
			var wallBp = new FakeThing { Spawned = true, Forbidden = true };
			var allowedAlready = new HashSet<FakeThing>();
			int calls = 0;

			// Disabled by default -> does nothing
			AllowEverythingMapComponent.ProcessBlueprints(
				new[] { wallBp }, allowedAlready, allowBlueprints: false,
				bp => bp.Forbidden, bp => { bp.Forbidden = false; calls++; });
			Assert.True(wallBp.Forbidden);
			Assert.Equal(0, calls);

			// Enabled -> allows forbidden rebuild blueprint once
			AllowEverythingMapComponent.ProcessBlueprints(
				new[] { wallBp }, allowedAlready, allowBlueprints: true,
				bp => bp.Forbidden, bp => { bp.Forbidden = false; calls++; });
			Assert.False(wallBp.Forbidden);
			Assert.Equal(1, calls);

			// Player manually forbids blueprint again -> stays forbidden
			wallBp.Forbidden = true;
			AllowEverythingMapComponent.ProcessBlueprints(
				new[] { wallBp }, allowedAlready, allowBlueprints: true,
				bp => bp.Forbidden, bp => { bp.Forbidden = false; calls++; });
			Assert.True(wallBp.Forbidden);
			Assert.Equal(1, calls);
		}

		[Fact]
		public void ProcessThings_PreviouslyAllowedItemManuallyForbidden_RespectedOnFirstClickWithoutBreakingDroppedWeapons()
		{
			var (_, _, weaponsMelee, _, foodRaw) = CreateCategoryTree();
			var medsDef = new ThingDef { defName = "MedicineUltratech", thingCategories = new List<ThingCategoryDef> { foodRaw } };
			var swordDef = new ThingDef { defName = "MeleeWeapon_MonoSword", thingCategories = new List<ThingCategoryDef> { weaponsMelee } };

			var meds = new FakeThing { Def = medsDef, Spawned = true, Forbidden = false };
			var sword = new FakeThing { Def = swordDef, Spawned = true, Forbidden = true };
			var allowedAlready = new HashSet<FakeThing>();
			var notifiedAlready = new HashSet<FakeThing>();
			var seenAllowed = new HashSet<FakeThing>();
			var allowCats = new HashSet<string> { "Root" };
			var notifyCats = new HashSet<string>();

			void RunCycle(params FakeThing[] spawned)
			{
				AllowEverythingMapComponent.ProcessThings(
					items: spawned,
					allowedAlready: allowedAlready,
					notifiedAlready: notifiedAlready,
					allowByCategory: allowCats,
					notifyByCategory: notifyCats,
					shouldPrune: t => !t.Spawned || t.Destroyed,
					shouldConsider: t => t.Forbidden,
					getDef: t => t.Def,
					allowAction: t => t.Forbidden = false,
					notifyAction: _ => { },
					seenAllowed: seenAllowed,
					isForbidden: t => t.Forbidden
				);
			}

			// Cycle 1: meds are allowed (recorded in seenAllowed); freshly dropped sword is allowed by mod
			RunCycle(meds, sword);
			Assert.Contains(meds, seenAllowed);
			Assert.False(sword.Forbidden);

			// Player manually forbids meds ONCE; colonist picks up sword (Spawned=false)
			meds.Forbidden = true;
			sword.Spawned = false;

			// Cycle 2: meds stay forbidden on the very first click; sword pruned from tracking
			RunCycle(meds);
			Assert.True(meds.Forbidden);
			Assert.Contains(meds, allowedAlready);
			Assert.DoesNotContain(sword, allowedAlready);
			Assert.DoesNotContain(sword, seenAllowed);

			// Colonist drops sword again forbidden -> sword IS auto-allowed, meds STAY forbidden!
			sword.Spawned = true;
			sword.Forbidden = true;
			RunCycle(meds, sword);
			Assert.True(meds.Forbidden);
			Assert.False(sword.Forbidden);
		}

		[Fact]
		public void AdvanceTick_FiresExactlyEveryDelayTicksAndResets()
		{
			int ticks = 0;
			int triggers = 0;
			for (int i = 0; i < AllowEverythingMapComponent.k_num_ticks_delay * 4; i++)
			{
				if (AllowEverythingMapComponent.AdvanceTick(ref ticks))
					triggers++;
			}

			Assert.Equal(4, triggers);
			Assert.Equal(0, ticks);
		}

		// ============================================================
		// 3. Settings validation, Scribe XML round-trip & Settings UI layout math
		// ============================================================

		[Fact]
		public void Settings_Validate_InitializesDefaultsWhenNullAndPreservesExisting()
		{
			var (root, weapons, weaponsMelee, foods, foodRaw) = CreateCategoryTree();
			var s = new AllowEverythingModSettings();

			s.Validate(root.childCategories);

			Assert.NotNull(s.allowByCategory);
			Assert.NotNull(s.notifyByCategory);
			Assert.Contains(weapons.defName, s.allowByCategory);
			Assert.Contains(weaponsMelee.defName, s.allowByCategory);
			Assert.Contains(foods.defName, s.allowByCategory);
			Assert.Contains(foodRaw.defName, s.allowByCategory);
			Assert.Empty(s.notifyByCategory);

			// User unchecks Foods -> subsequent Validate must NOT re-add it
			s.allowByCategory.Remove(foods.defName);
			s.Validate(root.childCategories);
			Assert.DoesNotContain(foods.defName, s.allowByCategory);

			// User clicks "Select nothing" -> stays empty because hasInitializedCategories is already true
			s.allowByCategory.Clear();
			s.Validate(root.childCategories);
			Assert.Empty(s.allowByCategory);
		}

		[Fact]
		public void Settings_EarlyLoadBeforeDefsExist_PopulatesAllCategoriesOnceRootIsLoaded()
		{
			EnsurePrefsInitialized();
			var (root, weapons, weaponsMelee, foods, foodRaw) = CreateCategoryTree();

			string tmpFile = Path.Combine(Path.GetTempPath(), $"ae_early_load_{Guid.NewGuid():N}.xml");
			try
			{
				// Simulate fresh install or empty saved config loaded during Mod constructor BEFORE XML Defs exist (Root == null)
				ThingCategoryDefOf.Root = null;
				File.WriteAllText(tmpFile, "<?xml version=\"1.0\" encoding=\"utf-8\"?><ModSettings><allowByCategory /></ModSettings>");

				var loaded = new AllowEverythingModSettings();
				Scribe.loader.InitLoading(tmpFile);
				loaded.ExposeData();
				Scribe.loader.FinalizeLoading();

				// Even if Validate() is called while Root is still null, it must not lock in an empty set
				loaded.Validate();
				Assert.False(loaded.hasInitializedCategories);

				// Once RimWorld finishes loading XML Defs, Validate() populates all categories!
				ThingCategoryDefOf.Root = root;
				loaded.Validate();

				Assert.True(loaded.hasInitializedCategories);
				Assert.Contains(weapons.defName, loaded.allowByCategory);
				Assert.Contains(weaponsMelee.defName, loaded.allowByCategory);
				Assert.Contains(foods.defName, loaded.allowByCategory);
				Assert.Contains(foodRaw.defName, loaded.allowByCategory);
			}
			finally
			{
				if (File.Exists(tmpFile)) File.Delete(tmpFile);
			}
		}

		[Fact]
		public void Settings_RealScribeRoundTrip_PersistsCategoriesAndHandlesEmptyXml()
		{
			EnsurePrefsInitialized();
			var (root, _, _, _, _) = CreateCategoryTree();
			ThingCategoryDefOf.Root = root;

			string tmpFile = Path.Combine(Path.GetTempPath(), $"ae_settings_{Guid.NewGuid():N}.xml");
			try
			{
				var saved = new AllowEverythingModSettings
				{
					allowByCategory = new HashSet<string> { "Weapons", "WeaponsMelee" },
					notifyByCategory = new HashSet<string> { "WeaponsMelee" }
				};

				Scribe.saver.InitSaving(tmpFile, "ModSettings");
				saved.ExposeData();
				Scribe.saver.FinalizeSaving();

				var loaded = new AllowEverythingModSettings();
				Scribe.loader.InitLoading(tmpFile);
				loaded.ExposeData();
				Scribe.loader.FinalizeLoading();

				Assert.Equal(new[] { "Weapons", "WeaponsMelee" }, loaded.allowByCategory.OrderBy(x => x));
				Assert.Equal(new[] { "WeaponsMelee" }, loaded.notifyByCategory.OrderBy(x => x));

				// Also test loading an empty XML file (fresh install / wiped settings)
				File.WriteAllText(tmpFile, "<?xml version=\"1.0\" encoding=\"utf-8\"?><ModSettings />");
				var emptyLoaded = new AllowEverythingModSettings();
				Scribe.loader.InitLoading(tmpFile);
				emptyLoaded.ExposeData();
				Scribe.loader.FinalizeLoading();
				emptyLoaded.Validate();

				Assert.NotNull(emptyLoaded.allowByCategory);
				Assert.NotNull(emptyLoaded.notifyByCategory);
				Assert.NotEmpty(emptyLoaded.allowByCategory);
			}
			finally
			{
				if (File.Exists(tmpFile)) File.Delete(tmpFile);
			}
		}

		[Theory]
		[InlineData(420f)]
		[InlineData(480f)]
		[InlineData(540f)]
		[InlineData(600f)]
		[InlineData(720f)]
		[InlineData(1080f)]
		public void SettingsUiLayout_BothListsAndSelectButtonsAlwaysFitInsideWindowRect(float rectHeight)
		{
			float scrollHeight = AllowEverythingMod.CalculateScrollHeight(rectHeight);
			Assert.True(scrollHeight >= AllowEverythingMod.MinScrollHeight);

			// Total height used: 2 scroll views + reserved height (3 gap lines + 2 titles + 2 button rows + spacing)
			float totalHeight = (scrollHeight * 2f) + AllowEverythingMod.SettingsReservedHeight;
			Assert.True(totalHeight <= rectHeight + 0.01f, $"Layout overflowed rectHeight={rectHeight}: totalHeight={totalHeight}");

			float contentHeight = AllowEverythingMod.CalculateContentHeight(scrollHeight, lineHeight: 22f, verticalSpacing: 2f, numCategories: 40);
			Assert.True(contentHeight >= scrollHeight);
		}

		// ============================================================
		// 4. Packaging & RimWorld 1.7 binary compatibility
		// ============================================================

		[Fact]
		public void AboutXml_IsValidAndDeclaresRimWorld17Support()
		{
			string path = Path.Combine(ModRoot, "About", "About.xml");
			Assert.True(File.Exists(path));

			var doc = XDocument.Load(path);
			var meta = doc.Element("ModMetaData");
			Assert.NotNull(meta);
			Assert.Equal("AndrewRaphaelLukasik.AllowEverything", meta!.Element("packageId")?.Value);

			var versions = meta.Element("supportedVersions")!.Elements("li").Select(e => e.Value).ToList();
			Assert.Contains("1.7", versions);
			Assert.Contains("1.6", versions);
		}

		[Fact]
		public void CompiledAssembly17_ExistsCleanlyAndHasNoTaskRunOrUnresolvedRefs()
		{
			string asmDir = Path.Combine(ModRoot, "1.7", "Assemblies");
			Assert.True(Directory.Exists(asmDir));

			var files = Directory.GetFiles(asmDir).Select(Path.GetFileName).ToList();
			Assert.Single(files);
			Assert.Equal("AllowEverything.dll", files[0]);

			Assembly asm = typeof(AllowEverythingMapComponent).Assembly;
			foreach (var type in asm.GetTypes())
			{
				foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
				{
					if (!method.IsAbstract && !method.ContainsGenericParameters)
						RuntimeHelpers.PrepareMethod(method.MethodHandle);
				}
			}

			using var fs = File.OpenRead(Path.Combine(asmDir, "AllowEverything.dll"));
			using var pe = new PEReader(fs);
			var md = pe.GetMetadataReader();
			var referencedTypeNamespaces = md.TypeReferences
				.Select(h => md.GetString(md.GetTypeReference(h).Namespace))
				.ToList();
			Assert.DoesNotContain(referencedTypeNamespaces, ns => ns.StartsWith("System.Threading.Tasks", StringComparison.Ordinal));
		}
	}
}
