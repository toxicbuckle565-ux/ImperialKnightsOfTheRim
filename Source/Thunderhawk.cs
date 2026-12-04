using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using SmashTools;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace LIK
{
    /// <summary>
    /// THUNDERHAWK RECOVERY (user 2026-11-29). Knights on the ground line THEMSELVES up (Goto + end rotation, like docking), then a Thunderhawk
    /// flies in, HOVERS just above them (it never lands for a Knight), clamps on, winches them up behind its forward hump, lifts and boosts away.
    /// "It needs to go and drop off the Knight back to the gravship in orbit": it then flies in over the ship and lowers each Knight into an
    /// empty hangar bay (docking = stowing, as usual). Up to 3 Armigers OR 1 Questoris per flight. No range limit.
    /// The Thunderhawk is BUILT on a landing pad on the gravship and ordered from there, no buttons on the Knights (LandingPad.cs).
    /// Knights are never lost: whatever happens to a map or a bay, they wait in WorldComponent_ThunderhawkHold until a bay is free.
    /// </summary>
    public static class ThunderhawkUtil
    {
        /// <summary>How many Knights of this class one flight carries (0 = cannot).</summary>
        public static int Capacity(VehiclePawn v, bool storm)
        {
            switch (v?.def?.defName)
            {
                case "LIK_Armiger": return storm ? 4 : 3;
                case "LIK_Questoris": case "LIK_Destrier": return storm ? 2 : 1;
                case "LIK_Dominus": return storm ? 2 : 0;
                case "LIK_Cerastus": case "LIK_Acastus": return storm ? 1 : 0;
                default: return 0;
            }
        }
        public static string Carries(bool storm) { return storm ? "up to 4 Armigers, 2 Destriers, 2 Questoris, 2 Dominus, 1 Cerastus or 1 Acastus" : "up to 3 Armigers, or 1 Destrier or Questoris"; }
        static bool Storm(Building_LandingPad b) { return b?.Craft?.Storm == true; }

        /// <summary>Twice how far the Knight's picture reaches above its centre (cells), west view: where the clamps take hold.</summary>
        public static float PicHeight(VehiclePawn v)
        {
            switch (v.def.defName) { case "LIK_Armiger": return 4.84f; case "LIK_Destrier": return 5.57f; case "LIK_Cerastus": return 9.64f; case "LIK_Dominus": return 7.74f; case "LIK_Acastus": return 12.94f; default: return 7.16f; }
        }

        public static int RowSpacing(ThingDef d) { return d.defName == "LIK_Armiger" ? 4 : d.defName == "LIK_Dominus" ? 8 : 7; }       // in line on the ground: footprint (Armiger 4x4) and picture
        /// <summary>Closer together once they hang under the hull (the Thunderhawk's bay is ~10 cells long).</summary>
        public static float AboardSpacing(ThingDef d, bool storm) { return d.defName == "LIK_Armiger" ? (storm ? 3f : 3.25f) : 6.15f; }
        /// <summary>Middle of the hanging Knights (cells from the picture centre, + = aft). Stormbird: kept clear of the wing (approved picture).</summary>
        public static float BayX(ThingDef d, int n, bool storm) { return !storm ? 1.75f : d.defName == "LIK_Armiger" ? (n > 3 ? -0.9f : -0.2f - 0.93f * n) : n > 1 ? -2.3f : d.defName == "LIK_Acastus" ? -1.2f : -0.6f; }

        public static ThingDef Def { get { return DefDatabase<ThingDef>.GetNamedSilentFail("LIK_Thunderhawk"); } }

        public static IEnumerable<KnightThunderhawk> Flights()
        {
            ThingDef d = Def;
            if (d == null) yield break;
            foreach (Map m in Find.Maps)
                foreach (Thing t in m.listerThings.ThingsOfDef(d).ToList())
                    if (t is KnightThunderhawk k) yield return k;
        }

        static bool Reserved(Building_KnightHangar h, RecoveryOrder except)
        {
            foreach (KnightThunderhawk k in Flights()) if (k.hangars.Contains(h)) return true;
            foreach (Map m in Find.Maps)
            {
                var c = m.GetComponent<MapComponent_KnightRecovery>();
                if (c != null && c.orders.Any(o => o != except && o.hangars.Contains(h))) return true;
            }
            return false;
        }

        public static bool BayFree(Building_KnightHangar h, VehiclePawn v)
        {
            if (h == null || h.Destroyed || !h.Spawned || h.StowedKnight != null || h.Launching || h.DockOrdered) return false;
            KnightClassDef cls = KnightLoadout.ClassFor(v.VehicleDef);
            return cls != null && h.Supports(cls) && h.FindDockedKnight() == null;
        }

        /// <summary>Empty bays for n Knights like v, all on one ship (null = not enough anywhere).</summary>
        public static List<Building_KnightHangar> FindBays(VehiclePawn v, int n, bool orbitOnly, RecoveryOrder except = null, Map only = null)
        {
            foreach (Map m in Find.Maps.OrderByDescending(OrbitalDropUtil.InOrbit))
            {
                if (only != null && m != only) continue;
                if (orbitOnly && !OrbitalDropUtil.InOrbit(m)) continue;
                var l = m.listerBuildings.AllBuildingsColonistOfClass<Building_KnightHangar>()
                    .Where(h => (!orbitOnly || OrbitalDropUtil.OnGravship(h)) && BayFree(h, v) && !Reserved(h, except)).Take(n).ToList();
                if (l.Count >= n) return l;
            }
            return null;
        }

        /// <summary>Maps a flight still needs (see Patch_KeepDropMap).</summary>
        public static bool KeepsMap(Map m)
        {
            var c = m.GetComponent<MapComponent_KnightRecovery>();
            if (c != null && c.orders.Count > 0) return true;
            if (WorldComponent_ThunderhawkTransit.Keeps(m)) return true;                // a craft on its way there (ThunderhawkTransit.cs)
            ThingDef d = Def;
            if (d != null && m.listerThings.ThingsOfDef(d).Count > 0) return true;
            foreach (ThunderhawkSupport st in SupportUtil.All()) if (st.Map == m || (st.home != null && st.home.Spawned && st.home.Map == m)) return true;
            foreach (KnightThunderhawk k in Flights()) if (k.deployMap == m || k.hangars.Any(h => h != null && h.Spawned && h.Map == m) || (k.home != null && k.home.Spawned && k.home.Map == m)) return true;
            foreach (Map o in Find.Maps)
            {
                var oc = o.GetComponent<MapComponent_KnightRecovery>();
                if (oc != null && oc.orders.Any(r => r.deployMap == m || (r.craft != null && r.craft.Spawned && r.craft.Map == m) || r.hangars.Any(h => h != null && h.Spawned && h.Map == m))) return true;
            }
            return false;
        }

        public static RecoveryOrder OrderOf(VehiclePawn v)
        {
            return v != null && v.Spawned ? v.Map.GetComponent<MapComponent_KnightRecovery>()?.orders.FirstOrDefault(o => o.knights.Contains(v)) : null;
        }

        static void Reject(string s) { Messages.Message(s, MessageTypeDefOf.RejectInput, false); }

        public static RecoveryOrder OrderOf(Building_LandingPad b)
        {
            foreach (Map m in Find.Maps)
            {
                RecoveryOrder o = m.GetComponent<MapComponent_KnightRecovery>()?.orders.FirstOrDefault(x => x.craft == b);
                if (o != null) return o;
            }
            return null;
        }

        /// <summary>The recovery window: true = go on to picking the spot.</summary>
        public static bool Begin(Building_LandingPad craft, List<VehiclePawn> ks)
        {
            string why = craft?.NotReady ?? craft?.NoPilot;
            if (craft == null || why != null) { Reject("It cannot fly: " + (why ?? "it is gone") + "."); return false; }
            if (ks.Count == 0) return false;
            if (ks.Any(k => k.def != ks[0].def || k.Map != ks[0].Map)) { Reject("One flight carries one class of Knight from one place: " + Carries(Storm(craft)) + "."); return false; }
            if (ks.Count > Capacity(ks[0], Storm(craft))) { Reject("Too many Knights for one flight: " + Carries(Storm(craft)) + "."); return false; }
            VehiclePawn stuck = ks.FirstOrDefault(k => !k.CanMoveFinal || OrderOf(k) != null);
            if (stuck != null) { Reject(stuck.LabelShortCap + (OrderOf(stuck) != null ? " is already being recovered." : " cannot move into line (no pilot, or crippled).")); return false; }
            Map map = ks[0].Map;
            GameComponent_LIKDeferred.Next(() =>
            {
                if (!Find.Maps.Contains(map) || ks.Any(k => !k.Spawned)) return;
                Current.Game.CurrentMap = map;
                CameraJumper.TryJump(ks[0]);
                Target(craft, ks);
            });
            return true;
        }

        /// <summary>As many free bays on this ship as there are, up to n.</summary>
        public static List<Building_KnightHangar> SomeBays(VehiclePawn v, int n, Map ship, RecoveryOrder except = null)
        {
            for (int k = n; k > 0; k--) { List<Building_KnightHangar> l = FindBays(v, k, true, except, ship); if (l != null) return l; }
            return new List<Building_KnightHangar>();
        }

        public static List<IntVec3> Spots(int n, IntVec3 c, ThingDef d)
        {
            var l = new List<IntVec3>();
            for (int i = 0; i < n; i++) l.Add(c + new IntVec3(i * RowSpacing(d) - (n - 1) * RowSpacing(d) / 2, 0, 0));
            return l;
        }

        static string Problem(List<VehiclePawn> ks, IntVec3 c)
        {
            Map map = ks[0].Map;
            List<IntVec3> sp = Spots(ks.Count, c, ks[0].def);
            for (int i = 0; i < ks.Count; i++)
            {
                VehiclePawn v = ks[i];
                CellRect r = GenAdj.OccupiedRect(sp[i], Rot4.West, v.def.size);
                if (!r.InBounds(map)) return "Too close to the map edge";
                foreach (IntVec3 x in r) if (x.Roofed(map)) return "Must be under open sky";
                if (!v.DrivableRectOnCell(sp[i], Ext_Vehicles.DestinationHitboxReq.AnyRotation)) return "Not enough room for " + v.LabelShort;
                if (!v.CanReachVehicle(sp[i], PathEndMode.OnCell, Danger.Deadly, TraverseMode.ByPawn)) return v.LabelShort + " cannot reach it";
            }
            return null;
        }

        static void Target(Building_LandingPad craft, List<VehiclePawn> ks)
        {
            Map map = ks[0].Map;
            bool clicked = false;
            ks = ks.OrderBy(k => k.Position.x).ToList();
            // the path checks are too heavy for every frame: remembered for the cell under the mouse
            IntVec3 last = IntVec3.Invalid; string lastP = null;
            System.Func<IntVec3, string> problem = c =>
            {
                if (c != last) { last = c; lastP = ks.Any(k => !k.Spawned || k.Map != map) ? "A Knight is gone" : Problem(ks, c); }
                return lastP;
            };
            var tp = new TargetingParameters { canTargetLocations = true, canTargetPawns = false, canTargetBuildings = false, canTargetItems = false };
            Find.Targeter.BeginTargeting(tp,
                lt =>
                {
                    if (problem(lt.Cell) != null) return;
                    clicked = true;
                    IntVec3 at = lt.Cell;
                    int missing = craft == null || !craft.Spawned ? 0 : ks.Count - SomeBays(ks[0], ks.Count, craft.Map).Count;
                    if (missing <= 0) { Start(craft, ks, at, map, new List<IntVec3>()); return; }
                    // user 2026-11-30: no bay free -> the player places the Knight on the ship's deck
                    Messages.Message((missing == 1 ? "One Knight has" : missing + " Knights have") + " no free hangar bay: place " + (missing == 1 ? "it" : "them") + " on the ship.", MessageTypeDefOf.NeutralEvent, false);
                    KnightDeploy.Place(craft.Map, ks[0].def, missing, "Set down here", deck => Start(craft, ks, at, map, deck), () => Reject("Recovery cancelled."));
                },
                lt =>
                {
                    if (!lt.IsValid) return;
                    Color col = problem(lt.Cell) == null ? Color.green : Color.red;
                    foreach (IntVec3 s in Spots(ks.Count, lt.Cell, ks[0].def)) GenDraw.DrawFieldEdges(GenAdj.OccupiedRect(s, Rot4.West, ks[0].def.size).Cells.ToList(), col);
                },
                lt => lt.IsValid && problem(lt.Cell) == null, null,
                () => { if (!clicked && craft != null && craft.Spawned) CameraJumper.TryJump(craft); },      // cancelled: back to the ship
                null, true,
                lt => { string p = lt.IsValid ? problem(lt.Cell) : null; Widgets.MouseAttachedLabel("Line up for pickup" + (p != null ? " - " + p : "")); });
        }

        static void Start(Building_LandingPad craft, List<VehiclePawn> ks, IntVec3 c, Map map, List<IntVec3> deck)
        {
            if (ks.Any(k => !k.Spawned || k.Map != map)) { Reject("A Knight is gone."); return; }
            int inBays = ks.Count - deck.Count;
            List<Building_KnightHangar> bays = craft == null || craft.NotReady != null || craft.NoPilot != null ? null : inBays <= 0 ? new List<Building_KnightHangar>() : FindBays(ks[0], inBays, true, null, craft.Map);
            if (bays == null) { Reject("The craft, its pilot or its hangar bays are no longer ready."); return; }
            var o = new RecoveryOrder { craft = craft, knights = ks.ToList(), spots = Spots(ks.Count, c, ks[0].def), west = c.x >= map.Size.x / 2, started = Find.TickManager.TicksGame, hangars = bays, deck = deck };
            map.GetComponent<MapComponent_KnightRecovery>().orders.Add(o);
            for (int i = 0; i < ks.Count; i++) { GameComponent_Seek.Instance?.Set(ks[i], false); o.Send(i); }
            Messages.Message(ks.Count == 1 ? ks[0].LabelShortCap + " moves into position for pickup." : ks.Count + " Knights line up for pickup.", ks[0], MessageTypeDefOf.NeutralEvent, false);
        }
    }

    /// <summary>Knights walking into line for one flight.</summary>
    public class RecoveryOrder : IExposable
    {
        public List<VehiclePawn> knights = new List<VehiclePawn>();
        public List<IntVec3> spots = new List<IntVec3>();
        public List<Building_KnightHangar> hangars = new List<Building_KnightHangar>();
        public bool west = true;
        public int started;
        public Building_LandingPad craft;
        public List<IntVec3> deck = new List<IntVec3>();      // set-down spots on the ship for the Knights without a bay (the last ones in line)
        public bool deploy;                  // the other way round: Armigers loaded on the ship for a landing (KnightDeploy.cs)
        public Map deployMap;
        public List<IntVec3> deploySpots = new List<IntVec3>();
        public bool deployWest = true;
        public int flightAt;                 // > 0: the Thunderhawk has left its pad and is over the Knights at this tick
        public const int FlightTicks = 280;
        readonly Dictionary<VehiclePawn, int> tries = new Dictionary<VehiclePawn, int>(), sentAt = new Dictionary<VehiclePawn, int>();
        public int SinceSent(int i) { int t; return sentAt.TryGetValue(knights[i], out t) ? Find.TickManager.TicksGame - t : 99999; }

        public Rot8 Facing { get { return west ? Rot8.West : Rot8.East; } }

        public void Send(int i)
        {
            VehiclePawn v = knights[i];
            int n; tries.TryGetValue(v, out n); tries[v] = n + 1;
            sentAt[v] = Find.TickManager.TicksGame;
            if (Arrived(i)) return;
            try { if (v.ignition != null && !v.ignition.Drafted && v.CanDraft().Accepted) v.ignition.Drafted = true; }
            catch (System.Exception e) { Log.Warning("[LIK] recovery: could not start the engine: " + e.Message); }
            Job job = JobMaker.MakeJob(JobDefOf.Goto, spots[i]);
            job.locomotionUrgency = LocomotionUrgency.Jog;
            if (v.jobs.TryTakeOrderedJob(job, JobTag.Misc, false)) v.vehiclePather.SetEndRotation(Facing);
        }

        public int Tries(int i) { int n; return tries.TryGetValue(knights[i], out n) ? n : 0; }
        public static bool Busy(VehiclePawn v) { return (v.vehiclePather != null && v.vehiclePather.Moving) || (v.CurJob != null && v.CurJob.def == JobDefOf.Goto); }
        /// <summary>Exactly in its place (user 2026-12-01: two of four never moved, they stood a cell off); after a few tries a spot right beside it will do.</summary>
        public bool Arrived(int i) { return !Busy(knights[i]) && knights[i].Position.DistanceTo(spots[i]) <= (Tries(i) > 6 ? 2.3f : Tries(i) > 3 ? 1.5f : 0.1f); }

        /// <summary>Two that cannot get to their places change places, if that shortens both walks together (they were in each other's way).</summary>
        public void TrySwap(int i)
        {
            for (int j = 0; j < knights.Count; j++)
            {
                if (j == i || (Arrived(j) && !Near(knights[i].Position, spots[j]))) continue;
                IntVec3 a = knights[i].Position, b = knights[j].Position;
                if (a.DistanceTo(spots[j]) + b.DistanceTo(spots[i]) >= a.DistanceTo(spots[i]) + b.DistanceTo(spots[j]) - 0.5f) continue;
                IntVec3 t = spots[i]; spots[i] = spots[j]; spots[j] = t;
                return;
            }
        }
        static bool Near(IntVec3 a, IntVec3 b) { return a.DistanceTo(b) <= 1.5f; }

        public void Drop(int i)
        {
            knights.RemoveAt(i); spots.RemoveAt(i);
            if (deploySpots.Count > knights.Count) deploySpots.RemoveAt(Mathf.Min(i, deploySpots.Count - 1));
            if (hangars.Count + deck.Count <= knights.Count) return;
            if (deck.Count > 0) deck.RemoveAt(deck.Count - 1); else if (hangars.Count > 0) hangars.RemoveAt(hangars.Count - 1);
        }

        public void ExposeData()
        {
            Scribe_Collections.Look(ref knights, "knights", LookMode.Reference);
            Scribe_Collections.Look(ref spots, "spots", LookMode.Value);
            Scribe_Collections.Look(ref hangars, "hangars", LookMode.Reference);
            Scribe_Values.Look(ref west, "west", true);
            Scribe_Values.Look(ref started, "started", 0);
            Scribe_Collections.Look(ref deck, "deck", LookMode.Value);
            Scribe_Values.Look(ref deploy, "deploy", false);
            Scribe_References.Look(ref deployMap, "deployMap");
            Scribe_Collections.Look(ref deploySpots, "deploySpots", LookMode.Value);
            Scribe_Values.Look(ref deployWest, "deployWest", true);
            Scribe_Values.Look(ref flightAt, "flightAt", 0);
            Scribe_References.Look(ref craft, "craft");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (knights == null) knights = new List<VehiclePawn>();
                if (spots == null) spots = new List<IntVec3>();
                if (hangars == null) hangars = new List<Building_KnightHangar>();
                if (deck == null) deck = new List<IntVec3>();
                if (deploySpots == null) deploySpots = new List<IntVec3>();
                for (int i = knights.Count - 1; i >= 0; i--) if (knights[i] == null) { knights.RemoveAt(i); if (i < spots.Count) spots.RemoveAt(i); }
                hangars.RemoveAll(h => h == null);
            }
        }
    }

    public class MapComponent_KnightRecovery : MapComponent
    {
        const int TimeoutTicks = 5400;                // 90 seconds to get into line, then it takes whoever is there
        public List<RecoveryOrder> orders = new List<RecoveryOrder>();
        public MapComponent_KnightRecovery(Map map) : base(map) { }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref orders, "recoveryOrders", LookMode.Deep);
            if (orders == null) orders = new List<RecoveryOrder>();
        }

        public override void MapComponentTick()
        {
            if (orders.Count == 0 || Find.TickManager.TicksGame % 30 != 11) return;
            foreach (RecoveryOrder o in orders.ToList())
                try { Run(o); } catch (System.Exception e) { orders.Remove(o); Log.Error("[LIK] Knight recovery: " + e); }
        }

        void Run(RecoveryOrder o)
        {
            for (int i = o.knights.Count - 1; i >= 0; i--)
            {
                VehiclePawn v = o.knights[i];
                string why = null;
                if (v == null || v.Destroyed || v.Dead || !v.Spawned || v.Map != map) why = "is gone";
                else if (o.deploy && !OrbitalDropUtil.HasPilot(v)) why = "has no pilot aboard";      // user 2026-12-01: as for the orbital drop
                else if (v.CurJob != null && v.CurJob.def == JobDefOf.Goto && v.CurJob.targetA.Cell.DistanceTo(o.spots[i]) > 1.5f)
                {
                    if (o.SinceSent(i) < 180) o.Send(i);              // an order from before the line-up that was still going on
                    else why = "was given another order";
                }
                // user 2026-12-01 ('it cancelled 2 Armigers and only picked up 2'): it was dropped after 4 failed tries in 2 seconds (engine just started, another
                // Knight in the way). Now it tries again every 2 seconds until the time is up.
                else if (!o.Arrived(i) && !RecoveryOrder.Busy(v) && o.SinceSent(i) >= 120 && (o.flightAt == 0 || o.Tries(i) < 60))
                {
                    if (o.Tries(i) > 1) o.TrySwap(i);
                    o.Send(i);
                }
                if (why != null) { Leave(o, i, why); continue; }
                if (o.Arrived(i) && v.FullRotation != o.Facing) v.FullRotation = o.Facing;
            }
            if (o.knights.Count == 0) { CallOff(o, null); return; }
            int now = Find.TickManager.TicksGame;
            if (o.flightAt > 0)
            {
                if (now < o.flightAt) return;
                orders.Remove(o);
                KnightThunderhawk.SpawnPickup(map, o);
                return;
            }
            string no = o.craft == null || o.craft.Destroyed ? "it is gone" : o.craft.NotReadyExcept(o) ?? o.craft.NoPilot;
            if (no != null) { CallOff(o, "the craft cannot fly, " + no); return; }
            if (o.deploy && (o.deployMap == null || !Find.Maps.Contains(o.deployMap))) { CallOff(o, "the landing place is gone"); return; }
            bool all = Enumerable.Range(0, o.knights.Count).All(o.Arrived);
            if (!all && now - o.started < TimeoutTicks) return;
            for (int i = o.knights.Count - 1; i >= 0; i--) if (!o.Arrived(i)) Leave(o, i, "did not get into line in time");
            if (o.knights.Count == 0) { CallOff(o, null); return; }

            if (o.deploy)
            {
                int fuel = KnightDeploy.Fuel(o.craft.Craft.Storm);
                if (o.craft.CraftThing.FuelLevel < fuel) { CallOff(o, "not enough promethium"); return; }
                o.craft.CraftThing.RefuelableComp.ConsumeFuel(fuel);
            }
            // the bays can have changed while they walked
            else if (o.hangars.Count + o.deck.Count < o.knights.Count || o.hangars.Any(h => !ThunderhawkUtil.BayFree(h, o.knights[0]) || h.Map != o.craft.Map))
            {
                List<Building_KnightHangar> again = ThunderhawkUtil.SomeBays(o.knights[0], o.knights.Count - o.deck.Count, o.craft.Map, o);
                if (again.Count + o.deck.Count < o.knights.Count) { CallOff(o, "the ship has no empty hangar bays left"); return; }
                o.hangars = again;
            }
            if (o.deploy && o.craft.Map == map)                           // it lifts off its pad and comes straight over
            {
                orders.Remove(o);
                KnightThunderhawk.SpawnPickup(map, o);
                Messages.Message("The " + (o.craft.Craft?.label ?? "Thunderhawk") + " lifts off to load.", o.knights[0], MessageTypeDefOf.PositiveEvent, false);
                return;
            }
            int trip = FlightTime.Between(o.craft.Map, map);                 // user 2026-12-03: from another map it takes a while
            o.flightAt = now + RecoveryOrder.FlightTicks + trip;
            KnightThunderhawk.SpawnTakeoff(o.craft);
            Messages.Message("The " + (o.craft.Craft?.label ?? "Thunderhawk") + " has launched" + (trip > 0 ? " - over the Knights in " + FlightTime.Say(RecoveryOrder.FlightTicks + trip) : "") + ".", o.knights[0], MessageTypeDefOf.PositiveEvent, false);
        }

        void CallOff(RecoveryOrder o, string why)
        {
            orders.Remove(o);
            Messages.Message((o.deploy ? "Deployment" : "Knight recovery") + " called off" + (why != null ? ": " + why : "") + ".", MessageTypeDefOf.NeutralEvent, false);
            if (o.flightAt > 0) WorldComponent_ThunderhawkTransit.Home(o.craft, map, false);
        }

        static void Leave(RecoveryOrder o, int i, string why)
        {
            VehiclePawn v = o.knights[i];
            if (v != null) Messages.Message(v.LabelShortCap + " " + why + " and is left out of the flight.", v, MessageTypeDefOf.NeutralEvent, false);
            o.Drop(i);
        }
    }

    [StaticConstructorOnStartup]
    public static class ThunderhawkGfx
    {
        const string P = "Things/Knights/Thunderhawk/";
        public static readonly Texture2D Icon = ContentFinder<Texture2D>.Get(P + "hull_west");
        public static readonly Material Hull = MaterialPool.MatFrom(P + "hull_west", ShaderDatabase.Transparent);
        public static readonly Material Parked = MaterialPool.MatFrom(P + "hull_parked", ShaderDatabase.Transparent);
        public static readonly Material Shadow = MaterialPool.MatFrom(P + "shadow", ShaderDatabase.Transparent);
        public static readonly Material Jet = MaterialPool.MatFrom(P + "jet", ShaderDatabase.TransparentPostLight);
        public static readonly Material[] Flame = Enumerable.Range(0, 4).Select(i => MaterialPool.MatFrom(P + "flame_" + i, ShaderDatabase.TransparentPostLight)).ToArray();
        public static readonly Material[] Puff = Enumerable.Range(0, 4).Select(i => MaterialPool.MatFrom(P + "puff_" + i, ShaderDatabase.Transparent)).ToArray();
        public static readonly Material Tracer = MaterialPool.MatFrom(BaseContent.WhiteTex, ShaderDatabase.TransparentPostLight, Color.white);
        public static readonly Material Arm = SolidColorMaterials.SimpleSolidColorMaterial(new Color(0.46f, 0.46f, 0.45f));
        public static readonly Material ArmEdge = SolidColorMaterials.SimpleSolidColorMaterial(new Color(0.06f, 0.06f, 0.06f));
        static readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();

        // user 2026-12-01 ('shadows too?'): building shadows, fog and lighting are drawn in later passes than the hull, whatever its height. These copies of the
        // materials come after all of them; used over ground maps while the craft is inside the map (beyond it the edge must still hide it).
        static readonly Dictionary<(Material, int), Material> late = new Dictionary<(Material, int), Material>();
        static int lateQueue;
        /// <summary>A material that is about to be destroyed (a repainted craft): its copies go too.</summary>
        public static void Forget(Material m)
        {
            foreach (var k in late.Keys.Where(x => ReferenceEquals(x.Item1, m)).ToList()) { if (late[k] != null) UnityEngine.Object.Destroy(late[k]); late.Remove(k); }
        }

        public static Material Late(Material m, int plus = 0)
        {
            Material r;
            if (late.TryGetValue((m, plus), out r) && r != null) return r;
            if (lateQueue == 0)
            {
                lateQueue = Mathf.Max(Hull.renderQueue, Jet.renderQueue);
                foreach (Material b in new[] { MatBases.SunShadow, MatBases.SunShadowFade, MatBases.EdgeShadow, MatBases.IndoorMask, MatBases.FogOfWar, MatBases.LightOverlay, MatBases.Darkness, MatBases.Snow, DropLaunchFx.Glow })
                    if (b != null) lateQueue = Mathf.Max(lateQueue, b.renderQueue);
                lateQueue = Mathf.Min(lateQueue + 2, 4990);
                Log.Message("[LIK] craft drawn in pass " + lateQueue + " (hull " + Hull.renderQueue + ", jets " + Jet.renderQueue + ")");
            }
            late[(m, plus)] = r = new Material(m) { renderQueue = lateQueue + plus };
            return r;
        }

        public static void Quad(Material m, Vector3 c, float alt, float w, float h, Quaternion rot, float alpha = 1f, Mesh mesh = null, float light = 1f)
        {
            mpb.SetColor(ShaderPropertyIDs.Color, new Color(light, light, light, alpha));
            Graphics.DrawMesh(mesh ?? MeshPool.plane10, Matrix4x4.TRS(new Vector3(c.x, alt, c.z), rot, new Vector3(w, 1f, h)), m, 0, null, 0, mpb);
        }

        public static void Solid(Material m, float x, float z0, float z1, float alt, float w)
        {
            if (z1 - z0 < 0.01f) return;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(new Vector3(x, alt, (z0 + z1) / 2f), Quaternion.identity, new Vector3(w, 1f, z1 - z0)), m, 0);
        }
    }

    /// <summary>The Stormbird's pictures and the points on them. Art: 3584 px canvas, painted facing west, 22 cells long in the game (bake: Tools/bake_stormbird.py).</summary>
    [StaticConstructorOnStartup]
    public static class StormbirdGfx
    {
        const string P = "Things/Knights/Stormbird/";
        public const float Size = 26.44f;                              // the whole 3584 px canvas, in cells
        public static readonly Vector3 OnPad = new Vector3(-0.72f, 0f, 4.85f), OnGround = new Vector3(-0.72f, 0f, 1.96f);      // picture centre from the footprint centre
        public static readonly Texture2D Icon = ContentFinder<Texture2D>.Get(P + "hull_west");
        public static readonly Material Hull = Mat("hull_west"), HullS = Mat("hull_south"), HullN = Mat("hull_north"), Parked = Mat("hull_parked"), Shadow = Mat("shadow");
        static Material Mat(string n) { return MaterialPool.MatFrom(P + n, ShaderDatabase.Transparent); }
        static Vector2 Px(float x, float y) { return new Vector2((x - 1792f) / 3584f * Size, (1792f - y) / 3584f * Size); }
        public static readonly Vector2[] NozW = { Px(3380, 1429), Px(3300, 1750), Px(3380, 2022) }, NozS = { Px(1279, 770), Px(1467, 700), Px(2111, 700), Px(2305, 770) },
            NozN = { Px(1295, 2636), Px(1469, 2442), Px(2115, 2442), Px(2301, 2636) };
        public static readonly Vector2[] Jets = { Px(700, 2240), Px(1100, 2260), Px(1750, 2260), Px(2100, 2260), Px(3090, 2130) };      // none behind the wing: jets are drawn over it
        /// <summary>Side turrets: screen left / near side first (two), then screen right / far side (two).</summary>
        public static readonly Vector2[] GunsW = { Px(1590, 2205), Px(2250, 2280), Px(1590, 1700), Px(2250, 1650) }, GunsS = { Px(1338, 2125), Px(1340, 1830), Px(2240, 2125), Px(2250, 1830) },
            GunsN = { Px(1379, 1766), Px(1339, 1866), Px(2219, 1766), Px(2269, 1866) };
        public static readonly Vector2 RearW = Px(3312, 1623), RearS = Px(1790, 752), RearN = Px(1789, 2476);
        public static readonly Vector2[] MountW = { Px(2378, 2236), Px(2378, 1500), Px(2378, 2353), Px(2378, 1400), Px(2378, 2520), Px(2378, 1300) },
            MountS = { Px(1160, 1520), Px(2424, 1520), Px(978, 1560), Px(2606, 1560), Px(784, 1610), Px(2794, 1610) }, MountN = { Px(1100, 2200), Px(2480, 2200), Px(900, 2210), Px(2680, 2210), Px(700, 2220), Px(2880, 2220) };
    }

    /// <summary>One Thunderhawk flight: the pickup over the Knights, then (a new one on the ship's map) the delivery into the hangar bays.</summary>
    public class KnightThunderhawk : Thing, IThingHolder
    {
        // ---- picture: 2752 px = 21.5 cells, 128 px per cell, painted facing west
        const float Size = 21.5f;
        public bool storm;                                             // a Stormbird flies this one; saved
        float bayX = 1.75f, spacing = 3.25f;                           // where the Knights hang (Thunderhawk: the bay behind the forward hump); saved
        float BellyZ { get { return storm ? -3.55f : -2.53f; } }
        string Ship { get { return storm ? "Stormbird" : "Thunderhawk"; } }
        void Hang(ThingDef d, int n) { bayX = ThunderhawkUtil.BayX(d, n, storm); spacing = ThunderhawkUtil.AboardSpacing(d, storm); }
        static readonly Vector2[] Nozzles = { Px(2256, 1715), Px(2620, 1572) };
        static readonly Vector2[] Jets = { Px(330, 1815), Px(700, 1815), Px(800, 1815), Px(1170, 1735), Px(1930, 1740), Px(2120, 1740) };
        static Vector2 Px(float x, float y) { return new Vector2((x - 1376f) / 128f, (1376f - y) / 128f); }
        const float Tuck = 1.15f, ClampGap = 0.385f;                   // Knight's top: this far inside / below the belly line
        const float HoverUp = 0.67f, WinchDown = 2.2f;
        // ---- pickup timeline (ticks)
        const int FlyIn = 180, HoverAt = 348, DipFrom = 366, DipTo = 414, ClampAt = 432, WinchTo = 498, LiftTo = 612, PickupEnd = 744;

        static readonly System.Reflection.FieldInfo MaxStacks = AccessTools.Field(typeof(ThingOwner), "maxStacks");
        ThingOwner<Thing> inner;
        // 2026-11-30 (user: 'tried to pick up 2 Questoris but only one got picked up'): was 'one stack only' = one Knight per flight, the others were put back
        ThingOwner<Thing> Inner { get { return inner ?? (inner = new ThingOwner<Thing>(this, false, LookMode.Deep)); } }
        public ThingOwner GetDirectlyHeldThings() { return Inner; }
        public void GetChildHolders(List<IThingHolder> outChildren) { ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings()); }

        public List<Building_KnightHangar> hangars = new List<Building_KnightHangar>();
        List<VehiclePawn> targets = new List<VehiclePawn>();           // pickup: the Knights in line, left to right
        List<VehiclePawn> cargo = new List<VehiclePawn>();             // in slot order (a delivered one stays in the list, so slots keep their place)
        List<Vector3> grabbed = new List<Vector3>();                   // where each Knight stood when it was clamped
        public Building_LandingPad home;                              // the craft's building on its pad (null: none to go back to)
        public enum Leg { Pickup, Delivery, Takeoff, Return, Deploy }
        public List<IntVec3> deck = new List<IntVec3>();               // set-down spots on the ship, for the Knights after the last bay
        public bool deploy; public Map deployMap; List<IntVec3> deploySpots = new List<IntVec3>(); bool deployWest = true;
        const int LowerFrom = 380, LowerTo = 470, SetDownAt = 480;     // Deploy: flies the pickup's path the other way round
        Leg leg;
        bool delivery { get { return leg == Leg.Delivery; } }
        bool west = true;
        int age, stowedCount;
        Vector3 row;                                                   // pickup: centre of the line
        float picH = 4.84f;

        float S { get { return west ? 1f : -1f; } }                    // picture x -> world x
        Rot8 Facing { get { return west ? Rot8.West : Rot8.East; } }

        // ------------------------------------------------------------ making flights
        /// <summary>It stands in line for a craft that is coming in.</summary>
        public bool WaitedFor(VehiclePawn v) { return leg == Leg.Pickup && targets.Contains(v); }
        public static void SpawnPickup(Map map, RecoveryOrder o)
        {
            var k = (KnightThunderhawk)ThingMaker.MakeThing(ThunderhawkUtil.Def);
            k.targets = o.knights.OrderBy(v => v.DrawPos.x).ToList();
            k.hangars = o.hangars.ToList();
            k.deck = o.deck.ToList();
            k.deploy = o.deploy; k.deployMap = o.deployMap; k.deploySpots = o.deploySpots.ToList(); k.deployWest = o.deployWest;
            k.home = o.craft;
            k.west = o.west;
            k.picH = ThunderhawkUtil.PicHeight(k.targets[0]);
            k.storm = o.craft?.Craft?.Storm == true;
            k.Hang(k.targets[0].def, k.targets.Count);
            Vector3 sum = Vector3.zero;
            foreach (VehiclePawn v in k.targets) sum += v.DrawPos;
            k.row = sum / k.targets.Count;
            k.fromPad = o.deploy && k.home != null && k.home.Spawned && k.home.Map == map;
            GenSpawn.Spawn(k, k.row.ToIntVec3(), map);
            k.SetReach(k.row.x, k.row.x);
            if (!k.fromPad) Messages.Message("A " + k.Ship + " is inbound.", new TargetInfo(k.Position, map), MessageTypeDefOf.PositiveEvent, false);
        }

        /// <summary>Knights in 'from' (one class) fly in over the bays. False = nothing moved.</summary>
        public static bool SpawnDelivery(ThingOwner from, List<VehiclePawn> knights, List<Building_KnightHangar> bays, bool watch, Building_LandingPad home, List<IntVec3> deck = null)
        {
            if (bays == null) bays = new List<Building_KnightHangar>();
            int onDeck = Mathf.Max(0, knights.Count - bays.Count);
            if (knights.Count == 0 || onDeck > (deck?.Count ?? 0) || ThunderhawkUtil.Def == null) return false;
            Map map = bays.Count > 0 ? bays[0].Map : home != null && home.Spawned ? home.Map : null;
            if (onDeck > 0 && (home == null || !home.Spawned || home.Map != map)) return false;
            if (map == null || bays.Any(h => h == null || !h.Spawned || h.Map != map)) return false;
            var k = (KnightThunderhawk)ThingMaker.MakeThing(ThunderhawkUtil.Def);
            k.leg = Leg.Delivery;
            k.home = home != null && home.Spawned && home.Map == map ? home : null;
            k.hangars = bays.Take(knights.Count).ToList();
            if (onDeck > 0) k.deck = deck.Take(onDeck).ToList();
            IntVec3 firstStop = k.hangars.Count > 0 ? k.hangars[0].Position : k.deck[0];
            k.west = k.home != null || firstStop.x >= map.Size.x / 2;     // parked facing west: no mirrored flight back to the pad
            k.picH = ThunderhawkUtil.PicHeight(knights[0]);
            k.storm = home != null && home.Craft != null ? home.Craft.Storm : ThunderhawkUtil.Capacity(knights[0], false) < knights.Count;
            k.Hang(knights[0].def, knights.Count);
            GenSpawn.Spawn(k, firstStop, map);
            foreach (VehiclePawn v in knights) { from.Remove(v); if (k.Inner.TryAdd(v)) { k.cargo.Add(v); k.Guns(v); } else Hold.Take(v); }
            k.SetReach(k.StopPos(0).x, k.StopPos(k.Stops - 1).x);
            Messages.Message("A " + k.Ship + " is bringing " + (knights.Count == 1 ? knights[0].LabelShort : knights.Count + " Knights") + " aboard.", new TargetInfo(k.Position, map), MessageTypeDefOf.PositiveEvent, false);
            if (watch) { Current.Game.CurrentMap = map; CameraJumper.TryJump(k.Position, map); }
            return true;
        }

        /// <summary>The loaded Armigers (in 'from') arrive over the battlefield.</summary>
        static bool SpawnDeploy(ThingOwner from, List<VehiclePawn> knights, Map map, List<IntVec3> spots, bool west, Building_LandingPad home, bool storm, bool watch)
        {
            if (knights.Count == 0 || map == null || !Find.Maps.Contains(map) || spots.Count < knights.Count) return false;
            var k = (KnightThunderhawk)ThingMaker.MakeThing(ThunderhawkUtil.Def);
            k.leg = Leg.Deploy; k.home = home; k.storm = storm; k.west = west; k.deploy = true; k.deployMap = map;
            k.deploySpots = spots.Take(knights.Count).ToList();
            k.picH = ThunderhawkUtil.PicHeight(knights[0]);
            k.Hang(knights[0].def, knights.Count);
            Vector3 sum = Vector3.zero;
            foreach (IntVec3 c in k.deploySpots) sum += GenThing.TrueCenter(c, Rot4.West, knights[0].def.size, 0f);
            k.row = sum / knights.Count;
            GenSpawn.Spawn(k, k.row.ToIntVec3(), map);
            foreach (VehiclePawn v in knights) { from.Remove(v); if (k.Inner.TryAdd(v)) { k.cargo.Add(v); k.Guns(v); } else Hold.Take(v); }
            k.SetReach(k.row.x, k.row.x);
            KnightDeploy.Arrived(map);
            Messages.Message("A " + k.Ship + " is bringing in " + (knights.Count == 1 ? knights[0].LabelShort : knights.Count + " Armigers") + ".", new TargetInfo(k.Position, map), MessageTypeDefOf.PositiveEvent, false);
            if (watch) { Current.Game.CurrentMap = map; CameraJumper.TryJump(k.Position, map); }
            return true;
        }

        void TickDeploy()
        {
            if (age == SetDownAt)
                for (int i = 0; i < cargo.Count; i++)
                {
                    VehiclePawn v = cargo[i];
                    if (v == null || !Inner.Contains(v) || i >= deploySpots.Count) continue;
                    Inner.Remove(v);
                    GenSpawn.Spawn(v, deploySpots[i], Map, west ? Rot4.West : Rot4.East, WipeMode.VanishOrMoveAside);
                    Guns(v);
                    v.GetComp<CompKnightHead>()?.Apply();
                    try { if (v.ignition != null && !v.ignition.Drafted && v.CanDraft().Accepted) v.ignition.Drafted = true; }
                    catch (System.Exception e) { Log.Warning("[LIK] deploy: could not start the engine: " + e.Message); }
                    if (v.Drafted) GameComponent_Seek.Instance?.Set(v, true);          // user 2026-12-01: engine running, seeking at once
                }
            if (age == SetDownAt) DefDatabase<SoundDef>.GetNamedSilentFail("LIK_Snd_hangar_clamps_release")?.PlayOneShot(new TargetInfo(Position, Map));
            if (age == LiftTo) Sound(Craft("takeoff"), "Shuttle_Leaving", "ShipTakeoff", "DropPod_Leaving");
            if (age < PickupEnd + tail) return;
            WorldComponent_ThunderhawkTransit.Home(home, Map, false);          // home to its pad, a while if that is another map
            Destroy();
        }

        static void SpawnShipLeg(Building_LandingPad b, Leg l)
        {
            if (b == null || b.Destroyed || !b.Spawned || b.Craft == null || ThunderhawkUtil.Def == null) return;
            var k = (KnightThunderhawk)ThingMaker.MakeThing(ThunderhawkUtil.Def);
            k.leg = l; k.home = b; k.west = true; k.storm = b.Craft.Storm;
            GenSpawn.Spawn(k, b.Position, b.Map);
            k.SetReach(k.HomePos.x, k.HomePos.x);
        }
        public static void SpawnTakeoff(Building_LandingPad b) { SpawnShipLeg(b, Leg.Takeoff); }

        /// <summary>After a flight between maps (ThunderhawkTransit.cs): the Armigers arrive over the battlefield.</summary>
        public static bool SpawnDeployFrom(ThingOwner from, List<VehiclePawn> ks, Map map, List<IntVec3> spots, bool west, Building_LandingPad home, bool storm)
        { return SpawnDeploy(from, ks, map, spots, west, home, storm, false); }

        /// <summary>After a flight between maps: the Knights arrive over their bays (found again if those were taken meanwhile).</summary>
        public static bool SpawnDeliveryFrom(ThingOwner from, List<VehiclePawn> ks, List<Building_KnightHangar> bays, Building_LandingPad home, List<IntVec3> deck)
        {
            if (ks.Count == 0) return false;
            deck = deck ?? new List<IntVec3>();
            if (home == null || !home.Spawned) deck = new List<IntVec3>();
            bays = (bays ?? new List<Building_KnightHangar>()).Where(h => h != null && h.Spawned && ThunderhawkUtil.BayFree(h, ks[0])).ToList();
            if (bays.Count + deck.Count < ks.Count || bays.Any(b => b.Map != bays[0].Map))
            {
                deck = new List<IntVec3>();
                bays = home != null && home.Spawned ? ThunderhawkUtil.SomeBays(ks[0], ks.Count, home.Map) : ThunderhawkUtil.FindBays(ks[0], ks.Count, true);
            }
            return SpawnDelivery(from, ks, bays, false, home, deck);
        }
        public static void SpawnReturn(Building_LandingPad b) { SpawnShipLeg(b, Leg.Return); }

        static WorldComponent_ThunderhawkHold Hold { get { return Find.World.GetComponent<WorldComponent_ThunderhawkHold>(); } }

        // ------------------------------------------------------------ flying
        static float Ez(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }
        static float Ln(float t, float a, float b) { return Mathf.Clamp01((t - a) / (b - a)); }

        public struct Pose { public Vector3 pos; public float height, tilt, flame, jet, parked; }   // pos = picture centre; flame in px (0-650)

        int Stops { get { return Mathf.Max(1, hangars.Count + deck.Count); } }
        const int DSettle = 280, DLower = 90, DStay = 110, DMove = 130;
        int StopStart(int i) { return DSettle + i * (DStay + DMove); }
        int LastLeave { get { return StopStart(Stops - 1) + DStay; } }
        int DeliveryEnd { get { return LastLeave + (HasHome ? 390 : 250); } }
        bool HasHome { get { return home != null && !home.Destroyed && home.Spawned && home.Map == Map && home.Craft != null; } }
        public const int TakeoffEnd = 250, ReturnEnd = 340;

        Pose Now(float t)
        {
            float end = EndOf, c = Mathf.Clamp(t, 0f, end);
            Pose p = leg == Leg.Delivery ? DeliveryPose(c) : leg == Leg.Takeoff ? TakeoffPose(c) : leg == Leg.Return ? ReturnPose(c) : fromPad ? FromPadPose(c) : PickupPose(c);
            if (t < 0f) p.pos.x += S * Beyond(-t, InSpeed, kIn);
            if (t > end) p.pos.x -= S * Beyond(t - end, OutSpeed, kOut);
            return p;
        }

        // ---- 2026-12-01 (user: 'the ship popping into existence'): the painted curves began 58 cells out and ended 67 cells out, in plain view when
        // zoomed out. The same motion now goes on, speeding up, from / to beyond the map edge.
        const float InFrom = 57.7f, InSpeed = 57.7f * 2.4f / FlyIn, OutTo = 67f;
        const int MaxLead = 150, MaxTail = 120;
        int lead, tail; float kIn, kOut;                               // extra ticks before / after, and how hard it speeds up out there; saved
        bool fromPad;                                                  // the line is on its own ship: straight from the pad, no flying off first
        float OutSpeed { get { return 67f * 2.3f / (leg == Leg.Pickup || leg == Leg.Deploy ? PickupEnd - LiftTo : 140f); } }
        float EndOf { get { return leg == Leg.Delivery ? DeliveryEnd : leg == Leg.Takeoff ? TakeoffEnd : leg == Leg.Return ? ReturnEnd : PickupEnd; } }
        static float Beyond(float s, float v, float k) { return v * s + k * s * s; }
        static int Reach(float dist, float near, float v, int cap, out float k)
        {
            k = 0f;
            float d = dist - near;
            if (d <= 0f) return 0;
            int t = Mathf.Min(cap, Mathf.CeilToInt(d / v));
            k = Mathf.Max(0f, (d - v * t) / (t * (float)t));
            return t;
        }
        static float EdgeMargin(Map m) { return OrbitalDropUtil.InOrbit(m) ? 60f : 32f; }
        /// <summary>After it is spawned and loaded: how far it has to come and go.</summary>
        void SetReach(float xIn, float xOut)
        {
            float m = EdgeMargin(Map), w = Map.Size.x;
            if (leg != Leg.Takeoff && !fromPad) lead = Reach((west ? w - xIn : xIn) + m, InFrom, InSpeed, MaxLead, out kIn);
            if (leg != Leg.Return) tail = Reach((west ? xOut : w - xOut) + m, OutTo, OutSpeed, MaxTail, out kOut);
            age = -lead;
        }
        /// <summary>Shuttle flights (world travel): the same beyond the painted curve.</summary>
        public static float ShuttleIn(Map map, float x, float t) { float k; if (t >= 0f || map == null) return 0f; Reach(map.Size.x - x + EdgeMargin(map), InFrom, InSpeed, MaxLead, out k); return Beyond(-t, InSpeed, k); }
        public static float ShuttleOut(Map map, float x, float t) { float k, v = 67f * 2.3f / 140f; if (t <= TakeoffEnd || map == null) return 0f; Reach(x + EdgeMargin(map), OutTo, v, MaxTail, out k); return Beyond(t - TakeoffEnd, v, k); }

        /// <summary>Loading on its own ship: up off the pad, over to the line, then down as usual.</summary>
        Pose FromPadPose(float t)
        {
            Pose p = PickupPose(Mathf.Max(t, HoverAt));
            if (t >= HoverAt) return p;
            float up = 6.5f * Ez(Ln(t, 25f, 110f));
            p.height = up + (HoverUp - 6.5f) * Ez(Ln(t, 250f, HoverAt));
            p.tilt = 4f * Mathf.Sin(Mathf.PI * Ln(t, 100f, 260f)) * Mathf.Sign(HomePos.x - row.x);
            p.jet = Ez(Ln(t, 0f, 25f)); p.flame = 120f * Ez(Ln(t, 10f, 40f)) + 130f * Mathf.Sin(Mathf.PI * Ln(t, 95f, 260f));
            p.parked = 1f - Ln(t, 5f, 60f);
            p.pos = Vector3.Lerp(HomePos, new Vector3(row.x - S * bayX, 0f, ClampZ), Ez(Ln(t, 95f, 265f))) + new Vector3(0f, 0f, p.height);
            return p;
        }

        // ---- guns: straight ahead whenever it changes hands (user 2026-12-01: 'landing reversed the armigers weapons')
        void Guns(VehiclePawn v) { Building_KnightHangar.NeutralGuns(v, Facing); }
        static void EaseGuns(VehiclePawn v, Rot8 facing)
        {
            if (v?.CompVehicleTurrets?.Turrets == null) return;
            foreach (VehicleTurret t in v.CompVehicleTurrets.Turrets)
                try { t.SetTarget(LocalTargetInfo.Invalid); t.TurretRotationTargeted = t.attachedTo != null ? t.defaultAngleRotated : VehicleTurret.TurretRotationFor(facing, t.defaultAngleRotated); }
                catch (System.Exception e) { Log.WarningOnce("[LIK] could not turn " + t.def?.defName + ": " + e.Message, t.GetHashCode() ^ 3); }
        }

        Vector3 HomePos { get { return HasHome ? home.CraftPos : this.TrueCenter(); } }

        /// <summary>Off the pad: engines up, straight up on the jets, then away.</summary>
        Pose TakeoffPose(float t) { return TakeoffFrom(HomePos, t); }
        public static Pose TakeoffFrom(Vector3 home, float t)
        {
            float u = Ln(t, 110f, TakeoffEnd);
            var p = new Pose { jet = Ez(Ln(t, 0f, 25f)) * (1f - Ez(Ln(t, 130f, 190f))), flame = 120f * Ez(Ln(t, 10f, 40f)) + 550f * Ez(Ln(t, 95f, 135f)), tilt = 7f * Ez(u * 3f) };
            p.parked = 1f - Ln(t, 5f, 60f);
            p.height = 6.5f * Ez(Ln(t, 25f, 110f)) + 5f * Ez(u);
            p.pos = home + new Vector3(-67f * Mathf.Pow(u, 2.3f), 0f, p.height);
            return p;
        }

        /// <summary>Back to the pad with nothing aboard.</summary>
        Pose ReturnPose(float t) { return ReturnTo(HomePos, t); }
        public static Pose ReturnTo(Vector3 home, float t)
        {
            float u = Ln(t, 0f, FlyIn);
            var p = new Pose { tilt = 9f * Mathf.Sin(Mathf.PI * Ln(t, 60f, 192f)), jet = Ez(Ln(t, 66f, 132f)) * (1f - Ez(Ln(t, 300f, 335f))) };
            p.flame = (650f - 530f * Ez(Ln(t, 24f, 200f))) * (1f - Ez(Ln(t, 290f, 325f)));
            p.height = t < FlyIn ? 10f - 3.5f * Ez(u) : 6.5f * (1f - Ez(Ln(t, FlyIn, 295f)));
            p.parked = Ln(t, ReturnEnd - 55f, ReturnEnd - 5f);
            p.pos = home + new Vector3(57.7f * Mathf.Pow(1f - u, 2.4f), 0f, p.height);
            return p;
        }

        float ClampZ { get { return row.z + picH / 2f + ClampGap - BellyZ; } }

        Pose PickupPose(float t)
        {
            var p = new Pose();
            float x = 0f, h;
            if (t < FlyIn)
            {
                float u = t / FlyIn;
                x = 57.7f * Mathf.Pow(1f - u, 2.4f); h = 10f - 3.5f * Ez(u);
                p.tilt = 9f * Mathf.Sin(Mathf.PI * Ln(t, 60f, 192f)); p.flame = 650f - 380f * Ez(Ln(t, 24f, 144f)); p.jet = Ez(Ln(t, 66f, 132f));
            }
            else if (t < HoverAt)
            {
                h = Mathf.Lerp(6.5f, HoverUp, Ez(Ln(t, FlyIn, HoverAt)));
                p.tilt = 9f * Mathf.Sin(Mathf.PI * Ln(t, 60f, 192f)); p.flame = 270f - 150f * Ln(t, FlyIn, 330f); p.jet = 1f;
            }
            else if (t < WinchTo)
            {
                float dip = Ez(Ln(t, DipFrom, DipTo));
                h = HoverUp * (1f - dip) + 0.05f * Mathf.Sin(t / 12f) * (1f - dip); p.flame = 120f; p.jet = 1f;
            }
            else if (t < LiftTo) { h = 6.5f * Ez(Ln(t, WinchTo, LiftTo)); p.flame = 120f + 130f * Ez(Ln(t, WinchTo, 552f)); p.jet = 1f; }
            else
            {
                float u = Ln(t, LiftTo, PickupEnd);
                x = -67f * Mathf.Pow(u, 2.3f); h = 6.5f + 5f * Ez(u); p.tilt = 7f * Ez(Ln(t, LiftTo, LiftTo + 48f));
                p.flame = 250f + 420f * Ez(Ln(t, LiftTo - 6f, LiftTo + 24f)); p.jet = 1f - Ez(Ln(t, LiftTo + 24f, LiftTo + 78f));
            }
            p.height = h;
            p.pos = new Vector3(row.x + S * (x - bayX), 0f, ClampZ + h);
            p.tilt *= S;
            return p;
        }

        Vector3 StopPos(int i)
        {
            Building_KnightHangar h = i < hangars.Count ? hangars[i] : null;
            VehiclePawn v = i < cargo.Count ? cargo[i] : null;
            Vector3 spot = h != null && h.Spawned && v != null ? h.StowedDrawPos(v.VehicleDef) : i >= hangars.Count && i - hangars.Count < deck.Count && v != null ? GenThing.TrueCenter(deck[i - hangars.Count], Rot4.West, v.def.size, 0f) : this.TrueCenter();
            return new Vector3(spot.x - S * bayX - Slot(i), 0f, spot.z + picH / 2f - Tuck - BellyZ + WinchDown);
        }

        Pose DeliveryPose(float t)
        {
            var p = new Pose { jet = 1f, flame = 120f };
            Vector3 at;
            if (t < DSettle)
            {
                float u = Ln(t, 0f, FlyIn);
                p.height = t < FlyIn ? 10f - 3.5f * Ez(u) : 6.5f * (1f - Ez(Ln(t, FlyIn, DSettle)));
                at = StopPos(0) + new Vector3(S * 57.7f * Mathf.Pow(1f - u, 2.4f), 0f, 0f);
                p.tilt = 9f * Mathf.Sin(Mathf.PI * Ln(t, 60f, 192f)); p.flame = 650f - 530f * Ez(Ln(t, 24f, 200f)); p.jet = Ez(Ln(t, 66f, 132f));
            }
            else if (t < LastLeave)
            {
                int i = Mathf.Clamp((int)((t - DSettle) / (DStay + DMove)), 0, Stops - 1);
                at = StopPos(i);
                float m = t - StopStart(i) - DStay;
                if (m > 0f && i + 1 < Stops) at = Vector3.Lerp(at, StopPos(i + 1), Ez(m / DMove));
            }
            else if (HasHome)
            {
                float L = LastLeave;                                     // across the ship to its pad, then down onto it
                at = Vector3.Lerp(StopPos(Stops - 1), HomePos, Ez(Ln(t, L + 50, L + 230)));
                p.height = 3.5f * Ez(Ln(t, L, L + 60)) * (1f - Ez(Ln(t, L + 230, L + 340)));
                p.flame = 120f * (1f - Ez(Ln(t, L + 335, L + 375))); p.jet = 1f - Ez(Ln(t, L + 345, L + 385));
                p.parked = Ln(t, DeliveryEnd - 55f, DeliveryEnd - 5f);
            }
            else
            {
                float u = Ln(t, LastLeave + 110, DeliveryEnd);
                p.height = 6.5f * Ez(Ln(t, LastLeave, LastLeave + 110)) + 5f * Ez(u);
                at = StopPos(Stops - 1) + new Vector3(-S * 67f * Mathf.Pow(u, 2.3f), 0f, 0f);
                p.flame = 120f + 550f * Ez(Ln(t, LastLeave + 90, LastLeave + 140)); p.tilt = 7f * Ez(u * 3f); p.jet = 1f - Ez(Ln(t, LastLeave + 130, LastLeave + 190));
            }
            p.pos = at + new Vector3(0f, 0f, p.height);
            p.tilt *= S;
            return p;
        }

        /// <summary>Where Knight i hangs along the bay (world x from the bay centre).</summary>
        float Slot(int i) { return cargo.Count < 2 ? 0f : (i - (cargo.Count - 1) / 2f) * spacing; }

        Vector3 Aboard(Pose p, int i)
        {
            Vector3 off = new Vector3(S * bayX + Slot(i), 0f, BellyZ - picH / 2f + Tuck);
            return p.pos + Quaternion.AngleAxis(p.tilt, Vector3.up) * off;
        }

        // ------------------------------------------------------------ ticking
        protected override void Tick()
        {
            base.Tick();
            if (!Spawned) return;
            // the craft's own sounds (2026-12-03): rocket+jet approach, hover roar while over the Knights, ramp/clamps, take-off, pad landing
            if (age == 0)
            {
                if (leg == Leg.Takeoff || (leg == Leg.Pickup && fromPad)) Sound(Craft("takeoff"), "Shuttle_Leaving");
                else Sound(Craft("approach"), "Shuttle_Landing");
            }
            if (leg == Leg.Return && age == Mathf.Max(1, ReturnEnd - 312)) Sound(Craft("land"), "Shuttle_Landing");     // touchdown ~5.2 s into the sound
            age++;
            Hover(leg == Leg.Pickup || leg == Leg.Deploy ? age >= HoverAt - 30 && age < LiftTo : leg == Leg.Delivery && age >= DSettle - 40 && age < LastLeave);
            Dust();
            if (leg == Leg.Delivery) TickDelivery();
            else if (leg == Leg.Pickup) TickPickup();
            else if (leg == Leg.Deploy) TickDeploy();
            else if (age >= EndOf + tail) Destroy();
        }

        string Craft(string ev) { return "LIK_Snd_" + (storm ? "stormbird_" : "thunderhawk_") + ev; }

        Verse.Sound.Sustainer hover;
        /// <summary>The hover roar (a loop) while it holds over the Knights; it fades when the take-off sound takes over.</summary>
        void Hover(bool on)
        {
            if (!on)
            {
                if (hover != null && !hover.Ended) hover.End();
                hover = null;
                return;
            }
            if (hover == null || hover.Ended)
            {
                SoundDef d = DefDatabase<SoundDef>.GetNamedSilentFail(Craft("hover_loop"));
                if (d == null || !d.sustain) return;
                hover = d.TrySpawnSustainer(Verse.Sound.SoundInfo.InMap(new TargetInfo(Position, Map), Verse.Sound.MaintenanceType.PerTick));
            }
            hover?.Maintain();
        }

        void Sound(params string[] names)
        {
            foreach (string n in names)
            {
                SoundDef s = DefDatabase<SoundDef>.GetNamedSilentFail(n);
                if (s != null && !s.sustain) { s.PlayOneShot(new TargetInfo(Position, Map)); return; }
            }
        }

        void TickPickup()
        {
            if (age == FlyIn) foreach (VehiclePawn v in targets) if (v != null && v.Spawned && !v.Dead) EaseGuns(v, Facing);      // guns front while it settles over them
            if (age == ClampAt - 162) Sound(Craft("ramp"));                          // clamps run out; its clunk (2.7 s in) lands with the lock
            if (age == ClampAt) Clamp();
            if (age == LiftTo) Sound(Craft("takeoff"), "Shuttle_Leaving", "ShipTakeoff", "DropPod_Leaving");
            if (age < PickupEnd + tail) return;
            bool watch = Find.CurrentMap == Map && !WorldRendererUtility.WorldSelected;
            List<VehiclePawn> ks = cargo.Where(v => v != null && Inner.Contains(v)).ToList();
            // user 2026-12-03: to another map it takes a while (ThunderhawkTransit.cs); the Knights ride along, held until it arrives
            if (ks.Count > 0)
            {
                int trip = 0; ThunderhawkTrip x = null;
                if (deploy && deployMap != null && Find.Maps.Contains(deployMap))
                {
                    trip = FlightTime.Between(Map, deployMap);
                    x = new ThunderhawkTrip { kind = ThunderhawkTrip.Kind.Deploy, pad = home, storm = storm, knights = ks, map = deployMap, spots = deploySpots.ToList(), west = deployWest };
                }
                else if (!deploy)
                {
                    List<Building_KnightHangar> free = hangars.Where(h => h != null && h.Spawned && ThunderhawkUtil.BayFree(h, ks[0])).ToList();
                    Map to = free.Count > 0 ? free[0].Map : home != null && home.Spawned ? home.Map : null;
                    trip = FlightTime.Between(Map, to);
                    x = new ThunderhawkTrip { kind = ThunderhawkTrip.Kind.Deliver, pad = home, storm = storm, knights = ks, bays = free, spots = deck.ToList() };
                }
                if (trip > 0 && x != null)
                {
                    hangars.Clear();
                    WorldComponent_ThunderhawkTransit.Carry(x, Inner, trip);
                    Messages.Message("The " + Ship + " is on its way " + (deploy ? "to " + deployMap.Parent.LabelCap : "back to the ship") + " - " + FlightTime.Say(trip) + ".", MessageTypeDefOf.PositiveEvent, false);
                    Destroy();
                    return;
                }
            }
            if (ks.Count > 0 && deploy)
            {
                if (!SpawnDeploy(Inner, ks, deployMap, deploySpots, deployWest, home, storm, watch))
                {
                    // the battlefield is gone: back to the ship, or held until a bay is free
                    if (!SpawnDelivery(Inner, ks, home != null && home.Spawned ? ThunderhawkUtil.FindBays(ks[0], ks.Count, true, null, home.Map) : null, watch, home))
                        foreach (VehiclePawn v in ks) { Inner.Remove(v); Hold.Take(v); }
                }
            }
            else if (ks.Count > 0)
            {
                List<Building_KnightHangar> bays = hangars.Where(h => ThunderhawkUtil.BayFree(h, ks[0])).ToList();
                hangars.Clear();                                        // no longer reserved by this flight
                if (bays.Count + deck.Count < ks.Count || bays.Any(b => b.Map != bays[0].Map)) bays = home != null && home.Spawned ? ThunderhawkUtil.SomeBays(ks[0], ks.Count, home.Map) : ThunderhawkUtil.FindBays(ks[0], ks.Count, true);
                if (!SpawnDelivery(Inner, ks, bays, watch, home, deck)) foreach (VehiclePawn v in ks) { Inner.Remove(v); Hold.Take(v); }
            }
            else WorldComponent_ThunderhawkTransit.Home(home, Map, false);
            Destroy();
        }

        void Clamp()
        {
            foreach (VehiclePawn v in targets)
            {
                if (v == null || v.Destroyed || v.Dead || !v.Spawned || v.Map != Map) continue;
                Vector3 at = v.DrawPos;
                if (RecoveryOrder.Busy(v) || Mathf.Abs(at.z - row.z) > 3f || Mathf.Abs(at.x - row.x) > (targets.Count - 1) / 2f * ThunderhawkUtil.RowSpacing(v.def) + 3f)
                {
                    Messages.Message(v.LabelShortCap + " left the line and is not picked up.", v, MessageTypeDefOf.NeutralEvent, false);
                    continue;
                }
                if (v.ignition != null && v.ignition.Drafted) v.ignition.Drafted = false;
                IntVec3 cell = v.Position; Map map = Map; Rot4 rot = v.Rotation;
                Guns(v);
                v.DeSpawn();
                if (!Inner.TryAdd(v))
                {
                    GenSpawn.Spawn(v, cell, map, rot, WipeMode.VanishOrMoveAside);
                    Messages.Message(v.LabelShortCap + " could not be clamped and is left behind.", v, MessageTypeDefOf.NegativeEvent, false);
                    continue;
                }
                cargo.Add(v); grabbed.Add(at);
            }
            targets.Clear();
            DefDatabase<SoundDef>.GetNamedSilentFail("LIK_Snd_hangar_clamps_lock")?.PlayOneShot(new TargetInfo(Position, Map));
            if (cargo.Count == 0) Messages.Message("The " + Ship + " leaves empty.", MessageTypeDefOf.NeutralEvent, false);
        }

        /// <summary>On its chosen spot; built over meanwhile: a bay that has become free, else the nearest open deck, else it waits in orbit.</summary>
        void SetOnDeck(VehiclePawn v, IntVec3 c)
        {
            if (KnightDeploy.DeckProblem(v.def, c, Map) != null)
            {
                Building_KnightHangar h = ThunderhawkUtil.SomeBays(v, 1, Map).FirstOrDefault();
                if (h != null && h.ReceiveKnight(v)) return;
                c = KnightDeploy.NearestDeck(v.def, c, Map);
                if (!c.IsValid) { Hold.Take(v); return; }
                Messages.Message(v.LabelShortCap + "'s place was taken: it is set down nearby.", new TargetInfo(c, Map), MessageTypeDefOf.NeutralEvent, false);
            }
            GenSpawn.Spawn(v, c, Map, west ? Rot4.West : Rot4.East, WipeMode.VanishOrMoveAside);
            Guns(v);
            v.GetComp<CompKnightHead>()?.Apply();
        }

        void TickDelivery()
        {
            for (int i = 0; i < cargo.Count; i++)                        // it turns to its bay's side when it is lowered: the guns turn with it
                if (age == StopStart(i) + 1 && i < hangars.Count && hangars[i] != null && hangars[i].Spawned && cargo[i] != null && Inner.Contains(cargo[i])) Building_KnightHangar.NeutralGuns(cargo[i], hangars[i].Geo.Rot8);
            if (stowedCount < cargo.Count && age >= StopStart(stowedCount) + DLower)
            {
                int i = stowedCount++;
                VehiclePawn v = cargo[i];
                Building_KnightHangar h = i < hangars.Count ? hangars[i] : null;
                if (v != null && Inner.Contains(v))
                {
                    Inner.Remove(v);
                    if (i >= hangars.Count && i - hangars.Count < deck.Count) SetOnDeck(v, deck[i - hangars.Count]);
                    else if (h == null || !h.Spawned || h.Map != Map || !h.ReceiveKnight(v)) Hold.Take(v);
                }
            }
            if (age == LastLeave) Sound(Craft("takeoff"), "Shuttle_Leaving", "ShipTakeoff", "DropPod_Leaving");
            if (age >= DeliveryEnd + (HasHome ? 0 : tail)) Destroy();
        }

        /// <summary>Whatever removes this flight, its Knights are kept.</summary>
        public void Rescue()
        {
            foreach (VehiclePawn v in Inner.OfType<VehiclePawn>().ToList()) { Inner.Remove(v); Hold.Take(v); }
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            Rescue();
            base.Destroy(mode);
        }

        // ------------------------------------------------------------ dust (picture only, not saved)
        class Mote { public float x, z, vx, vz, size, peak; public int age, life, k; }
        readonly List<Mote> dust = new List<Mote>();

        void Dust()
        {
            for (int i = dust.Count - 1; i >= 0; i--)
            {
                Mote m = dust[i];
                m.x += m.vx; m.z += m.vz; m.vx *= 0.983f; m.vz *= 0.983f; m.size += 0.033f;
                if (++m.age >= m.life) dust.RemoveAt(i);
            }
            if ((leg != Leg.Pickup && leg != Leg.Deploy) || Find.CurrentMap != Map) return;
            Pose p = Now(age);
            if (p.jet < 0.3f || p.height > 4.5f) return;
            float pw = (1f - p.height / 4.5f) * p.jet * (picH > 6f ? 0.7f : 1f);
            if (Rand.Value > pw * 0.9f) return;
            for (int n = 0; n < 3; n++)
            {
                float th = Rand.Range(0f, Mathf.PI * 2f), q = Rand.Range(0.35f, 1f), sp = Rand.Range(0.077f, 0.154f) * (0.5f + 0.5f * pw);
                if (ShipCover.Space(Map, new IntVec3((int)(p.pos.x + Mathf.Cos(th) * 8.3f * q), 0, (int)(p.pos.z - p.height - (ClampZ - row.z) - 1.2f)))) continue;      // no dust in space
                dust.Add(new Mote
                {
                    x = p.pos.x + Mathf.Cos(th) * 8.3f * q, z = p.pos.z - p.height - (ClampZ - row.z) - 1.2f + Mathf.Sin(th) * 2.4f * q,
                    vx = Mathf.Cos(th) * sp, vz = Mathf.Sin(th) * sp * 0.4f, size = Rand.Range(2.3f, 4.2f), life = Rand.Range(90, 180),
                    k = Rand.Range(0, 4), peak = Rand.Range(0.2f, 0.4f) * (0.4f + 0.6f * pw)
                });
            }
        }

        // ------------------------------------------------------------ drawing
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            Pose p = Now(age);
            ShipCover.Add(Map, p.pos, west, storm);
            if (leg == Leg.Pickup || leg == Leg.Deploy)
            {
                float hgt = Mathf.Max(0f, p.height), gz = p.pos.z - p.height - (ClampZ - row.z);
                float sz = storm ? StormbirdGfx.Size : Size;
                Vector3 sc = new Vector3(p.pos.x + hgt * 0.35f, 0f, gz - 0.8f - hgt * 0.15f);
                bool orbit = OrbitalDropUtil.InOrbit(Map);
                if (!orbit)
                    ThunderhawkGfx.Quad(storm ? StormbirdGfx.Shadow : ThunderhawkGfx.Shadow, sc, AltitudeLayer.Shadows.AltitudeFor(), sz, sz * 0.45f, Quaternion.identity,
                        Mathf.Clamp01(0.5f - 0.025f * hgt), west ? null : MeshPool.GridPlaneFlip(Vector2.one));
                else
                {
                    Mesh fm = ShipCover.OnFloor(thingIDNumber, Map, sc, sz, sz * 0.45f, !west);
                    if (fm != null) ThunderhawkGfx.Quad(storm ? StormbirdGfx.Shadow : ThunderhawkGfx.Shadow, Vector3.zero, AltitudeLayer.Shadows.AltitudeFor(), 1f, 1f, Quaternion.identity, Mathf.Clamp01(0.5f - 0.025f * hgt), fm);
                }
                if (p.jet > 0.02f && hgt < 7f && !(orbit && ShipCover.Space(Map, new IntVec3((int)p.pos.x, 0, (int)(gz - 1.5f)))))
                    DropLaunchFx.Quad(DropLaunchFx.Glow, new Vector3(p.pos.x, 0f, gz - 1.5f), AltitudeLayer.MoteLow.AltitudeFor(), 24f, 9f, new Color(0.47f, 0.44f, 1f, 0.45f * p.jet * (1f - hgt / 7f)));
                float da = AltitudeLayer.Item.AltitudeFor();
                for (int i = 0; i < dust.Count; i++)
                {
                    Mote m = dust[i];
                    float u = m.age / (float)m.life;
                    ThunderhawkGfx.Quad(ThunderhawkGfx.Puff[m.k], new Vector3(m.x, 0f, m.z), da + i * 0.0005f, m.size, m.size * 0.7f, Quaternion.identity, m.peak * Mathf.Min(u * 3.2f, 1f) * Mathf.Pow(1f - u, 1.1f) * 1.25f);
                }
            }
            System.Action cargoDraw = null;
            if (leg == Leg.Pickup || leg == Leg.Delivery || leg == Leg.Deploy) cargoDraw = () => DrawCargo(p, p.height > 2.5f && AboveFog(Map) && FogUnder(p.pos) ? AltitudeLayer.FogOfWar.AltitudeFor() + 0.01f : AltitudeLayer.PawnState.AltitudeFor());
            DrawShip(p, age, west, cargoDraw, storm, Map, HasHome || (home != null && home.Spawned) ? home.CraftThing : null);
        }

        /// <summary>Hull, jets and engine flames at this pose (also the shuttle's take-off and landing).</summary>
        // user 2026-12-01 ('the fog is covering the ship'): over the ground it is drawn above the fog of unexplored rooms. That is above the lighting too, so
        // it is darkened by the sky's own light (as on the strafing runs). On the orbital map it stays in the ship's lamp light.
        public static float SkyLight(Map map) { return Mathf.Lerp(0.55f, 1f, map.skyManager.CurSkyGlow); }
        public static bool Inside(Map map, Vector3 p) { return AboveFog(map) && p.x > 14f && p.x < map.Size.x - 14f && p.z > 10f && p.z < map.Size.z - 10f; }
        public static bool AboveFog(Map map) { return map != null && !OrbitalDropUtil.InOrbit(map); }
        bool FogUnder(Vector3 at)
        {
            for (int x = -9; x <= 9; x += 3)
                for (int z = -6; z <= 0; z += 2) { IntVec3 c = new IntVec3((int)at.x + x, 0, (int)at.z + z); if (c.InBounds(Map) && c.Fogged(Map)) return true; }
            return false;
        }

        public static void DrawShip(Pose p, int age, bool west, System.Action cargoDraw, bool storm = false, Map map = null, Building_ThunderhawkCraft craft = null)
        {
            bool inside = Inside(map, p.pos);
            Vector2[] Jets = storm ? StormbirdGfx.Jets : KnightThunderhawk.Jets, Nozzles = storm ? StormbirdGfx.NozW : KnightThunderhawk.Nozzles;
            float Size = storm ? StormbirdGfx.Size : KnightThunderhawk.Size;
            Quaternion rot = Quaternion.AngleAxis(p.tilt, Vector3.up);
            float S = west ? 1f : -1f;
            bool above = AboveFog(map);
            Material hullM = CraftPaint.Mat(craft, storm, CraftPaint.West), parkedM = p.parked > 0.001f ? CraftPaint.Mat(craft, storm, CraftPaint.Parked) : null, hullPlain = hullM;
            if (inside) hullM = ThunderhawkGfx.Late(hullM);
            float light = inside ? SkyLight(map) : 1f;                      // only the late pass is not darkened by the game itself (user 2026-12-01: far too dark)
            float hullAlt = above ? AltitudeLayer.FogOfWar.AltitudeFor() + 0.28f : AltitudeLayer.Skyfaller.AltitudeFor(), jetAlt = AltitudeLayer.Pawn.AltitudeFor() - 0.05f;
            // blue jets, straight down, behind the Knights
            if (p.jet > 0.03f)
                for (int i = 0; i < Jets.Length; i++)
                {
                    float fl = (0.9f + 0.2f * Flicker(age, i)) * (0.55f + 0.45f * p.jet);
                    Vector3 at = p.pos + rot * new Vector3(Jets[i].x * S, 0f, Jets[i].y);
                    float h = 3.02f * fl;
                    ThunderhawkGfx.Quad(ThunderhawkGfx.Jet, at + new Vector3(0f, 0f, 0.675f * fl - h / 2f), jetAlt, 2.48f, h, Quaternion.identity, Mathf.Clamp01(p.jet * 1.15f));
                }
            cargoDraw?.Invoke();
            if (p.parked > 0.001f && west)                               // ramp, doors and gear open / close instead of switching pictures
            {
                float a = Mathf.Clamp01((1f - p.parked) * 2.5f);
                if (a > 0.01f) ThunderhawkGfx.Quad(hullM, p.pos, hullAlt, Size, Size, rot, a, null, light);
                ThunderhawkGfx.Quad(inside ? ThunderhawkGfx.Late(parkedM) : parkedM, p.pos, hullAlt + 0.01f, Size, Size, rot, Mathf.Clamp01(p.parked * 1.7f), null, light);
            }
            else if (above) ThunderhawkGfx.Quad(hullM, p.pos, hullAlt, Size, Size, rot, 1f, west ? null : MeshPool.GridPlaneFlip(Vector2.one), light);
            else Graphics.DrawMesh(west ? MeshPool.GridPlane(new Vector2(Size, Size)) : MeshPool.GridPlaneFlip(new Vector2(Size, Size)),
                Matrix4x4.TRS(new Vector3(p.pos.x, hullAlt, p.pos.z), rot, Vector3.one), hullPlain, 0);
            if (p.flame > 25f)
                for (int i = 0; i < Nozzles.Length; i++)
                {
                    float len = p.flame / 128f * (0.92f + 0.16f * Flicker(age, i + 10)) * 1.15f, wid = 3.56f * Mathf.Min(1f, 0.6f + p.flame / 600f);
                    Quaternion dir = west ? rot : rot * Quaternion.AngleAxis(180f, Vector3.up);
                    Vector3 at = p.pos + rot * new Vector3(Nozzles[i].x * S, 0f, Nozzles[i].y) + dir * new Vector3(len / 2f, 0f, 0f);
                    ThunderhawkGfx.Quad(inside ? ThunderhawkGfx.Late(ThunderhawkGfx.Flame[(((age / 4 + i) % 4) + 4) % 4], 1) : ThunderhawkGfx.Flame[(((age / 4 + i) % 4) + 4) % 4], at, hullAlt + 0.02f + i * 0.005f, len, wid, dir);
                }
        }

        static float Flicker(int age, int i) { return Mathf.PerlinNoise(age * 0.31f, i * 7.3f); }

        void DrawCargo(Pose p, float alt)
        {
            float belly = p.pos.z + BellyZ + 0.6f;
            if (leg == Leg.Pickup && age < ClampAt)
            {
                float e = Ez(Ln(age, DipFrom - 6f, DipTo));              // the clamp arms reach down to the Knights in line
                if (e > 0f) foreach (VehiclePawn v in targets)
                    if (v != null && v.Spawned) Arms(v.DrawPos.x, belly, Mathf.Lerp(belly, v.DrawPos.z + picH / 2f - 0.8f, e), alt, ArmOut);
                return;
            }
            for (int i = delivery ? stowedCount : 0; i < cargo.Count; i++)
            {
                VehiclePawn v = cargo[i];
                if (v == null || !Inner.Contains(v)) continue;
                Vector3 at = Aboard(p, i);
                Rot8 face = Facing;
                if (leg == Leg.Deploy && i < deploySpots.Count) at = Vector3.Lerp(at, GenThing.TrueCenter(deploySpots[i], Rot4.West, v.def.size, 0f), Ez(Ln(age, LowerFrom, LowerTo)));
                if (leg == Leg.Pickup && i < grabbed.Count) at = Vector3.Lerp(grabbed[i], at, age >= WinchTo ? 1f : Ez(Ln(age, ClampAt + 6, WinchTo)));
                if (delivery && i == stowedCount)
                {
                    float d = Ez(Ln(age, StopStart(i), StopStart(i) + DLower));
                    at.z -= WinchDown * d;
                    if (d > 0f && i < hangars.Count && hangars[i] != null && hangars[i].Spawned) face = hangars[i].Geo.Rot8;
                }
                Arms(at.x, belly, at.z + picH / 2f - 0.8f, alt, ArmOut);
                OrbitalDropDraw.DrawKnight(v, at, alt, face);
            }
        }

        float ArmOut { get { return picH > 9f ? 1.1f : 0.46f; } }        // clamps farther apart on the tall Knights

        static void Arms(float x, float top, float tip, float alt, float outX)
        {
            for (int q = -1; q <= 1; q += 2)
            {
                ThunderhawkGfx.Solid(ThunderhawkGfx.ArmEdge, x + q * outX, tip, top, alt - 0.04f, 0.46f);
                ThunderhawkGfx.Solid(ThunderhawkGfx.Arm, x + q * outX, tip, top, alt - 0.03f, 0.27f);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref inner, "inner", this);
            Scribe_Collections.Look(ref hangars, "hangars", LookMode.Reference);
            Scribe_Collections.Look(ref targets, "targets", LookMode.Reference);
            Scribe_Collections.Look(ref cargo, "cargo", LookMode.Reference);
            Scribe_Collections.Look(ref grabbed, "grabbed", LookMode.Value);
            Scribe_Values.Look(ref leg, "leg", Leg.Pickup);
            Scribe_References.Look(ref home, "home");
            Scribe_Values.Look(ref west, "west", true);
            Scribe_Values.Look(ref age, "flightAge", 0);
            Scribe_Values.Look(ref stowedCount, "stowedCount", 0);
            Scribe_Values.Look(ref row, "row");
            Scribe_Values.Look(ref picH, "picH", 4.84f);
            Scribe_Values.Look(ref storm, "storm", false);
            Scribe_Values.Look(ref lead, "lead", 0);
            Scribe_Values.Look(ref tail, "tail", 0);
            Scribe_Values.Look(ref kIn, "kIn", 0f);
            Scribe_Values.Look(ref kOut, "kOut", 0f);
            Scribe_Values.Look(ref fromPad, "fromPad", false);
            Scribe_Collections.Look(ref deck, "deck", LookMode.Value);
            Scribe_Values.Look(ref deploy, "deploy", false);
            Scribe_References.Look(ref deployMap, "deployMap");
            Scribe_Collections.Look(ref deploySpots, "deploySpots", LookMode.Value);
            Scribe_Values.Look(ref deployWest, "deployWest", true);
            Scribe_Values.Look(ref bayX, "bayX", 1.75f);
            Scribe_Values.Look(ref spacing, "spacing", 3.25f);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (inner != null) MaxStacks.SetValue(inner, 999999);          // saves made in flight before the fix
                if (hangars == null) hangars = new List<Building_KnightHangar>();
                if (targets == null) targets = new List<VehiclePawn>();
                if (deck == null) deck = new List<IntVec3>();
                if (deploySpots == null) deploySpots = new List<IntVec3>();
                if (cargo == null) cargo = new List<VehiclePawn>();
                if (grabbed == null) grabbed = new List<Vector3>();
            }
        }
    }

    /// <summary>Knights whose bay was lost while they were in the air (ship gone, hangar destroyed or taken): kept here, crew aboard, until any
    /// player hangar that fits is free - then a Thunderhawk brings them in.</summary>
    public class WorldComponent_ThunderhawkHold : WorldComponent, IThingHolder
    {
        ThingOwner<Thing> held;
        ThingOwner<Thing> Held { get { return held ?? (held = new ThingOwner<Thing>(this, false, LookMode.Deep)); } }
        public WorldComponent_ThunderhawkHold(World world) : base(world) { }
        public IThingHolder ParentHolder { get { return null; } }
        public ThingOwner GetDirectlyHeldThings() { return Held; }
        public void GetChildHolders(List<IThingHolder> outChildren) { ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings()); }

        public void Take(VehiclePawn v)
        {
            if (v == null) return;
            if (!Held.TryAdd(v)) { Log.Error("[LIK] Thunderhawk: could not hold " + v); return; }
            Messages.Message("The craft carrying " + v.LabelShort + " has no hangar bay to go to. It holds in orbit until one is free.", MessageTypeDefOf.NegativeEvent, false);
        }

        public override void WorldComponentTick()
        {
            if (Held.Count == 0 || Find.TickManager.TicksGame % 250 != 37) return;
            VehiclePawn first = Held.OfType<VehiclePawn>().FirstOrDefault();
            if (first == null) return;
            List<VehiclePawn> same = Held.OfType<VehiclePawn>().Where(v => v.def == first.def).Take(Mathf.Max(1, ThunderhawkUtil.Capacity(first, false))).ToList();
            for (int n = same.Count; n >= 1; n--)
            {
                List<Building_KnightHangar> bays = ThunderhawkUtil.FindBays(first, n, false);
                if (bays == null) continue;
                KnightThunderhawk.SpawnDelivery(Held, same.Take(n).ToList(), bays, false, null);
                return;
            }
        }

        public override void ExposeData() { Scribe_Deep.Look(ref held, "held", this); }
    }

    /// <summary>A map is about to go: the Knights in any flight over it are kept.</summary>
    [HarmonyPatch(typeof(Game), nameof(Game.DeinitAndRemoveMap))]
    public static class Patch_RescueThunderhawk
    {
        static void Prefix(Map map)
        {
            ThingDef d = ThunderhawkUtil.Def;
            if (map == null || d == null) return;
            foreach (Thing t in map.listerThings.ThingsOfDef(d).ToList()) (t as KnightThunderhawk)?.Rescue();
        }
    }

    public partial class Building_KnightHangar
    {
        /// <summary>A Knight is on its way to dock here.</summary>
        public bool DockOrdered { get { return dockingKnight != null && dockingKnight.Spawned && !dockingKnight.Destroyed; } }

        /// <summary>A Thunderhawk lowered this (unspawned) Knight into the bay: docked as usual. False = the bay is taken.</summary>
        public bool ReceiveKnight(VehiclePawn v)
        {
            if (v == null || !Spawned || StowedKnight != null || Launching) return false;
            if (KnightSpotBlocked(v.VehicleDef) == null)
            {
                GenSpawn.Spawn(v, KnightCell(v.VehicleDef), Map, KnightFacing, WipeMode.VanishOrMoveAside);
                v.GetComp<CompKnightHead>()?.Apply();
                DockKnight(v);                                   // lets the pilot out (or keeps them aboard) as set on this hangar
                return true;
            }
            NeutralGuns(v, Geo.Rot8);                             // something stands where it would be set down: clamped in directly, crew aboard
            if (!Stowed.TryAdd(v)) return false;
            DefDatabase<SoundDef>.GetNamedSilentFail("LIK_Snd_hangar_clamps_lock")?.PlayOneShot(new TargetInfo(Position, Map));
            Messages.Message(v.LabelShort + " is docked and clamped into the cradle, its crew still aboard.", this, MessageTypeDefOf.TaskCompletion, false);
            return true;
        }
    }
}
