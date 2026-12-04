using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI.Group;
using Verse.Grammar;

namespace LIK
{
    /// <summary>
    /// KNIGHT QUESTS (user 2026-12-03: 'lets get some quests done' - all four picked):
    ///  - Mechanicus requisition: a loyal Knight house asks for war materiel by caravan; pays in Knight weapons / STC fragments / a Throne relic.
    ///  - Recover a fallen Knight: a wrecked, crewless Knight lies on a site (often watched by scavengers); bring it home and it is yours.
    ///  - Freeblade: a lone Knight and its noble offer their service; sometimes the renegades who hunt them follow.
    ///  - House summons: the house calls your Knights to storm a renegade (or other enemy) stronghold beside its own Knights.
    /// Each is a QuestScriptDef (Defs/Quests/LIK_Quests.xml) whose root is one of the nodes below; the XML only holds the names and texts.
    /// </summary>
    public static class KnightQuestUtil
    {
        public static bool Loyal(Faction f) => f != null && !f.IsPlayer && !f.defeated && KnightHouseUtil.IsKnightHouse(f) && !KnightHouseUtil.IsRenegade(f) && !f.HostileTo(Faction.OfPlayer);

        public static Faction LoyalHouse() => Find.FactionManager.AllFactionsListForReading.Where(Loyal).OrderBy(f => -f.PlayerGoodwill).FirstOrDefault();

        public static Faction RenegadeHouse() => Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.defeated && KnightHouseUtil.IsRenegade(f));

        public static KnightClassDef Class(string part) => DefDatabase<KnightClassDef>.AllDefsListForReading.FirstOrDefault(c => c.defName.Contains(part) && c.vehicle != null);

