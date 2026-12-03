using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>A craft that can be assembled on a landing pad: the Thunderhawk, and (user 2026-11-30) the bigger Stormbird.</summary>
    public class PadCraft
    {
        public string key, label, desc, defName, knights;
        public int rearmTicks = 15000, rearmSteel = 120, supportFuel = 150;
        public int SupportFuel { get { return CostConfig.Fuel(supportFuel); } }     // at the cost level
        public ThingDef Def { get { return DefDatabase<ThingDef>.GetNamedSilentFail(defName); } }
        public bool Storm { get { return key == "Stormbird"; } }
        public Texture2D picture;
        public Material parked;
        public float drawSize;
        public Vector3 offset;                           // picture centre from the pad centre (up on the deck)
        public float work;
        public int constructionSkill;
        public List<ThingDefCountClass> baseCost;
        List<ThingDefCountClass> adjusted; int adjustedVersion = -1;
        /// <summary>What it costs on the chosen cost level (CostConfig).</summary>
        public List<ThingDefCountClass> cost
        {
            get
            {
                if (adjusted == null || adjustedVersion != CostConfig.Version) { adjusted = CostConfig.BuildingCost(baseCost); adjustedVersion = CostConfig.Version; }
                return adjusted;
            }
        }

        static List<PadCraft> all;
        public static List<PadCraft> All
        {
            get
            {
                return all ?? (all = new List<PadCraft>
                {
                    new PadCraft
                    {
                        key = "Thunderhawk", label = "Thunderhawk", defName = "LIK_ThunderhawkCraft", knights = "3 ARMIGERS OR 1 QUESTORIS", drawSize = 21.5f, offset = new Vector3(0f, 0f, 5.19f), work = 90000f, constructionSkill = 8,
                        desc = "A shuttle for people and cargo, to other places and to orbit. From orbit it also brings Knights back to this ship: up to 3 Armigers, or 1 Questoris, per flight.",
                        picture = ThunderhawkGfx.Icon, parked = ThunderhawkGfx.Parked,
                        baseCost = new List<ThingDefCountClass>
                        {
                            new ThingDefCountClass(ThingDefOf.Steel, 1500), new ThingDefCountClass(ThingDefOf.Plasteel, 600),
                            new ThingDefCountClass(ThingDefOf.ComponentIndustrial, 60), new ThingDefCountClass(ThingDefOf.ComponentSpacer, 25)
                        }
                    },
                    new PadCraft
                    {
                        key = "Stormbird", label = "Stormbird", defName = "LIK_StormbirdCraft", knights = "ANY CLASS, 1-4 A FLIGHT", drawSize = StormbirdGfx.Size, offset = StormbirdGfx.OnPad, work = 140000f, constructionSkill = 10,
                        rearmTicks = 25000, rearmSteel = 200, supportFuel = 250,
                        desc = "The Thunderhawk's bigger forebear: a heavy lander for people and cargo, to other places and to orbit, with bolter turrets along both flanks and six Dreadstrike missiles. From orbit it also brings Knights of any class back to this ship: up to 4 Armigers, 2 Questoris, 2 Dominus, 1 Cerastus or 1 Acastus per flight.",
                        picture = StormbirdGfx.Icon, parked = StormbirdGfx.Parked,
                        baseCost = new List<ThingDefCountClass>
                        {
                            new ThingDefCountClass(ThingDefOf.Steel, 2500), new ThingDefCountClass(ThingDefOf.Plasteel, 1100),
                            new ThingDefCountClass(ThingDefOf.ComponentIndustrial, 100), new ThingDefCountClass(ThingDefOf.ComponentSpacer, 45)
                        }
                    }
                });
            }
        }
        public static PadCraft Of(ThingDef d) { return d == null ? null : All.FirstOrDefault(c => c.defName == d.defName); }
        public static PadCraft Get(string key) { return key.NullOrEmpty() ? null : All.FirstOrDefault(c => c.key == key); }
    }

    /// <summary>The landing pad works like the Knight hangar (user 2026-11-29): ONE building; a craft is ordered at it, pawns haul the materials
    /// in and assemble it on the pad, it stands there, travels with the gravship, and is given its orders from the pad.</summary>
    public class Building_LandingPad : Building, IThingHolder
    {
        string craftKey, orderKey;
        float work;
        ThingOwner<Thing> delivered;
        ThingOwner<Thing> Delivered { get { return delivered ?? (delivered = new ThingOwner<Thing>(this, false, LookMode.Deep)); } }
        public ThingOwner GetDirectlyHeldThings() { return Delivered; }
        public void GetChildHolders(List<IThingHolder> outChildren) { ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings()); }

        /// <summary>The craft standing on this pad (a shuttle; it can fly off to the world map and land here again).</summary>
        public Building_ThunderhawkCraft CraftThing
        {
            get
            {
                if (!Spawned) return null;
                foreach (Thing t in Position.GetThingList(Map)) if (t is Building_ThunderhawkCraft c && c.Position == Position) return c;
                return null;
            }
        }
        public PadCraft Craft { get { return PadCraft.Of(CraftThing?.def); } }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            LongEventHandler.ExecuteWhenFinished(() => { if (Spawned) ClearPlants(); });
            if (!craftKey.NullOrEmpty()) LongEventHandler.ExecuteWhenFinished(() => { if (Spawned && !craftKey.NullOrEmpty()) { craftKey = null; if (CraftThing == null) PlaceCraft(PadCraft.All[0]); } });   // saves from before the shuttle
        }

        // cells the picture covers (rim, legs and stairs reach past the 22x10 footprint); rows from z +9 down, columns from x -14, from the pad centre
        static readonly string[] Cover =
        {
            "............................",
            "............................",
            "......################......",
            "....####################....",
            "..########################..",
            ".##########################.",
            "############################",
            "############################",
            "############################",
            "############################",
            "############################",
            ".##########################.",
            "..########################..",
            "....####################....",
            ".....##################.....",
            ".....####...####...####.....",
            "............####............",
            "............####............"
        };

        /// <summary>Nothing grows on (or through) the pad, its rim and its stairs (user 2026-11-29: trees and grass stood on it).</summary>
        public IEnumerable<IntVec3> CoveredCells()
        {
            Vector3 c = this.TrueCenter();
            for (int r = 0; r < Cover.Length; r++)
                for (int x = 0; x < Cover[r].Length; x++)
                    if (Cover[r][x] == '#')
                    {
                        IntVec3 cell = new IntVec3(Mathf.RoundToInt(c.x) - 14 + x, 0, Mathf.RoundToInt(c.z) + 9 - r);
                        if (cell.InBounds(Map)) yield return cell;
                    }
        }

        void ClearPlants()
        {
            foreach (IntVec3 cell in CoveredCells())
            {
                Plant pl = cell.GetPlant(Map);
                if (pl != null && !pl.Destroyed && !(cell.GetEdifice(Map) is Building_PlantGrower)) pl.Destroy();
            }
        }

        public override void TickRare()
        {
            base.TickRare();
            if (Spawned) { ClearPlants(); TickRearm(); }
        }

        void PlaceCraft(PadCraft c)
        {
            if (c.Def == null) return;
            Thing t = ThingMaker.MakeThing(c.Def);
            t.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(t, Position, Map, Rot4.North);
        }
        public PadCraft Ordered { get { return PadCraft.Get(orderKey); } }
        public Vector3 CraftPos { get { return this.TrueCenter() + (Craft ?? PadCraft.All[0]).offset; } }

        // ------------------------------------------------------------ assembly
        public void Order(PadCraft c) { CancelOrder(); orderKey = c.key; work = 0f; }

        public void CancelOrder()
        {
            orderKey = null; work = 0f;
            if (Spawned) Delivered.TryDropAll(Position, Map, ThingPlaceMode.Near);       // delivered materials go back to the colony
        }

        public int Missing(ThingDef d)
        {
            ThingDefCountClass c = Ordered?.cost.FirstOrDefault(x => x.thingDef == d);
            return c == null ? 0 : Mathf.Max(0, c.count - Delivered.TotalStackCountOfDef(d));
        }
        public bool AllDelivered { get { return Ordered != null && Ordered.cost.All(c => Missing(c.thingDef) == 0); } }
        public float Progress { get { return Ordered == null ? 0f : Mathf.Clamp01(work / Ordered.work); } }

        /// <summary>One tick of assembly work; true when the craft is finished.</summary>
        public bool DoWork(float amount)
        {
            if (!AllDelivered) return false;
            work += amount;
            if (work < Ordered.work) return false;
            Finish();
            return true;
        }

        void Finish()
        {
            PadCraft c = Ordered;
            Delivered.ClearAndDestroyContents();
            orderKey = null; work = 0f;
            PlaceCraft(c);
            Messages.Message("The " + c.label + " is assembled and stands on its landing pad.", this, MessageTypeDefOf.PositiveEvent, false);
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            // gravship flights use WillReplace and keep everything inside
            if (Spawned && mode != DestroyMode.WillReplace)
            {
                CancelOrder();                        // a craft standing here is its own building and stays
            }
            base.Destroy(mode);
        }

        // ------------------------------------------------------------ flying
        // ------------------------------------------------------------ rearming after air support (user 2026-11-29)
        int RearmSteel { get { return CostConfig.Steel(Craft?.rearmSteel ?? 120); } }
        bool needsRearm; int rearmAt;
        public void BeginRearm() { needsRearm = true; rearmAt = Find.TickManager.TicksGame + (Craft?.rearmTicks ?? 15000); }
        /// <summary>Why its weapons are not ready (null = armed).</summary>
        public string RearmState
        {
            get
            {
                if (!needsRearm) return null;
                int left = rearmAt - Find.TickManager.TicksGame;
                return left > 0 ? "rearming, " + left.ToStringTicksToPeriod() + " left" : "rearming needs " + RearmSteel + " steel in storage";
            }
        }

        void TickRearm()
        {
            if (!needsRearm || Find.TickManager.TicksGame < rearmAt || CraftThing == null || Away) return;
            if (!DockUtil.TakeSteel(Map, RearmSteel)) return;
            needsRearm = false;
            Messages.Message("The " + (Craft?.label ?? "craft") + " is rearmed.", this, MessageTypeDefOf.TaskCompletion, false);
        }

        int checkedFrame = -1; bool away;
        /// <summary>Its craft is in the air (checked once per frame).</summary>
        public bool Away
        {
            get
            {
                if (checkedFrame != Time.frameCount)
                {
                    checkedFrame = Time.frameCount;
                    RecoveryOrder o = ThunderhawkUtil.OrderOf(this);
                    away = (o != null && o.flightAt > 0) || ThunderhawkUtil.Flights().Any(k => k.home == this) || SupportUtil.All().Any(k => k.home == this) || WorldComponent_ThunderhawkTransit.InAir(this);
                }
                return away;
            }
        }

        bool OnShip
        {
            get
            {
                if (!Spawned || !ModsConfig.OdysseyActive) return false;
                foreach (Building_GravEngine e in Map.listerBuildings.AllBuildingsColonistOfClass<Building_GravEngine>())
                    if (e.OnValidSubstructure(this)) return true;
                return false;
            }
        }

        public string NotReady { get { return NotReadyExcept(null); } }

        /// <summary>Why its craft cannot fly now (null = it can). 'mine': the order that is already using it.</summary>
        public string NotReadyExcept(RecoveryOrder mine)
        {
            if (!Spawned) return "the pad is gone";
            Building_ThunderhawkCraft ship = CraftThing;
            if (ship == null) return "no craft stands on this pad";
            // people aboard are its crew (user 2026-12-01: recovery and air support need a pilot); cargo is not taken along
            if (ship.TransporterComp.AnythingLeftToLoad) return "it is still being loaded (finish or cancel loading)";
            if (ship.TransporterComp.innerContainer.Any(t => !(t is Pawn))) return "there is cargo aboard (unload it)";
            if (!OnShip) return "the pad must stand entirely on gravship floor";
            if (!OrbitalDropUtil.InOrbit(Map)) return "the ship must be in orbit";
            foreach (IntVec3 c in this.OccupiedRect()) if (c.Roofed(Map)) return "the pad must not be roofed";
            RecoveryOrder o = ThunderhawkUtil.OrderOf(this);
            if (o != null && o != mine && o.flightAt == 0) return "it is waiting for Knights to line up";
            if (Away) { int back = WorldComponent_ThunderhawkTransit.BackIn(this); return back > 0 ? "it is in the air, back in " + FlightTime.Say(back) : "it is in the air"; }
            return null;
        }

        /// <summary>Knight recovery, Armiger deployment and air support need a pilot aboard, by the game's own shuttle rule (user 2026-12-01). Null = there is one.</summary>
        public string NoPilot
        {
            get
            {
                Building_ThunderhawkCraft ship = CraftThing;
                return ship == null || ship.ShuttleComp.HasPilot ? null : "no pilot aboard (right-click the craft with a colonist able to pilot)";
            }
        }

        // ------------------------------------------------------------ drawing (the pad itself is in the map mesh)
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            PadCraft c = Ordered;                                   // the finished craft draws itself; only one taking shape is drawn here
            if (c == null || work <= 0f) return;
            float alpha = 0.15f + 0.7f * Progress;
            ThunderhawkGfx.Quad(c.parked, this.TrueCenter() + c.offset, AltitudeLayer.PawnState.AltitudeFor(), c.drawSize, c.drawSize, Quaternion.identity, alpha);
        }

        // ------------------------------------------------------------ panel
        public override string GetInspectString()
        {
            string s = base.GetInspectString(), st;
            PadCraft c = Craft, o = Ordered;
            if (c != null) st = c.label + ": " + (NotReady == null ? "ready to fly" + (NoPilot == null ? "" : ", but " + NoPilot) : "not ready, " + NotReady) + (RearmState != null ? "\nWeapons: " + RearmState : "");
            else if (o != null && !AllDelivered)
                st = "Assembling: " + o.label + "\nWaiting for " + string.Join(", ", o.cost.Where(x => Missing(x.thingDef) > 0).Select(x => Missing(x.thingDef) + " " + x.thingDef.label));
            else if (o != null) st = "Assembling: " + o.label + " (" + Mathf.RoundToInt(100f * Progress) + "%)";
            else st = "No craft ordered.";
            return s.NullOrEmpty() ? st : s + "\n" + st;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) yield return g;
            if (Faction != Faction.OfPlayer) yield break;
            if (Craft == null && Ordered == null)
                yield return new Command_Action
                {
                    defaultLabel = "Configure craft assembly",
                    defaultDesc = "Choose the craft to assemble on this pad. Haulers then bring the materials and builders assemble it here.",
                    icon = GizmoIcons.Get("LIK_PadAssembly", null, ThunderhawkGfx.Icon),
                    action = () => Find.WindowStack.Add(new Dialog_PadAssembly(this))
                };
            if (Ordered != null)
            {
                yield return new Command_Action
                {
                    defaultLabel = "Cancel assembly",
                    defaultDesc = "Cancel the current order. Materials already delivered become available again; no progress is kept.",
                    icon = TexCommand.ClearPrioritizedWork,
                    action = CancelOrder
                };
                if (InstantBuild.On)
                    yield return InstantBuild.Button("Instant assembly", "Assemble the ordered craft at once, without materials. Materials already delivered are used up.", () => { if (Ordered != null) Finish(); });
            }
            foreach (Gizmo g in CraftGizmos()) yield return g;
            if (CraftThing != null && !Away) yield return CraftPaint.Button(CraftThing);
        }

        /// <summary>The Knight recovery buttons, shown on the pad and on the craft standing on it.</summary>
        public IEnumerable<Gizmo> CraftGizmos()
        {
            if (Craft == null) yield break;
            RecoveryOrder r = ThunderhawkUtil.OrderOf(this);
            if (r != null && r.flightAt == 0)
            {
                yield return new Command_Action
                {
                    defaultLabel = r.deploy ? "Cancel deployment" : "Cancel pickup",
                    defaultDesc = "Call off this flight. The Knights stop lining up.",
                    icon = TexCommand.ClearPrioritizedWork,
                    action = () => { foreach (Map m in Find.Maps) m.GetComponent<MapComponent_KnightRecovery>()?.orders.Remove(r); }
                };
                yield break;
            }
            var go = new Command_Action
            {
                defaultLabel = "Recover Knights",
                defaultDesc = "Fly down and bring Knights back to this ship. Choose " + ThunderhawkUtil.Carries(Craft.Storm) + ", from one place, then a spot under open sky: the Knights line " +
                              "themselves up there, the " + Craft.label + " hovers above, clamps on and flies them up, lowers each one into an empty hangar bay and returns to its pad.\n\nNeeds a pilot aboard.",
                icon = GizmoIcons.Get("LIK_RecoverKnights", null, ThunderhawkGfx.Icon),
                action = () => Find.WindowStack.Add(new Dialog_KnightRecovery(this))
            };
            string why = NotReady;
            string whyGo = why ?? NoPilot;
            if (whyGo != null) go.Disable(whyGo.CapitalizeFirst() + ".");
            yield return go;
            int dfuel = KnightDeploy.Fuel(Craft.Storm);
            var dep = new Command_Action
            {
                defaultLabel = "Deploy Armigers",
                defaultDesc = "Land Armigers on the planet below: up to " + (Craft.Storm ? 4 : 3) + " from this ship, each with a pilot aboard. They undock and line up on open deck, the " + Craft.label +
                              " clamps them, flies down and lowers them where you choose, engines running and Seek & destroy on. Then it returns to its pad.\n\nThe craft needs a pilot aboard too. Uses " + dfuel + " promethium.",
                icon = GizmoIcons.Get("LIK_Undock", DefDatabase<VehicleDef>.GetNamedSilentFail("LIK_Armiger"), ThunderhawkGfx.Icon),
                action = () => Find.WindowStack.Add(new Dialog_DeployArmigers(this))
            };
            if (whyGo != null) dep.Disable(whyGo.CapitalizeFirst() + ".");
            else if (CraftThing.FuelLevel < dfuel) dep.Disable("Needs " + dfuel + " promethium (" + CraftThing.FuelLevel.ToString("F0") + " in the tank).");
            yield return dep;
            yield return SupportUtil.Gizmo(this, CraftThing);
            if (needsRearm && InstantBuild.On)
                yield return InstantBuild.Button("Instant rearm", "Rearm the craft at once, without steel.", () => needsRearm = false);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref craftKey, "craftKey");
            Scribe_Values.Look(ref orderKey, "orderKey");
            Scribe_Values.Look(ref work, "padWork", 0f);
            Scribe_Values.Look(ref needsRearm, "needsRearm", false);
            Scribe_Values.Look(ref rearmAt, "rearmAt", 0);
            Scribe_Deep.Look(ref delivered, "delivered", this);
        }
    }

    // ------------------------------------------------------------------ work
    [DefOf]
    public static class LandingPadDefOf
    {
        [MayRequireOdyssey] public static ThingDef LIK_LandingPad;
        public static JobDef LIK_HaulToPad;
        public static JobDef LIK_AssembleCraft;
        static LandingPadDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(LandingPadDefOf)); }
    }

    public class WorkGiver_AssembleCraft : WorkGiver_Scanner
    {
        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (LandingPadDefOf.LIK_LandingPad == null) return Enumerable.Empty<Thing>();
            return pawn.Map.listerThings.ThingsOfDef(LandingPadDefOf.LIK_LandingPad);
        }

        public override PathEndMode PathEndMode { get { return PathEndMode.Touch; } }

        static Thing FindMaterial(Pawn pawn, Building_LandingPad pad)
        {
            foreach (ThingDefCountClass c in pad.Ordered.cost)
            {
                if (pad.Missing(c.thingDef) == 0) continue;
                Thing t = GenClosest.ClosestThingReachable(pawn.Position, pawn.Map, ThingRequest.ForDef(c.thingDef), PathEndMode.ClosestTouch, TraverseParms.For(pawn), 9999f,
                    x => !x.IsForbidden(pawn) && pawn.CanReserve(x));
                if (t != null) return t;
            }
            return null;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            var pad = t as Building_LandingPad;
            if (pad == null || pad.Ordered == null || t.Faction != pawn.Faction || t.IsForbidden(pawn) || !pawn.CanReach(t, PathEndMode.Touch, Danger.Some)) return null;
            if (!pad.AllDelivered)                               // several pawns can haul at the same time: the pad itself is not reserved
            {
                Thing m = FindMaterial(pawn, pad);
                if (m == null) { JobFailReason.Is("missing materials"); return null; }
                Job haul = JobMaker.MakeJob(LandingPadDefOf.LIK_HaulToPad, pad, m);
                haul.count = Mathf.Min(m.stackCount, pad.Missing(m.def), pawn.carryTracker.MaxStackSpaceEver(m.def));
                return haul.count > 0 ? haul : null;
            }
            if (pawn.skills == null || pawn.skills.GetSkill(SkillDefOf.Construction).Level < pad.Ordered.constructionSkill)
            {
                JobFailReason.Is("needs construction " + pad.Ordered.constructionSkill);
                return null;
            }
            return pawn.CanReserve(t, 1, -1, null, forced) ? JobMaker.MakeJob(LandingPadDefOf.LIK_AssembleCraft, t) : null;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false) { return JobOnThing(pawn, t, forced) != null; }
    }

    /// <summary>One load of materials to the pad.</summary>
    public class JobDriver_HaulToPad : JobDriver
    {
        Building_LandingPad Pad { get { return (Building_LandingPad)job.GetTarget(TargetIndex.A).Thing; } }

        public override bool TryMakePreToilReservations(bool errorOnFailed) { return pawn.Reserve(job.targetB, job, 1, job.count, null, errorOnFailed); }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            this.FailOn(() => Pad.Ordered == null);
            yield return Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.ClosestTouch).FailOnDespawnedNullOrForbidden(TargetIndex.B);
            yield return Toils_Haul.StartCarryThing(TargetIndex.B);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            Toil put = new Toil();
            put.defaultCompleteMode = ToilCompleteMode.Instant;
            put.initAction = delegate
            {
                Thing c = pawn.carryTracker.CarriedThing;
                if (c == null) return;
                int n = Mathf.Min(c.stackCount, Pad.Missing(c.def));       // another hauler may have been quicker
                if (n > 0) pawn.carryTracker.innerContainer.TryTransferToContainer(c, Pad.GetDirectlyHeldThings(), n);
                Thing left;
                if (pawn.carryTracker.CarriedThing != null) pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out left);
            };
            yield return put;
        }
    }

    public class JobDriver_AssembleCraft : JobDriver
    {
        Building_LandingPad Pad { get { return (Building_LandingPad)job.GetTarget(TargetIndex.A).Thing; } }

        public override bool TryMakePreToilReservations(bool errorOnFailed) { return pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed); }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            this.FailOn(() => !Pad.AllDelivered);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            Toil work = new Toil();
            work.defaultCompleteMode = ToilCompleteMode.Never;
            work.tickAction = delegate
            {
                pawn.rotationTracker.FaceTarget(Pad.Position);
                pawn.skills?.Learn(SkillDefOf.Construction, 0.05f);
                if (pawn.IsHashIntervalTick(80)) FleckMaker.ThrowMicroSparks(pawn.DrawPos, pawn.Map);
                if (Pad.DoWork(pawn.GetStatValue(StatDefOf.ConstructionSpeed))) { EndJobWith(JobCondition.Succeeded); return; }
                // Steam 2026-11-25 (aManInBlack: "pawns starve"): an endless toil is never interrupted for food or sleep unless it asks; progress is kept
                if (pawn.IsHashIntervalTick(1000)) pawn.jobs.CheckForJobOverride();
            };
            work.WithProgressBar(TargetIndex.A, () => Pad.Progress);
            yield return work;
        }
    }

    // ------------------------------------------------------------------ windows (cogitator look, user 2026-11-29: "update the ui")
    public static class CogWindow
    {
        public static void Setup(Window w)
        {
            if (!CogUI.FrameReady) return;
            w.doWindowBackground = false; w.drawShadow = false; w.doCloseX = false; w.draggable = true;
        }
    }

    /// <summary>"Configure craft assembly": which craft to build on this pad.</summary>
    public class Dialog_PadAssembly : Window
    {
        readonly Building_LandingPad pad;
        PadCraft pick = PadCraft.All[0];
        public override Vector2 InitialSize { get { return CogUI.FrameReady ? new Vector2(1150f, 780f) : new Vector2(640f, 120f + 250f * PadCraft.All.Count); } }
        protected override float Margin { get { return CogUI.FrameReady ? 0f : base.Margin; } }
        public Dialog_PadAssembly(Building_LandingPad pad) { this.pad = pad; doCloseX = true; forcePause = true; absorbInputAroundWindow = true; }
        public override void PreOpen() { base.PreOpen(); CogWindow.Setup(this); }

        public override void DoWindowContents(Rect inRect)
        {
            if (!CogUI.FrameReady) { DrawPlain(inRect); return; }
            Rect S = CogUI.MachineBack(inRect);
            GUI.BeginGroup(S);
            DrawCog(new Rect(0f, 0f, S.width, S.height));
            GUI.EndGroup();
            CogUI.MachineFront(inRect);
            Rect f = CogUI.FrameOf(inRect);
            if (CogUI.Key(new Rect(f.xMax - 480f, inRect.height - 78f, 280f, 56f), "ORDER ASSEMBLY", true)) Order(pick);
            if (CogUI.Key(new Rect(f.xMax - 190f, inRect.height - 78f, 170f, 56f), "CANCEL", false)) Close();
        }

        void Order(PadCraft c)
        {
            pad.Order(c);
            Messages.Message(c.label + " ordered. Materials are brought to the landing pad, then it is assembled there.", pad, MessageTypeDefOf.PositiveEvent, false);
            Close();
        }

        void DrawCog(Rect R)
        {
            float y = CogUI.Header(R, "FABRICATUM ++ LANDING PAD // CRAFT ASSEMBLY", "AERONAUTICA.V1");
            CogUI.Label(new Rect(R.x + 12f, y, R.width - 24f, 20f), "1. CHOOSE THE CRAFT    2. ORDER IT    3. MATERIALS ARE HAULED IN AND IT IS ASSEMBLED ON THE PAD", CogUI.G2, 12, false, TextAnchor.UpperLeft, false, true);
            y += 26f;
            // craft patterns on the left (one row each)
            float leftW = 190f, rightW = 330f;
            float cy = y;
            foreach (PadCraft c in PadCraft.All)
            {
                if (CogUI.Button(new Rect(R.x + 12f, cy, leftW, 36f), c.label, c == pick)) pick = c;
                cy += 42f;
            }
            // the picture
            Rect pic = new Rect(R.x + 12f + leftW + 12f, y, R.width - leftW - rightW - 48f, R.yMax - y - 12f);
            CogUI.Fill(pic, CogUI.GLASS);
            CogUI.Border(pic, CogUI.G2, 1f);
            GUI.DrawTexture(pic.ContractedBy(10f), pick.picture, ScaleMode.ScaleToFit);
            CogUI.Label(new Rect(pic.x + 12f, pic.y + 10f, pic.width - 24f, 26f), pick.label.ToUpperInvariant(), CogUI.G4, 20, true);
            CogUI.Label(new Rect(pic.x + 12f, pic.yMax - 58f, pic.width - 24f, 52f), pick.desc.ToUpperInvariant(), CogUI.G3, 12, false, TextAnchor.LowerLeft, true);
            // materials
            Rect mp = new Rect(pic.xMax + 12f, y, rightW, 54f + 40f * pick.cost.Count);
            CogUI.Panel(mp, "MATERIALS REQUIRED");
            float my = mp.y + 36f;
            foreach (ThingDefCountClass m in pick.cost)
            {
                int have = pad.Map.resourceCounter.GetCount(m.thingDef);
                Rect ic = new Rect(mp.x + 12f, my, 32f, 32f);
                CogUI.Fill(ic, CogUI.GLASS);
                Widgets.ThingIcon(ic.ContractedBy(2f), m.thingDef);
                CogUI.Label(new Rect(mp.x + 54f, my, mp.width - 64f, 16f), m.count + " " + m.thingDef.label.ToUpperInvariant(), CogUI.G4, 13, false, TextAnchor.UpperLeft, false, true);
                CogUI.Label(new Rect(mp.x + 54f, my + 16f, mp.width - 64f, 16f), have + " IN STORAGE", have >= m.count ? CogUI.G2 : CogUI.RED, 12);
                my += 40f;
            }
            // what it can do
            Rect dp = new Rect(mp.x, mp.yMax + 12f, rightW, R.yMax - mp.yMax - 24f);
            CogUI.Panel(dp, "MACHINE SPIRIT");
            float dy = dp.y + 34f;
            void Row(string k, string v) { CogUI.Label(new Rect(dp.x + 12f, dy, 130f, 18f), k, CogUI.G2, 12); CogUI.Label(new Rect(dp.x + 140f, dy, dp.width - 152f, 18f), v, CogUI.G3, 12, false, TextAnchor.UpperLeft, false, true); dy += 20f; }
            Row("BUILDER", "CONSTRUCTION " + pick.constructionSkill);
            CompProperties_Launchable l = pick.Def?.GetCompProperties<CompProperties_Launchable>();
            CompProperties_Transporter tr = pick.Def?.GetCompProperties<CompProperties_Transporter>();
            CompProperties_Refuelable rf = pick.Def?.GetCompProperties<CompProperties_Refuelable>();
            if (tr != null) Row("CARGO", tr.massCapacity.ToString("F0") + " KG");
            if (l != null) Row("RANGE", l.fixedLaunchDistanceMax + " WORLD TILES");
            if (rf != null && l != null) Row("PROMETHIUM", rf.fuelCapacity.ToString("F0") + "  (" + l.fuelPerTile.ToString("0.#") + " PER TILE)");
            Row("KNIGHTS", pick.knights);
        }

        void DrawPlain(Rect r)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, r.width, 34f), "Configure craft assembly");
            Text.Font = GameFont.Small;
            float y = 44f;
            foreach (PadCraft c in PadCraft.All)
            {
                Rect card = new Rect(0f, y, r.width, 240f);
                Widgets.DrawMenuSection(card);
                GUI.DrawTexture(new Rect(8f, y + 8f, 224f, 224f), c.picture, ScaleMode.ScaleToFit);
                float x = 244f, w = r.width - x - 10f;
                Text.Font = GameFont.Medium; Widgets.Label(new Rect(x, y + 8f, w, 30f), c.label); Text.Font = GameFont.Small;
                Widgets.Label(new Rect(x, y + 40f, w, 48f), c.desc);
                float cy = y + 92f;
                foreach (ThingDefCountClass m in c.cost)
                {
                    int have = pad.Map.resourceCounter.GetCount(m.thingDef);
                    Widgets.ThingIcon(new Rect(x, cy, 22f, 22f), m.thingDef);
                    if (have < m.count) GUI.color = ColoredText.WarningColor;
                    Widgets.Label(new Rect(x + 28f, cy, w - 28f, 24f), m.count + " " + m.thingDef.label + " (" + have + " in storage)");
                    GUI.color = Color.white;
                    cy += 24f;
                }
                if (Widgets.ButtonText(new Rect(r.width - 190f, y + 196f, 180f, 36f), "Order assembly")) Order(c);
                y += 250f;
            }
        }
    }

    /// <summary>"Recover Knights": which Knights this flight brings back.</summary>
    public class Dialog_KnightRecovery : Window
    {
        readonly Building_LandingPad pad;
        readonly List<VehiclePawn> all;
        readonly List<VehiclePawn> chosen = new List<VehiclePawn>();
        Vector2 scroll;
        const float RowH = 58f;
        public override Vector2 InitialSize { get { return CogUI.FrameReady ? new Vector2(1150f, 820f) : new Vector2(620f, 560f); } }
        protected override float Margin { get { return CogUI.FrameReady ? 0f : base.Margin; } }
        public override void PreOpen() { base.PreOpen(); CogWindow.Setup(this); }

        public Dialog_KnightRecovery(Building_LandingPad pad)
        {
            this.pad = pad;
            all = Find.Maps.Where(m => !OrbitalDropUtil.InOrbit(m)).SelectMany(m => m.mapPawns.AllPawnsSpawned).OfType<VehiclePawn>()
                .Where(v => v.Faction == Faction.OfPlayer && ThunderhawkUtil.Capacity(v, pad.Craft?.Storm == true) > 0).ToList();
            doCloseX = true; forcePause = true; absorbInputAroundWindow = true; closeOnClickedOutside = false;
        }

        bool Storm { get { return pad.Craft?.Storm == true; } }

        string Blocked(VehiclePawn v)
        {
            if (!v.Spawned) return "gone";
            if (ThunderhawkUtil.OrderOf(v) != null) return "already being recovered";
            if (!v.CanMoveFinal) return "cannot move (no pilot, or crippled)";
            if (chosen.Count > 0 && !chosen.Contains(v))
            {
                if (chosen[0].Map != v.Map) return "in another place";
                if (chosen[0].def != v.def) return "another class";
                if (chosen.Count >= ThunderhawkUtil.Capacity(v, Storm)) return "the flight is full";
            }
            return null;
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (!CogUI.FrameReady) { DrawPlain(inRect); return; }
            Rect S = CogUI.MachineBack(inRect);
            GUI.BeginGroup(S);
            DrawCog(new Rect(0f, 0f, S.width, S.height));
            GUI.EndGroup();
            CogUI.MachineFront(inRect);
            Rect f = CogUI.FrameOf(inRect);
            if (CogUI.Key(new Rect(f.xMax - 480f, inRect.height - 78f, 280f, 56f), chosen.Count == 0 ? "CHOOSE KNIGHTS" : "PICK THE SPOT", true))
            {
                if (chosen.Count == 0) Messages.Message("Mark at least one Knight to recover.", MessageTypeDefOf.RejectInput, false);
                else if (ThunderhawkUtil.Begin(pad, chosen.ToList())) Close();
            }
            if (CogUI.Key(new Rect(f.xMax - 190f, inRect.height - 78f, 170f, 56f), "CANCEL", false)) Close();
        }

        const float CogRowH = 112f, CogPic = 96f;

        void DrawCog(Rect R)
        {
            float y = CogUI.Header(R, "AUSPEX ++ KNIGHT RECOVERY // " + (pad.Map?.Parent?.LabelCap ?? "GRAVSHIP").ToUpperInvariant(), "ASCENSUS.V1");
            CogUI.Label(new Rect(R.x + 12f, y, R.width - 24f, 20f), "1. MARK THE KNIGHTS TO BRING BACK    2. PICK A SPOT UNDER OPEN SKY    3. THEY LINE THEMSELVES UP AND THE " + (Storm ? "STORMBIRD" : "THUNDERHAWK") + " COMES",
                CogUI.G2, 12, false, TextAnchor.UpperLeft, false, true);
            y += 26f;
            float rightW = 300f;
            Rect L = new Rect(R.x + 12f, y, R.width - rightW - 36f, R.yMax - y - 12f);
            Rect Rt = new Rect(L.xMax + 12f, y, rightW, L.height);
            int cap = chosen.Count > 0 ? ThunderhawkUtil.Capacity(chosen[0], Storm) : 0;
            CogUI.Label(new Rect(L.x, L.y + 4f, L.width - 110f, 22f), "KNIGHTS ON THE GROUND  [" + chosen.Count + (cap > 0 ? " / " + cap : "") + " MARKED]", CogUI.G3, 15, true);
            if (CogUI.Button(new Rect(L.xMax - 98f, L.y, 98f, 28f), "Clear")) chosen.Clear();

            Rect outR = new Rect(L.x, L.y + 36f, L.width, L.height - 36f);
            Rect view = new Rect(0f, 0f, outR.width - 16f, Mathf.Max(outR.height - 4f, all.Count * (CogRowH + 8f)));
            Widgets.BeginScrollView(outR, ref scroll, view);
            if (all.Count == 0) CogUI.Label(new Rect(0f, 10f, view.width, 40f), Storm ? "NO KNIGHT STANDS ON THE GROUND." : "NO ARMIGER OR QUESTORIS STANDS ON THE GROUND.", CogUI.RED, 15, true);
            float ry = 0f;
            foreach (VehiclePawn v in all) { CogRow(new Rect(0f, ry, view.width, CogRowH), v); ry += CogRowH + 8f; }
            Widgets.EndScrollView();

            Rect mp = new Rect(Rt.x, Rt.y, Rt.width, 170f);
            CogUI.Panel(mp, "FLIGHT MANIFEST");
            float sy = mp.y + 34f;
            void Row(string k, string val, Color c) { CogUI.Label(new Rect(mp.x + 12f, sy, 120f, 18f), k, CogUI.G2, 12); CogUI.Label(new Rect(mp.x + 130f, sy, mp.width - 142f, 18f), val, c, 12, false, TextAnchor.UpperLeft, false, true); sy += 20f; }
            Row("MARKED", chosen.Count + (chosen.Count == 1 ? " KNIGHT" : " KNIGHTS"), chosen.Count > 0 ? CogUI.G4 : CogUI.RED);
            if (chosen.Count > 0)
            {
                Row("CLASS", chosen[0].def.label.ToUpperInvariant(), CogUI.G3);
                Row("FROM", chosen[0].Spawned ? chosen[0].Map.Parent.LabelCap.ToUpperInvariant() : "-", CogUI.G3);
                int bays = BaysFor(chosen[0]);
                Row("EMPTY BAYS", bays + " FOR THIS CLASS", CogUI.G4);
                if (bays < chosen.Count) Row("ON DECK", chosen.Count - bays + " TO PLACE BY HAND", CogUI.RED);
            }
            Rect sp = new Rect(Rt.x, mp.yMax + 12f, Rt.width, Rt.yMax - mp.yMax - 12f);
            CogUI.Panel(sp, "CLAMP CAPACITY");
            CogUI.Label(new Rect(sp.x + 12f, sp.y + 34f, sp.width - 24f, sp.height - 44f),
                "ONE FLIGHT CARRIES " + ThunderhawkUtil.Carries(Storm).ToUpperInvariant() + ", FROM ONE PLACE. A KNIGHT WITHOUT AN EMPTY HANGAR BAY IS PLACED BY YOU ON OPEN, UNROOFED GRAVSHIP FLOOR.\n\nA KNIGHT GIVEN ANOTHER ORDER IS LEFT BEHIND.\n\n" +
                "THE FALLEN SHALL RISE. THE CLAMPS HOLD FAST; THE VOID RECEIVES ITS OWN.", CogUI.G2, 12, false, TextAnchor.UpperLeft, true);
        }

        // counted at most once a second: it looks through every hangar
        float baysAt = -99f; VehiclePawn baysKey; int baysN;
        int BaysFor(VehiclePawn v)
        {
            if (baysKey == v && Time.realtimeSinceStartup - baysAt < 1f) return baysN;
            baysKey = v; baysAt = Time.realtimeSinceStartup; baysN = 0;
            while (baysN < 12 && ThunderhawkUtil.FindBays(v, baysN + 1, true, null, pad.Map) != null) baysN++;
            return baysN;
        }

        void CogRow(Rect row, VehiclePawn v)
        {
            string why = Blocked(v);
            bool on = chosen.Contains(v);
            CogUI.Fill(row, on ? CogUI.PANEL_SEL : CogUI.PANEL);
            CogUI.Border(row, on ? CogUI.G4 : Mouse.IsOver(row) ? CogUI.G3 : CogUI.G1, on ? 2f : 1f);
            Rect pic = new Rect(row.x + 8f, row.y + (row.height - CogPic) / 2f, CogPic, CogPic);
            CogUI.Fill(pic, CogUI.GLASS);
            CogUI.Border(pic, CogUI.G1, 1f);
            DrawKnight(pic.ContractedBy(3f), v);
            float tx = pic.xMax + 14f, tw = row.width - (pic.xMax + 14f) - 180f;
            CogUI.Label(new Rect(tx, row.y + 10f, tw, 24f), v.LabelShortCap.ToUpperInvariant(), why == null ? CogUI.G4 : CogUI.G2, 18, true);
            CogUI.Label(new Rect(tx, row.y + 36f, tw, 18f), (v.def.label ?? "").ToUpperInvariant() + "  //  " + (v.Spawned ? v.Map.Parent.LabelCap.ToUpperInvariant() : ""), CogUI.G2, 12);
            if (why != null && !on) CogUI.Label(new Rect(tx, row.y + 60f, tw, 40f), why.ToUpperInvariant(), CogUI.RED, 13, false, TextAnchor.UpperLeft, true);
            else CogUI.Label(new Rect(tx, row.y + 60f, tw, 40f), "PILOT: " + string.Join(", ", TollUtil.Pilots(v).Select(p => p.LabelShort)).ToUpperInvariant(), CogUI.G3, 13, false, TextAnchor.UpperLeft, true);
            if (why != null && !on) return;
            bool was = on;
            CogUI.Check(new Rect(row.xMax - 172f, row.center.y - 14f, 160f, 28f), on ? "MARKED" : "MARK TO RECOVER", ref on);
            if (Widgets.ButtonInvisible(new Rect(row.x, row.y, row.width - 180f, row.height))) on = !on;
            if (on != was) { if (on) chosen.Add(v); else chosen.Remove(v); }
        }

        static void DrawKnight(Rect r, VehiclePawn v)
        {
            KnightClassDef cls = KnightLoadout.ClassFor(v.VehicleDef);
            if (cls != null && KnightPaint.Paintable(v.VehicleDef))
            {
                try { KnightPaint.DrawFacing(r, cls, KnightPaint.Current(v), "south", null); return; }
                catch (System.Exception e) { Log.WarningOnce("[LIK] recovery window: could not draw " + v.LabelShort + " in its paint: " + e.Message, v.thingIDNumber ^ 0x7448); }
            }
            if (v.def.uiIcon != null) GUI.DrawTexture(r, v.def.uiIcon, ScaleMode.ScaleToFit);
        }

        /// <summary>The plain window (used when the cogitator textures are missing).</summary>
        void DrawPlain(Rect r)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, r.width, 34f), "Recover Knights");
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(0f, 36f, r.width, 26f), "One flight: " + ThunderhawkUtil.Carries(Storm) + ", from one place.");
            Rect outer = new Rect(0f, 68f, r.width, r.height - 120f);
            Rect view = new Rect(0f, 0f, outer.width - 18f, Mathf.Max(outer.height - 4f, all.Count * RowH));
            Widgets.BeginScrollView(outer, ref scroll, view);
            if (all.Count == 0) Widgets.Label(new Rect(8f, 8f, view.width, 30f), "None of the Knights it can carry are on the ground.");
            for (int i = 0; i < all.Count; i++)
            {
                VehiclePawn v = all[i];
                Rect row = new Rect(0f, i * RowH, view.width, RowH - 4f);
                string why = Blocked(v);
                if (why == null) Widgets.DrawHighlightIfMouseover(row);
                if (v.def.uiIcon != null) GUI.DrawTexture(new Rect(4f, row.y + 2f, 50f, 50f), v.def.uiIcon, ScaleMode.ScaleToFit);
                if (why != null) GUI.color = Color.gray;
                Widgets.Label(new Rect(62f, row.y + 4f, row.width - 110f, 24f), v.LabelShortCap + " (" + v.def.label + ")");
                Widgets.Label(new Rect(62f, row.y + 27f, row.width - 110f, 24f), (v.Spawned ? v.Map.Parent.LabelCap : "") + (why != null ? " - " + why : ""));
                GUI.color = Color.white;
                bool was = chosen.Contains(v), on = was;
                Widgets.Checkbox(row.xMax - 36f, row.y + 15f, ref on, 24f, why != null && !was);
                if (on != was) { if (!on) chosen.Remove(v); else if (why == null) chosen.Add(v); }
            }
            Widgets.EndScrollView();
            if (chosen.Count == 0) GUI.color = Color.gray;
            if (Widgets.ButtonText(new Rect(r.width - 220f, r.height - 40f, 220f, 38f), "Pick the spot", true, true, chosen.Count > 0) && ThunderhawkUtil.Begin(pad, chosen.ToList())) Close();
            GUI.color = Color.white;
            if (Widgets.ButtonText(new Rect(0f, r.height - 40f, 140f, 38f), "Cancel")) Close();
        }
    }
}
