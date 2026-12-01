using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LIK
{
    /// <summary>
    /// BUG 2026-11-29 (user: "got an error when moving the ship above a target": "Accessing player start spot before setting it", then
    /// GravshipLandingMarker spawned at (-1000,-1000,-1000)). Vanilla sizes an empty space map from Gravship.Bounds.maxX / maxZ rounded up to 100,
    /// but those are measured from the grav engine: a ship reaching further left / down, or whose thruster exhaust zones stick out, does not fit on
    /// a 100x100 map, so no start spot is found. Hangars and the landing pad make big ships normal here. Now the space map is made big enough for
    /// the whole ship, and if the game's random search still finds no spot, the ship is put in the middle of the map.
    /// </summary>
    [HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.ArriveNewMap))]
    public static class Patch_GravshipArriving
    {
        public static Gravship arriving;
        static void Prefix(Gravship gravship) { arriving = gravship; }
        static void Finalizer() { arriving = null; }
    }

    [HarmonyPatch(typeof(GetOrGenerateMapUtility), nameof(GetOrGenerateMapUtility.GetOrGenerateMap),
        new[] { typeof(PlanetTile), typeof(IntVec3), typeof(WorldObjectDef), typeof(IEnumerable<GenStepWithParams>), typeof(bool) })]
    public static class Patch_GravshipSpaceMapSize
    {
        const int Margin = 50;       // room round the ship (thruster exhaust zones, drifting things, the camera)

        static void Prefix(ref IntVec3 size, WorldObjectDef suggestedMapParentDef)
        {
            Gravship g = Patch_GravshipArriving.arriving;
            if (g == null || suggestedMapParentDef == null || !suggestedMapParentDef.canResizeToGravship) return;
            try
            {
                int x0 = int.MaxValue, x1 = int.MinValue, z0 = int.MaxValue, z1 = int.MinValue;
                foreach (CellRect r in g.OccupiedRects)
                {
                    x0 = Mathf.Min(x0, r.minX); x1 = Mathf.Max(x1, r.maxX);
                    z0 = Mathf.Min(z0, r.minZ); z1 = Mathf.Max(z1, r.maxZ);
                }
                if (x0 > x1) return;
                int w = Round(x1 - x0 + 1 + 2 * Margin), h = Round(z1 - z0 + 1 + 2 * Margin);
                IntVec3 old = size;
                size = new IntVec3(Mathf.Max(size.x, w), 1, Mathf.Max(size.z, h));
                if (size != old) Log.Message("[LIK] gravship " + (x1 - x0 + 1) + "x" + (z1 - z0 + 1) + " arriving in space: map made " + size.x + "x" + size.z + " (vanilla: " + old.x + "x" + old.z + ")");
            }
            catch (System.Exception e) { Log.Warning("[LIK] gravship arrival map size: " + e.Message); }
        }

        static int Round(int v) { return Mathf.CeilToInt(v / 25f) * 25; }
    }

    [HarmonyPatch(typeof(GenStep_ReserveGravshipArea), nameof(GenStep_ReserveGravshipArea.SetStartSpot))]
    public static class Patch_GravshipStartSpot
    {
        static void Postfix(Map map, HashSet<IntVec3> cells)
        {
            if (MapGenerator.PlayerStartSpotValid || cells == null || cells.Count == 0) return;
            int x0 = cells.Min(c => c.x), x1 = cells.Max(c => c.x), z0 = cells.Min(c => c.z), z1 = cells.Max(c => c.z);
            var spot = new IntVec3(map.Size.x / 2 - (x0 + x1) / 2, 0, map.Size.z / 2 - (z0 + z1) / 2);
            if (!spot.InBounds(map)) spot = map.Center;
            MapGenerator.PlayerStartSpot = spot;
            Log.Warning("[LIK] the game found no spot for the gravship on a " + map.Size.x + "x" + map.Size.z + " map (it needs " + (x1 - x0 + 1) + "x" + (z1 - z0 + 1) + "); placed in the middle.");
        }
    }
}