        public static bool PlayerHasKnights()
        {
            foreach (Map m in Find.Maps)
                if (m.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).OfType<VehiclePawn>().Any(v => KnightLoadout.ClassFor(v.VehicleDef) != null)) return true;
            foreach (Map m in Find.Maps)
                if (m.listerBuildings.allBuildingsColonist.OfType<Building_KnightHangar>().Any(h => h.StowedKnight != null)) return true;
            return false;
        }

        /// <summary>Every part at a random share of its health (the reactor at its own), magazines and tank partly spent.</summary>
        public static void Wreck(VehiclePawn v, FloatRange parts, float reactor, float ammo, float fuelShare)
        {
            var hp = AccessTools.FieldRefAccess<VehicleComponent, float>("health");
            if (v.statHandler?.components != null)
                foreach (VehicleComponent comp in v.statHandler.components)
                {
                    if (comp?.props == null) continue;
                    hp(comp) = comp.props.health * (comp.props.key == "Reactor" ? reactor : parts.RandomInRange);
                }
            v.statHandler?.MarkAllDirty();
            if (v.CompVehicleTurrets != null)
                foreach (VehicleTurret t in v.CompVehicleTurrets.Turrets)
                    if (t.def.ammunition != null && t.def.magazineCapacity > 0 && t.def.magazineCapacity < 500) t.SetMagazineCount(Mathf.Max(1, Mathf.RoundToInt(t.def.magazineCapacity * ammo)));
            CompFueledTravel fuel = v.CompFueledTravel;
            if (fuel != null) { float want = fuel.FuelCapacity * fuelShare; if (fuel.Fuel > want) fuel.ConsumeFuel(fuel.Fuel - want); else fuel.Refuel(want - fuel.Fuel); }
        }

        // ------------------------------------------------------------------ rewards
        /// <summary>A Knight weapon the player may forge (not a lost STC pattern unless 'lost' is allowed).</summary>
        static Thing Weapon(bool lost)
        {
            var defs = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.defName.StartsWith(STCUtil.WeaponPrefix) && (lost || !STCUtil.WeaponLocked(d))).ToList();
            return defs.Count == 0 ? null : ThingMaker.MakeThing(defs.RandomElement());
        }

        static List<Thing> Fragments(int n)
        {
            var need = STCUtil.AllSTCDefs.Where(d => STCUtil.NeedsFragment(STCUtil.KeyOf(d))).ToList();
            var pool = need.Count > 0 ? need : STCUtil.AllSTCDefs;
            if (pool.Count == 0) return new List<Thing>();
            Thing t = ThingMaker.MakeThing(pool.RandomElement());
            t.stackCount = Mathf.Clamp(n, 1, t.def.stackLimit);
            return new List<Thing> { t };
        }

        static Thing ThroneRelic()
        {
            if (SpiritDefOf.LIK_ThroneRelic == null) return null;
            KnightClassDef c = DefDatabase<KnightClassDef>.AllDefsListForReading.Where(k => k.vehicle != null && !k.defName.Contains("Acastus")).RandomElementWithFallback();
            Thing relic = ThingMaker.MakeThing(SpiritDefOf.LIK_ThroneRelic);
            CompThroneRelic rc = relic.TryGetComp<CompThroneRelic>();
            if (rc == null || c == null) return null;
            rc.spirit = SpiritUtil.Generate(); rc.classDefName = c.defName;
            return relic;
        }

        static List<Thing> Materiel(float value)
        {
            var l = new List<Thing>();
            Thing pl = ThingMaker.MakeThing(ThingDefOf.Plasteel); pl.stackCount = Mathf.Clamp(Mathf.RoundToInt(value * 0.5f / pl.MarketValue), 10, 400); l.Add(pl);
            Thing co = ThingMaker.MakeThing(ThingDefOf.ComponentIndustrial); co.stackCount = Mathf.Clamp(Mathf.RoundToInt(value * 0.5f / co.MarketValue), 3, 60); l.Add(co);
            return l;
        }

        /// <summary>2-3 reward packages for the player to pick from, worth about 'value'.</summary>
        public static List<List<Thing>> Packages(float value)
        {
            var p = new List<List<Thing>>();
            Thing w = Weapon(value > 4000f && Rand.Chance(0.25f));
            if (w != null) p.Add(new List<Thing> { w });
            List<Thing> f = Fragments(value > 3000f ? 2 : 1);
            if (f.Count > 0) p.Add(f);
            Thing r = value > 2500f && Rand.Chance(0.4f) ? ThroneRelic() : null;
            p.Add(r != null ? new List<Thing> { r } : Materiel(value));
            return p;
        }

        /// <summary>A reward choice (one Reward_Items per package) given on rawSignal: by drop pod at the map, or into the caravan that earned it.</summary>
        public static void GiveChoice(List<List<Thing>> packages, string rawSignal, bool caravan, Faction giver)
        {
            Slate slate = QuestGen.slate;
            string old = slate.Get<string>("inSignal");
            string sig = rawSignal == null ? old : QuestGenUtility.HardcodedSignalWithQuestID(rawSignal);
            slate.Set("inSignal", sig);
            try
            {
                var choice = new QuestPart_Choice { inSignalChoiceUsed = sig };
                var parms = new RewardsGeneratorParams { giveToCaravan = caravan, giverFaction = giver };
                foreach (List<Thing> pack in packages.Where(x => x != null && x.Count > 0))
                {
                    var reward = new Reward_Items();
                    reward.items.AddRange(pack);
                    var c = new QuestPart_Choice.Choice();
                    c.rewards.Add(reward);
                    foreach (QuestPart part in reward.GenerateQuestParts(choice.choices.Count, parms, null, null, null, null))
                    {
                        QuestGen.quest.AddPart(part);
                        c.questParts.Add(part);
                    }
                    choice.choices.Add(c);
                }
                if (choice.choices.Count > 0) QuestGen.quest.AddPart(choice);
            }
            finally { slate.Set("inSignal", old); }
        }

        public static void Text(string key, string value) { QuestGen.AddQuestDescriptionRules(new List<Rule> { new Rule_String(key, value) }); QuestGen.AddQuestNameRules(new List<Rule> { new Rule_String(key, value) }); }

        public static Map HomeMap() => QuestGen_Get.GetMap(false, null, false);
    }

    // ====================================================================== 1. MECHANICUS REQUISITION
    public class QuestNode_Root_LIK_Requisition : QuestNode
    {
        const int MaxTiles = 60;
        static readonly (string def, IntRange count)[] Wants =
        {
            ("Plasteel", new IntRange(120, 260)),
            ("ComponentIndustrial", new IntRange(15, 30)),
            ("Uranium", new IntRange(80, 160)),
            ("Steel", new IntRange(600, 1100)),
            ("Chemfuel", new IntRange(250, 500)),
            ("ComponentSpacer", new IntRange(3, 6)),
        };

        static Settlement Pick(Map map)
        {
            if (map == null) return null;
            return Find.WorldObjects.Settlements
                .Where(s => KnightQuestUtil.Loyal(s.Faction) && s.Faction.leader != null && s.Tile.Valid
                            && s.GetComponent<TradeRequestComp>() != null && !s.GetComponent<TradeRequestComp>().ActiveRequest
                            && Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Tile) <= MaxTiles)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Tile)).FirstOrDefault();
        }

        protected override bool TestRunInt(Slate slate)
        {
            Map map = slate.Get<Map>("map") ?? QuestGen_Get.GetMap(false, null, false);
            return map != null && Pick(map) != null;
        }

        protected override void RunInt()
        {
            Quest quest = QuestGen.quest; Slate slate = QuestGen.slate;
            Map map = KnightQuestUtil.HomeMap();
            Settlement s = Pick(map);
            Faction f = s.Faction;
            slate.Set("map", map); slate.Set("settlement", s); slate.Set("faction", f); slate.Set("asker", f.leader);
            var want = Wants.Where(w => DefDatabase<ThingDef>.GetNamedSilentFail(w.def) != null).RandomElement();
            ThingDef def = DefDatabase<ThingDef>.GetNamed(want.def);
            int count = want.count.RandomInRange;
            slate.Set("requestedThing", def); slate.Set("requestedThingCount", count);
            float value = def.BaseMarketValue * count;
            KnightQuestUtil.Text("requestedValue", value.ToStringMoney());
            int ticks = Mathf.RoundToInt(Rand.Range(15f, 25f) * 60000f);

            quest.AddPart(new QuestPart_InitiateTradeRequest { settlement = s, requestedThingDef = def, requestedCount = count, requestDuration = ticks, keepAfterQuestEnds = false, inSignal = slate.Get<string>("inSignal") });
            KnightQuestUtil.GiveChoice(KnightQuestUtil.Packages(value * Rand.Range(1.6f, 2.1f)), "settlement.TradeRequestFulfilled", true, f);
            quest.FactionGoodwillChange(f, 8, "settlement.TradeRequestFulfilled");
            quest.End(QuestEndOutcome.Success, 0, null, "settlement.TradeRequestFulfilled", QuestPart.SignalListenMode.OngoingOnly, true);
            quest.End(QuestEndOutcome.Fail, 0, null, "faction.BecameHostileToPlayer", QuestPart.SignalListenMode.OngoingOnly, true);
            quest.Delay(ticks, () => QuestGen_End.End(quest, QuestEndOutcome.Fail), null, null, null, false, null, null, true);
        }
    }

    // ====================================================================== 2. RECOVER A FALLEN KNIGHT
    public class QuestNode_Root_LIK_FallenKnight : QuestNode
    {
        protected override bool TestRunInt(Slate slate)
        {
            if (SitePartDefOf_LIK.LIK_FallenKnight == null || QuestGen_Get.GetMap(false, null, false) == null) return false;
            PlanetTile t;
            return TileFinder.TryFindNewSiteTile(out t, 4, 18);
        }

        protected override void RunInt()
        {
            Quest quest = QuestGen.quest; Slate slate = QuestGen.slate;
            Map map = KnightQuestUtil.HomeMap();
            slate.Set("map", map);
            float points = slate.Get("points", StorytellerUtility.DefaultThreatPointsNow(map));
            PlanetTile tile;
            if (!TileFinder.TryFindNewSiteTile(out tile, map.Tile, 4, 18)) TileFinder.TryFindNewSiteTile(out tile, 4, 18);

            // the wreck: a class that fits the colony's strength
            var classes = new List<string> { "Armiger" };
            if (points > 900f) classes.Add("Destrier");
            if (points > 1200f) { classes.Add("Questoris"); classes.Add("Cerastus"); }
            if (points > 3000f) classes.Add("Dominus");
            KnightClassDef cls = KnightQuestUtil.Class(classes.RandomElement()) ?? KnightQuestUtil.Class("Armiger");
            slate.Set("knightClass", cls.label);

            var parts = new List<SitePartDef> { SitePartDefOf_LIK.LIK_FallenKnight };
            Faction threat = null;
            if (Find.Storyteller.difficulty.allowViolentQuests && Rand.Chance(0.8f))
            {
                List<SitePartDef> tp = SiteMakerHelper.SitePartDefsWithTag("ItemStashQuestThreat").ToList();
                SitePartDef t; Faction tf;
                Faction ren = KnightQuestUtil.RenegadeHouse();
                if (ren != null && Rand.Chance(0.4f) && SiteMakerHelper.TryFindSiteParams_SingleSitePart(tp, out t, out tf, ren)) { parts.Add(t); threat = tf; }
                else if (SiteMakerHelper.TryFindSiteParams_SingleSitePart(tp, out t, out tf)) { parts.Add(t); threat = tf; }
            }
            List<SitePartDefWithParams> withParams;
            SiteMakerHelper.GenerateDefaultParams(points, tile, threat, parts, out withParams);
            Site site = QuestGen_Sites.GenerateSite(withParams, tile, threat);
            slate.Set("site", site);
            slate.Set("guarded", threat != null);
            if (threat != null) slate.Set("siteFaction", threat);
            quest.SpawnWorldObject(site);

            var track = new QuestPart_LIK_FallenKnight { inSignalEnable = slate.Get<string>("inSignal"), site = site, classDefName = cls.defName };
            quest.AddPart(track);
            quest.WorldObjectTimeout(site, Rand.RangeInclusive(12, 25) * 60000, null, "site.MapGenerated");
        }
    }

    /// <summary>Spawns the wreck when the site's map is made, and ends the quest: Knight on a player home map = success, destroyed = fail.</summary>
    public class QuestPart_LIK_FallenKnight : QuestPartActivable
    {
        public Site site;
        public string classDefName;
        public VehiclePawn knight;
        bool spawned;

        public override IEnumerable<GlobalTargetInfo> QuestLookTargets
        {
            get
            {
                foreach (GlobalTargetInfo t in base.QuestLookTargets) yield return t;
                if (knight != null && !knight.Destroyed) yield return knight;
                else if (site != null && site.Spawned) yield return site;
            }
        }

        public override string DescriptionPart => knight != null && !knight.Destroyed ? "\n\nRecovered: " + knight.LabelShort + " must reach one of your home maps (walk it out, carry it by caravan or recover it with a Thunderhawk)." : null;

        /// <summary>The site map was just generated: put the wreck on it.</summary>
        public static void SpawnFor(Map map)
        {
            if (!(map?.Parent is Site s)) return;
            foreach (Quest q in Find.QuestManager.QuestsListForReading)
                if (q.State == QuestState.Ongoing)
                    foreach (QuestPart_LIK_FallenKnight p in q.PartsListForReading.OfType<QuestPart_LIK_FallenKnight>())
                        if (p.site == s && !p.spawned) p.Spawn(map);
        }

        void Spawn(Map map)
        {
            spawned = true;
            KnightClassDef cls = DefDatabase<KnightClassDef>.GetNamedSilentFail(classDefName) ?? KnightQuestUtil.Class("Armiger");
            if (cls?.vehicle == null) return;
            VehiclePawn v = VehicleSpawner.GenerateVehicle(cls.vehicle, Faction.OfPlayer);
            if (v == null) return;
            KnightLoadout.Apply(v, cls, KnightHouseUtil.RandomKeys(cls, 0.2f));
            if (cls.heads != null && cls.heads.Count > 0) KnightLoadout.SetHead(v, cls, Rand.Range(0, cls.heads.Count));
            KnightPaint.EnsureInitial(v);
            KnightQuestUtil.Wreck(v, new FloatRange(0.3f, 0.55f), 0.4f, 0.3f, 0.15f);
            IntVec3 spot = IntVec3.Invalid;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(map.Center, 30f, true))
            {
                CellRect r = GenAdj.OccupiedRect(c, Rot4.South, cls.vehicle.size).ExpandedBy(1);
                if (r.Cells.All(x => x.InBounds(map) && x.Standable(map) && !x.Roofed(map) && x.GetFirstBuilding(map) == null && x.GetFirstPawn(map) == null)) { spot = c; break; }
            }
            if (!spot.IsValid) spot = map.Center;
            GenSpawn.Spawn(v, spot, map, Rot4.Random, WipeMode.VanishOrMoveAside, false);
            v.GetComp<CompKnightHead>()?.Apply();
            for (int i = 0; i < 6; i++) FleckMaker.ThrowSmoke(v.TrueCenter() + Gen.RandomHorizontalVector(2f), map, 2f);
            FilthMaker.TryMakeFilth(spot, map, ThingDefOf.Filth_RubbleRock, 6);
            knight = v;
            QuestUtility.AddQuestTag(v, "LIKFallenKnight" + quest.id);
            Find.LetterStack.ReceiveLetter("Fallen Knight found", "Your people have found the " + v.LabelShort + ". Its crew is long gone and it is badly damaged, but its Throne still answers to a worthy hand.\n\nPut a pilot aboard and walk it home, form a caravan with it, or recover it with a Thunderhawk. Field repairs can get it moving.",
                LetterDefOf.PositiveEvent, v, null, quest);
        }

        public override void QuestPartTick()
        {
            if (Find.TickManager.TicksGame % 250 != 0) return;
            if (knight == null) return;
            if (knight.Destroyed || knight.Dead)
            {
                quest.End(QuestEndOutcome.Fail, true);
                return;
            }
            Map m = knight.MapHeld;
            bool home = m != null && m.IsPlayerHome && !(m.Parent is Site);
            if (!home)
            {
                // stowed in a hangar on a home map
                foreach (Map hm in Find.Maps.Where(x => x.IsPlayerHome))
                    if (hm.listerBuildings.allBuildingsColonist.OfType<Building_KnightHangar>().Any(h => h.StowedKnight == knight)) { home = true; break; }
            }
            if (home && knight.Faction == Faction.OfPlayer) quest.End(QuestEndOutcome.Success, true);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref site, "site");
            Scribe_Values.Look(ref classDefName, "classDefName");
            Scribe_References.Look(ref knight, "knight");
            Scribe_Values.Look(ref spawned, "spawned", false);
        }
    }

    [DefOf]
    public static class SitePartDefOf_LIK
    {
        public static SitePartDef LIK_FallenKnight;
        public static SitePartDef LIK_HouseBattle;
        static SitePartDefOf_LIK() { DefOfHelper.EnsureInitializedInCtor(typeof(SitePartDefOf_LIK)); }
    }

    public class SitePartWorker_LIK_FallenKnight : SitePartWorker
    {
        public override void PostMapGenerate(Map map)
        {
            base.PostMapGenerate(map);
            GameComponent_LIKDeferred.Next(() =>
            {
                try { if (Find.Maps.Contains(map)) QuestPart_LIK_FallenKnight.SpawnFor(map); }
                catch (System.Exception e) { Log.Error("[LIK] fallen Knight site: " + e); }
            });
        }
    }

    // ====================================================================== 3. FREEBLADE
    public class QuestNode_Root_LIK_Freeblade : QuestNode
    {
        protected override bool TestRunInt(Slate slate) { return QuestGen_Get.GetMap(false, null, false) != null && KnightQuestUtil.Class("Armiger") != null; }

        protected override void RunInt()
        {
            Quest quest = QuestGen.quest; Slate slate = QuestGen.slate;
            Map map = KnightQuestUtil.HomeMap();
            slate.Set("map", map);
            quest.AcceptanceRequirementNotSpace(map.Parent);
            float points = slate.Get("points", StorytellerUtility.DefaultThreatPointsNow(map));
            KnightClassDef cls = points > 2500f && Rand.Chance(0.45f) ? (KnightQuestUtil.Class("Questoris") ?? KnightQuestUtil.Class("Armiger")) : KnightQuestUtil.Class("Armiger");
            bool hunted = Find.Storyteller.difficulty.allowViolentQuests && Rand.Chance(0.35f);
            slate.Set("knightClass", cls.label);
            slate.Set("hunted", hunted);
            KnightQuestUtil.Text("knightIndef", Find.ActiveLanguageWorker.WithIndefiniteArticle(cls.label));
            var part = new QuestPart_LIK_Freeblade { inSignalEnable = slate.Get<string>("inSignal"), mapParent = map.Parent, classDefName = cls.defName, hunted = hunted };
            quest.AddPart(part);
        }
    }

    /// <summary>On acceptance: the Freeblade walks in from the edge and joins; a hunted one is followed a day or two later by its hunters.</summary>
    public class QuestPart_LIK_Freeblade : QuestPartActivable
    {
        public MapParent mapParent;
        public string classDefName;
        public bool hunted;
        public VehiclePawn knight;
        int raidTick = -1;

        public override IEnumerable<GlobalTargetInfo> QuestLookTargets
        {
            get { foreach (GlobalTargetInfo t in base.QuestLookTargets) yield return t; if (knight != null && knight.Spawned) yield return knight; }
        }

        protected override void Enable(SignalArgs receivedArgs)
        {
            base.Enable(receivedArgs);
            Map map = mapParent?.Map ?? Find.AnyPlayerHomeMap;
            if (map == null) { quest.End(QuestEndOutcome.Fail, true); return; }
            KnightClassDef cls = DefDatabase<KnightClassDef>.GetNamedSilentFail(classDefName) ?? KnightQuestUtil.Class("Armiger");
            Faction house = KnightQuestUtil.LoyalHouse() ?? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(KnightHouseUtil.IsKnightHouse);
            VehiclePawn v = house != null ? KnightHouseUtil.GenerateCrewedKnight(house, cls) : null;
            if (v == null) { quest.End(QuestEndOutcome.Fail, true); return; }
            // Freeblade colours: its own, not a house's
            if (KnightPaint.Paintable(v.VehicleDef) && KnightPaint.Houses.Count > 0) { KnightPaint.Scheme s = KnightPaint.Houses.RandomElement(); KnightPaint.Apply(v, new PaintChoice { one = s.two, two = s.one, three = s.one }); }
            foreach (Pawn p in v.AllPawnsAboard.ToList()) p.SetFaction(Faction.OfPlayer);
            v.SetFaction(Faction.OfPlayer);
            IntVec3 c;
            if (!KnightRaidUtil.FindEntry(map, IntVec3.Invalid, cls.vehicle, out c)) c = CellFinder.RandomEdgeCell(map);
            GenSpawn.Spawn(v, c, map, Rot4.FromAngleFlat((map.Center - c).AngleFlat), WipeMode.VanishOrMoveAside, false);
            v.GetComp<CompKnightHead>()?.Apply();
            knight = v;
            Pawn pilot = v.AllPawnsAboard.FirstOrDefault();
            Find.LetterStack.ReceiveLetter("Freeblade joins: " + (pilot?.LabelShort ?? v.LabelShort),
                (pilot != null ? pilot.NameFullColored.Resolve() + ", a Freeblade knight," : "A Freeblade knight") + " strides in aboard " + v.LabelShort + " and swears to fight beside your colony." +
                (hunted ? "\n\nThe Freeblade warns that hunters were not far behind." : ""), LetterDefOf.PositiveEvent, v, null, quest);
            if (hunted) raidTick = Find.TickManager.TicksGame + Rand.Range(60000, 120000);
            else quest.End(QuestEndOutcome.Success, false);
        }

        public override void QuestPartTick()
        {
            if (raidTick < 0 || Find.TickManager.TicksGame < raidTick) return;
            raidTick = -1;
            Map map = mapParent?.Map ?? Find.AnyPlayerHomeMap;
            if (map != null)
            {
                Faction f = KnightQuestUtil.RenegadeHouse() ?? Find.FactionManager.RandomEnemyFaction(false, false, false, TechLevel.Industrial);
                var parms = new IncidentParms { target = map, faction = f, points = Mathf.Max(StorytellerUtility.DefaultThreatPointsNow(map), 1500f), forced = true, quest = quest };
                if (f != null && IncidentDefOf.RaidEnemy.Worker.CanFireNow(parms)) IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
            }
            quest.End(QuestEndOutcome.Success, false);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref mapParent, "mapParent");
            Scribe_Values.Look(ref classDefName, "classDefName");
            Scribe_Values.Look(ref hunted, "hunted", false);
            Scribe_References.Look(ref knight, "knight");
            Scribe_Values.Look(ref raidTick, "raidTick", -1);
        }
    }

    // ====================================================================== 4. HOUSE SUMMONS
    public class QuestNode_Root_LIK_HouseSummons : QuestNode
    {
        protected override bool TestRunInt(Slate slate)
        {
            if (SitePartDefOf_LIK.LIK_HouseBattle == null || QuestGen_Get.GetMap(false, null, false) == null) return false;
            Faction h = KnightQuestUtil.LoyalHouse();
            return h != null && h.leader != null && KnightQuestUtil.PlayerHasKnights() && Enemy(h) != null;
        }

        static Faction Enemy(Faction house)
        {
            Faction r = KnightQuestUtil.RenegadeHouse();
            if (r != null && SitePartDefOf_LIK.LIK_HouseBattle.Worker.FactionCanOwn(r)) return r;
            return Find.FactionManager.AllFactionsListForReading.Where(f => !f.defeated && !f.IsPlayer && !f.Hidden && f.HostileTo(house) && f.HostileTo(Faction.OfPlayer)
                && SitePartDefOf_LIK.LIK_HouseBattle.Worker.FactionCanOwn(f)).RandomElementWithFallback();
        }

        protected override void RunInt()
        {
            Quest quest = QuestGen.quest; Slate slate = QuestGen.slate;
            Map map = KnightQuestUtil.HomeMap();
            slate.Set("map", map);
            Faction house = KnightQuestUtil.LoyalHouse();
            Faction enemy = Enemy(house);
            slate.Set("asker", house.leader); slate.Set("faction", house); slate.Set("siteFaction", enemy);
            float points = Mathf.Max(slate.Get("points", StorytellerUtility.DefaultThreatPointsNow(map)), 1500f) * 1.4f;
            PlanetTile tile;
            if (!TileFinder.TryFindNewSiteTile(out tile, map.Tile, 6, 30)) TileFinder.TryFindNewSiteTile(out tile, 6, 30);
            List<SitePartDefWithParams> withParams;
            SiteMakerHelper.GenerateDefaultParams(points, tile, enemy, new[] { SitePartDefOf_LIK.LIK_HouseBattle }, out withParams);
            Site site = QuestGen_Sites.GenerateSite(withParams, tile, enemy);
            slate.Set("site", site);
            quest.SpawnWorldObject(site);
            HouseBattle.Register(site, house);

            quest.WorldObjectTimeout(site, Rand.RangeInclusive(8, 16) * 60000, null, "site.MapGenerated");
            KnightQuestUtil.GiveChoice(KnightQuestUtil.Packages(points * 1.6f), "site.AllEnemiesDefeated", false, house);
            quest.FactionGoodwillChange(house, 15, "site.AllEnemiesDefeated");
            quest.End(QuestEndOutcome.Success, 0, null, "site.AllEnemiesDefeated", QuestPart.SignalListenMode.OngoingOnly, true);
            quest.End(QuestEndOutcome.Fail, -10, house, "site.Destroyed", QuestPart.SignalListenMode.OngoingOnly, true);
            quest.End(QuestEndOutcome.Fail, 0, null, "faction.BecameHostileToPlayer", QuestPart.SignalListenMode.OngoingOnly, true);
        }
    }

    /// <summary>Which house fights at which battle site (saved with the world).</summary>
    public class WorldComponent_LIKHouseBattles : WorldComponent
    {
        public Dictionary<int, Faction> houses = new Dictionary<int, Faction>();
        List<int> k; List<Faction> v;
        public WorldComponent_LIKHouseBattles(World w) : base(w) { }
        public override void ExposeData()
        {
            Scribe_Collections.Look(ref houses, "houses", LookMode.Value, LookMode.Reference, ref k, ref v);
            if (houses == null) houses = new Dictionary<int, Faction>();
        }
    }

    public static class HouseBattle
    {
        static WorldComponent_LIKHouseBattles C => Find.World?.GetComponent<WorldComponent_LIKHouseBattles>();
        public static void Register(Site s, Faction house) { if (C != null) C.houses[s.ID] = house; }

        /// <summary>The battle map exists: the enemy stronghold gets its Knights (if it is a Knight house), the house sends its own Knights and
        /// troops in from the far edge; they advance on the stronghold with the player.</summary>
        public static void Begin(Map map)
        {
            if (!(map?.Parent is Site s) || C == null) return;
            Faction house;
            if (!C.houses.TryGetValue(s.ID, out house) || house == null || house.defeated) return;
            C.houses.Remove(s.ID);
            Faction enemy = s.Faction;
            float points = Mathf.Max(StorytellerUtility.DefaultThreatPointsNow(Find.AnyPlayerHomeMap ?? map), 1500f);

            // the stronghold
            List<Building> own = map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).OfType<Building>().Where(b => b.Faction == enemy).ToList();
            IntVec3 centre = own.Count > 0 ? new IntVec3((int)own.Average(b => b.Position.x), 0, (int)own.Average(b => b.Position.z)) : map.Center;
            if (KnightHouseUtil.IsKnightHouse(enemy)) KnightSettlementGuard.GuardBase(map, enemy, 2, points * 0.8f);

            // the house's own force, from the edge farthest from the stronghold
            IntVec3 edge = new IntVec3(centre.x < map.Size.x / 2 ? map.Size.x - 8 : 8, 0, centre.z < map.Size.z / 2 ? map.Size.z - 8 : 8);
            var force = new List<Pawn>();
            float spent;
            List<KnightClassDef> ks = KnightRaidUtil.Pick(house, points * 0.7f, out spent).Take(2).ToList();
            if (ks.Count == 0) { KnightClassDef q = KnightQuestUtil.Class("Questoris") ?? KnightQuestUtil.Class("Armiger"); if (q != null) ks.Add(q); }
            foreach (KnightClassDef cls in ks)
            {
                VehiclePawn k = KnightHouseUtil.GenerateCrewedKnight(house, cls);
                IntVec3 c;
                if (k == null) continue;
                if (!KnightRaidUtil.FindEntry(map, edge, cls.vehicle, out c)) { k.Destroy(); continue; }
                GenSpawn.Spawn(k, c, map, Rot4.FromAngleFlat((centre - c).AngleFlat), WipeMode.VanishOrMoveAside, false);
                k.GetComp<CompKnightHead>()?.Apply();
                MapComponent_KnightSeek.Arrived[k.thingIDNumber] = Find.TickManager.TicksGame;
            }
            try
            {
                var gp = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, tile = map.Tile, faction = house, points = Mathf.Max(house.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat), points * 0.35f) };
                foreach (Pawn p in PawnGroupMakerUtility.GeneratePawns(gp, false))
                {
                    IntVec3 c;
                    if (!CellFinder.TryFindRandomCellNear(edge, map, 8, x => x.Standable(map) && !x.Fogged(map), out c)) c = edge;
                    GenSpawn.Spawn(p, c, map);
                    force.Add(p);
                }
            }
            catch (System.Exception e) { Log.Warning("[LIK] house summons: troops: " + e.Message); }
            if (force.Count > 0) LordMaker.MakeNewLord(house, new LordJob_DefendPoint(centre, 10f, 30f, false, false), map, force);
            Find.LetterStack.ReceiveLetter("The house rides to war", house.Name + " is here with its Knights and retainers. Together, storm the stronghold of " + (enemy?.Name ?? "the enemy") + " and leave no enemy standing.",
                LetterDefOf.PositiveEvent, new LookTargets(edge, map));
        }
    }

    public class SitePartWorker_LIK_HouseBattle : SitePartWorker_Outpost
    {
        public override void PostMapGenerate(Map map)
        {
            base.PostMapGenerate(map);
            GameComponent_LIKDeferred.Next(() =>
            {
                try { if (Find.Maps.Contains(map)) HouseBattle.Begin(map); }
                catch (System.Exception e) { Log.Error("[LIK] house summons battle: " + e); }
            });
        }
    }
}
