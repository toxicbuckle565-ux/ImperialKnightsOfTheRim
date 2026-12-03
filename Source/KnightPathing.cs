using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using SmashTools;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// KNIGHT PATHING (user 2026-12-01: "bad pathing with this armiger going around an entire town", zigzags round single cacti and stones).
    /// Vehicle Framework 1.7 weighs every ground / object cost ten times as heavy as the distance, averaged over the footprint - and lower on the
    /// diagonals - so a Knight on sand zigzagged and made long detours round plants and rubble it simply steps over. For every Knight class:
    /// loose objects, filth, corpses and plants cost nothing, ordinary ground (sand, soil, gravel, ice) costs nothing, water and mud a third.
    /// Low cover (sandbags, barricades: user 2026-12-01) is walked over, but slowly (Patch_KnightOverCover) and only if the way round is longer.
    /// Walls, doors, fences, other buildings and anything with its own cost (our hangars) are left as they are.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class KnightPathing
    {
        // never exists on a map: only keeps other mods' vehicles of the same size from sharing 'where can it go' with the Knights (VF MapGridOwners)
        static readonly ThingDef marker = new ThingDef { defName = "LIK_PathMarker", thingClass = typeof(Thing) };

        static KnightPathing()
        {
            int n = 0;
            foreach (VehicleDef v in DefDatabase<VehicleDef>.AllDefsListForReading)
            {
                if (KnightLoadout.ClassFor(v) == null || v.properties == null) continue;
                try
                {
                    foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading)
                    {
                        if (d.pathCost <= 0 || d.passability == Traversability.Impassable || d.IsFence) continue;
                        if (d.category != ThingCategory.Item && d.category != ThingCategory.Plant && d.category != ThingCategory.Filth) continue;
                        if (!v.properties.customThingCosts.ContainsKey(d)) v.properties.customThingCosts[d] = 0;
                    }
                    foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading)
                        if (IsCover(d) && !v.properties.customThingCosts.ContainsKey(d)) v.properties.customThingCosts[d] = v.defName == "LIK_Armiger" ? CoverCost : 0;
                    foreach (TerrainDef t in DefDatabase<TerrainDef>.AllDefsListForReading)
                    {
                        if (t.pathCost <= 0 || t.passability == Traversability.Impassable || v.properties.customTerrainCosts.ContainsKey(t)) continue;
                        v.properties.customTerrainCosts[t] = t.pathCost <= 12 ? 0 : t.pathCost / 3;
                    }
                    v.properties.customThingCosts[marker] = 10000;
                    n++;
                }
                catch (Exception e) { Log.Warning("[LIK] path costs of " + v.defName + ": " + e.Message); }
            }
            Log.Message("[LIK] Knight path costs set for " + n + " classes" + (NewPather ? "" : " (older Vehicle Framework: long walks go in legs)"));
        }

        const int CoverCost = 3;
        public const float CoverSlow = 2f;                          // steps over cover take twice as long
        static readonly Dictionary<ThingDef, bool> cover = new Dictionary<ThingDef, bool>();
        /// <summary>One-cell low cover that pawns climb over: sandbags, barricades and the like (no doors, turrets, furniture). Barricades and ancient fences count as 'fences' in the game's
        /// files, which Vehicle Framework takes for solid (user 2026-12-01: neither walked through nor ordered through) - real livestock fences are lower.</summary>
        public static bool IsCover(ThingDef d)
        {
            if (d == null) return false;
            bool b;
            lock (cover)
            {
                if (cover.TryGetValue(d, out b)) return b;
                b = d.category == ThingCategory.Building && d.passability == Traversability.PassThroughOnly && d.size.x == 1 && d.size.z == 1 && d.fillPercent >= 0.4f && d.pathCost >= 20
                    && !d.IsDoor && d.building != null && d.building.turretGunDef == null && !d.building.isSittable && d.surfaceType == SurfaceType.None
                    && !d.hasInteractionCell && d.holdsRoof == false;
                cover[d] = b;
            }
            return b;
        }

        public static bool OverCover(VehiclePawn v, IntVec3 at)
        {
            Map map = v.Map;
            if (map == null) return false;
            foreach (IntVec3 c in GenAdj.OccupiedRect(at, v.Rotation, v.def.size))
                if (c.InBounds(map)) { Building b = c.GetEdifice(map); if (b != null && IsCover(b.def)) return true; }
            return false;
        }

        // ---- VF 1.7's pathfinder (by reflection: the mod also runs on 1.6, which does not have it)
        static readonly Type Manager = AccessTools.TypeByName("Vehicles.PathFinderManager");
        static readonly Type Settings = AccessTools.TypeByName("Vehicles.PathSettings");
        /// <summary>It searches the whole map: no need to walk in legs.</summary>
        public static bool NewPather { get { return Manager != null && Settings != null; } }
        static readonly PropertyInfo ManagerOf = NewPather ? AccessTools.Property(AccessTools.TypeByName("Vehicles.VehiclePathingSystem"), "PathFinderManager") : null;
        static readonly MethodInfo Find = NewPather ? AccessTools.Method(Manager, "FindPath") : null;
        static readonly MethodInfo For = NewPather ? AccessTools.Method(Settings, "For", new[] { typeof(VehiclePawn) }) : null;
        static bool broken;

        static readonly FieldInfo CurPath = AccessTools.Field(typeof(VehiclePathFollower), "curPath");
        /// <summary>Cells left on the path it is walking now; -1 = not known.</summary>
        public static int PathLeft(VehiclePawn v)
        {
            try
            {
                object path = CurPath?.GetValue(v.vehiclePather);
                if (path == null) return -1;
                PropertyInfo nl = AccessTools.Property(path.GetType(), "NodesLeft") ?? AccessTools.Property(path.GetType(), "NodesLeftCount");
                return nl == null ? -1 : (int)nl.GetValue(path);
            }
            catch { return -1; }
        }

        /// <summary>Steps of the real way there; -1 = no way, 0 = not known.</summary>
        public static int Steps(VehiclePawn v, IntVec3 to)
        {
            if (broken || Find == null || For == null || ManagerOf == null) return 0;
            try
            {
                MapComponent sys = v.Map.components.Find(c => ManagerOf.DeclaringType.IsInstanceOfType(c));
                object man = sys != null ? ManagerOf.GetValue(sys) : null;
                if (man == null) return 0;
                Type node = Find.GetParameters()[0].ParameterType;
                object set = For.Invoke(null, new object[] { v });
                FieldInfo sf = AccessTools.Field(Settings, "search");               // on an enemy's map this means 'through the walls'; the real walk does not
                if (sf != null) sf.SetValue(set, Enum.ToObject(sf.FieldType, 0));
                object path = Find.Invoke(man, new[] { Activator.CreateInstance(node, v.Position.x, v.Position.z), Activator.CreateInstance(node, to.x, to.z), set });
                if (path == null || !(bool)AccessTools.Property(path.GetType(), "IsValid").GetValue(path)) return -1;
                return (int)AccessTools.Property(path.GetType(), "NodesLeft").GetValue(path);
            }
            catch (Exception e) { broken = true; Log.Warning("[LIK] path length check off: " + (e.InnerException ?? e).Message); return 0; }
        }
    }

    /// <summary>Striding over sandbags and barricades: half speed.</summary>
    [HarmonyPatch]
    public static class Patch_KnightOverCover
    {
        static MethodBase TargetMethod() { return AccessTools.Method(typeof(VehiclePathFollower), "CostToMoveIntoCell", new[] { typeof(IntVec3), typeof(IntVec3) }); }
        static bool Prepare() { return TargetMethod() != null; }
        static void Postfix(VehiclePawn ___vehicle, IntVec3 to, ref float __result) { Slow(___vehicle, to, ref __result); }
        public static void Slow(VehiclePawn v, IntVec3 to, ref float __result)
        {
            if (v?.VehicleDef == null || v.VehicleDef.defName != "LIK_Armiger") return;      // user 2026-12-01: the bigger Knights step over it at full speed
            if (KnightPathing.OverCover(v, to)) __result *= KnightPathing.CoverSlow;
        }
    }

    /// <summary>The same on RimWorld 1.6's Vehicle Framework (a static method there).</summary>
    [HarmonyPatch]
    public static class Patch_KnightOverCover16
    {
        static MethodBase TargetMethod() { return AccessTools.Method(typeof(VehiclePathFollower), "CostToMoveIntoCell", new[] { typeof(VehiclePawn), typeof(IntVec3), typeof(IntVec3) }); }
        static bool Prepare() { return AccessTools.Method(typeof(VehiclePathFollower), "CostToMoveIntoCell", new[] { typeof(IntVec3), typeof(IntVec3) }) == null && TargetMethod() != null; }
        static void Postfix(VehiclePawn vehicle, IntVec3 to, ref float __result) { Patch_KnightOverCover.Slow(vehicle, to, ref __result); }
    }

    /// <summary>
    /// Vehicle Framework walks a Knight diagonally through gaps that its region map (whole footprint, straight) calls shut. One that stops in such a
    /// place is "nowhere": every order from there was refused, the player's too ("the knight stops everything and never moves", recording 2026-12-01: one
    /// stood in a wall gap for good, the log full of 'queue null region'). Reachability is then asked from the nearest proper place instead.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_KnightNowhere
    {
        static FieldInfo defF, mapF;
        static MethodBase TargetMethod() { return AccessTools.Method(typeof(VehicleReachability), "CanReachVehicle", new[] { typeof(IntVec3), typeof(LocalTargetInfo), typeof(Verse.AI.PathEndMode), typeof(TraverseParms) }); }
        static bool Prepare()
        {
            defF = AccessTools.Field(typeof(VehicleReachability), "createdFor");
            mapF = AccessTools.Field(typeof(VehicleReachability), "map");               // VF for 1.7; 1.6 keeps it elsewhere
            return defF != null && mapF != null && TargetMethod() != null;
        }

        static void Prefix(object __instance, ref IntVec3 start)
        {
            VehicleDef d = defF.GetValue(__instance) as VehicleDef;
            if (d == null || !d.defName.StartsWith("LIK_")) return;
            Map map = mapF.GetValue(__instance) as Map;
            if (map == null || !start.InBounds(map) || Room(start, map, d)) return;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(start, 4.9f, false))
                if (c.InBounds(map) && Room(c, map, d)) { start = c; return; }
        }

        static bool Room(IntVec3 c, Map map, VehicleDef d) { return VehicleRegionAndRoomQuery.RoomAtFast(c, map, d, RegionType.Set_Passable) != null; }
    }
}
