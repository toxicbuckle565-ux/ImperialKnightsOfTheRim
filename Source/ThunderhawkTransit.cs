using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// TRAVEL TIME (user 2026-12-03: "there should be a time before getting to target area and returning to base for the shuttles").
    /// Between two maps a Thunderhawk / Stormbird is in the air for a while, longer the further apart they are on the world:
    /// 10 s to get going + 1 s a world tile (at normal speed), at most 2 minutes; to or from orbit counts the ground below plus a climb.
    /// Same map: no extra time (the old short flight). Used by air support (out and home), Armiger deploy (to the battle and home), and
    /// Knight recovery (out to the Knights and back to the bays). Knights carried meanwhile are held here, crew aboard, saved with the world.
    /// </summary>
    public static class FlightTime
    {
        public const int Base = 600, PerTile = 60, Max = 7200, Climb = 8;

        public static int Between(Map from, Map to)
        {
            if (from == null || to == null || from == to) return 0;
            try
            {
                PlanetTile a = from.Tile, b = to.Tile;
                if (!a.Valid || !b.Valid) return Base;
                float tiles = 0f;
                bool orbitA = OrbitalDropUtil.InOrbit(from), orbitB = OrbitalDropUtil.InOrbit(to);
                if (orbitA) { a = OrbitalDropUtil.Below(a); tiles += Climb; }
                if (orbitB) { b = OrbitalDropUtil.Below(b); tiles += Climb; }
                if (a.Valid && b.Valid && a != b) tiles += Find.WorldGrid.ApproxDistanceInTiles(a, b);
                return Mathf.Min(Max, Base + Mathf.RoundToInt(PerTile * tiles));
            }
            catch (System.Exception e)
            {
                Log.Warning("[LIK] flight time: " + e.Message);
                return Base;
            }
        }

        public static string Say(int ticks) { int s = Mathf.CeilToInt(ticks / 60f); return s >= 60 ? s / 60 + ":" + (s % 60).ToString("00") + " min" : s + " s"; }
    }

    /// <summary>A craft between maps: going home to its pad, or carrying Knights to a battle or to their bays.</summary>
    public class ThunderhawkTrip : IExposable
    {
        public enum Kind { Home, Deploy, Deliver }
        public Kind kind;
        public int due;
        public Building_LandingPad pad;
        public bool rearm, storm;
        public List<VehiclePawn> knights = new List<VehiclePawn>();
        public Map map;                                                      // deploy: the battle map
        public List<IntVec3> spots = new List<IntVec3>();                     // deploy: where they are set down / deliver: deck spots
        public bool west;
        public List<Building_KnightHangar> bays = new List<Building_KnightHangar>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref due, "due");
            Scribe_References.Look(ref pad, "pad");
            Scribe_Values.Look(ref rearm, "rearm");
            Scribe_Values.Look(ref storm, "storm");
            Scribe_Collections.Look(ref knights, "knights", LookMode.Reference);
            Scribe_References.Look(ref map, "map");
            Scribe_Collections.Look(ref spots, "spots", LookMode.Value);
            Scribe_Values.Look(ref west, "west");
            Scribe_Collections.Look(ref bays, "bays", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (knights == null) knights = new List<VehiclePawn>();
                knights.RemoveAll(v => v == null);
                if (spots == null) spots = new List<IntVec3>();
                if (bays == null) bays = new List<Building_KnightHangar>();
                bays.RemoveAll(b => b == null);
            }
        }
    }

    public class WorldComponent_ThunderhawkTransit : WorldComponent, IThingHolder
    {
        ThingOwner<Thing> aboard;
        List<ThunderhawkTrip> trips = new List<ThunderhawkTrip>();
        ThingOwner<Thing> Aboard { get { return aboard ?? (aboard = new ThingOwner<Thing>(this, false, LookMode.Deep)); } }
        public WorldComponent_ThunderhawkTransit(World world) : base(world) { }
        public IThingHolder ParentHolder { get { return null; } }
        public ThingOwner GetDirectlyHeldThings() { return Aboard; }
        public void GetChildHolders(List<IThingHolder> outChildren) { ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings()); }

        public static WorldComponent_ThunderhawkTransit Get { get { return Find.World?.GetComponent<WorldComponent_ThunderhawkTransit>(); } }

        /// <summary>BUG 2026-12-03 (user: deployed 4 Armigers with the Stormbird, after the 30 s flight it was back on its pad and a Thunderhawk brought
        /// 3 back): a freshly made battle map has none of the player's people on it while the craft is on its way, so the game deleted it and the
        /// landing failed. A map a craft is flying to (or whose pad / bays it is flying home to) is kept, and its base is not 'defeated' meanwhile.</summary>
        public static bool Keeps(Map m)
        {
            var t = Get;
            if (t == null || m == null) return false;
            foreach (ThunderhawkTrip x in t.trips)
            {
                if (x.map == m) return true;
                if (x.pad != null && x.pad.Spawned && x.pad.Map == m) return true;
                if (x.bays.Any(h => h != null && h.Spawned && h.Map == m)) return true;
            }
            return false;
        }

        /// <summary>Its pad's craft is still in the air between maps.</summary>
        public static bool InAir(Building_LandingPad pad) { var t = Get; return t != null && pad != null && t.trips.Any(x => x.pad == pad); }
        public static int BackIn(Building_LandingPad pad)
        {
            var t = Get; if (t == null || pad == null) return 0;
            var mine = t.trips.Where(x => x.pad == pad).ToList();
            return mine.Count == 0 ? 0 : Mathf.Max(0, mine.Max(x => x.due) - Find.TickManager.TicksGame);
        }

        /// <summary>The empty craft flies home; it lands (and starts rearming, if asked) when it gets there.</summary>
        public static void Home(Building_LandingPad pad, Map from, bool rearm)
        {
            if (pad == null || pad.Destroyed) return;
            int ticks = pad.Spawned ? FlightTime.Between(from, pad.Map) : 0;
            var t = Get;
            if (ticks <= 0 || t == null) { Land(pad, rearm); return; }
            t.trips.Add(new ThunderhawkTrip { kind = ThunderhawkTrip.Kind.Home, pad = pad, rearm = rearm, due = Find.TickManager.TicksGame + ticks });
        }

        static void Land(Building_LandingPad pad, bool rearm)
        {
            if (pad == null || pad.Destroyed || !pad.Spawned) return;
            if (rearm) pad.BeginRearm();
            KnightThunderhawk.SpawnReturn(pad);
        }

        /// <summary>Knights in 'from' go aboard for the flight; they come down at the other end when it arrives.</summary>
        public static void Carry(ThunderhawkTrip trip, ThingOwner from, int ticks)
        {
            var t = Get;
            trip.due = Find.TickManager.TicksGame + ticks;
            foreach (VehiclePawn v in trip.knights.ToList())
                if (!from.TryTransferToContainer(v, t.Aboard)) { trip.knights.Remove(v); Log.Warning("[LIK] transit: could not take " + v + " aboard"); }
            t.trips.Add(trip);
        }

        public override void WorldComponentTick()
        {
            if (trips.Count == 0) return;
            int now = Find.TickManager.TicksGame;
            for (int i = trips.Count - 1; i >= 0; i--)
            {
                ThunderhawkTrip x = trips[i];
                if (now < x.due) continue;
                trips.RemoveAt(i);
                try { Arrive(x); }
                catch (System.Exception e) { Log.Error("[LIK] transit arrival: " + e); foreach (VehiclePawn v in x.knights) if (Aboard.Contains(v)) Hold(v); }
            }
        }

        static void Hold(VehiclePawn v)
        {
            var h = Find.World.GetComponent<WorldComponent_ThunderhawkHold>();
            if (Get.Aboard.Contains(v)) Get.Aboard.Remove(v);
            h.Take(v);
        }

        void Arrive(ThunderhawkTrip x)
        {
            if (x.kind == ThunderhawkTrip.Kind.Home) { Land(x.pad, x.rearm); return; }
            List<VehiclePawn> ks = x.knights.Where(v => v != null && Aboard.Contains(v)).ToList();
            if (ks.Count == 0) { Home(x.pad, null, false); return; }
            bool done = x.kind == ThunderhawkTrip.Kind.Deploy
                ? KnightThunderhawk.SpawnDeployFrom(Aboard, ks, x.map, x.spots, x.west, x.pad, x.storm)
                : KnightThunderhawk.SpawnDeliveryFrom(Aboard, ks, x.bays, x.pad, x.spots);
            if (!done && x.kind == ThunderhawkTrip.Kind.Deploy && x.pad != null && x.pad.Spawned)
            {
                // the battlefield is gone: back to the ship's bays - as many as have a free bay; the rest hold in orbit until one is free
                List<Building_KnightHangar> bays = ThunderhawkUtil.SomeBays(ks[0], ks.Count, x.pad.Map);
                if (bays.Count > 0 && KnightThunderhawk.SpawnDeliveryFrom(Aboard, ks.Take(bays.Count).ToList(), bays, x.pad, null))
                {
                    ks = ks.Skip(bays.Count).ToList();
                    done = ks.Count == 0;
                }
                if (ks.Count > 0) Messages.Message("The battlefield is gone; " + ks.Count + " Armiger" + (ks.Count == 1 ? "" : "s") + " without a free bay hold in orbit.", MessageTypeDefOf.NegativeEvent, false);
            }
            if (!done) foreach (VehiclePawn v in ks) Hold(v);
        }

        public override void ExposeData()
        {
            Scribe_Deep.Look(ref aboard, "aboard", this);
            Scribe_Collections.Look(ref trips, "trips", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && trips == null) trips = new List<ThunderhawkTrip>();
        }
    }
}
