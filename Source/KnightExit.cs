using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Vehicles;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// LEAVING THE MAP (Steam 2026-12-01: "the knights aren't able to leave the map when I send a caravan to a tox spewer tile"). While enemies (sleeping
    /// ones too) are left on a caravan's map, the only way out is the green border, and the game lets a pawn go when its POSITION is within two cells of
    /// the edge. A Knight's position is its middle, so the bigger Knights can never get there; Vehicle Framework has a footprint check for this but does not
    /// apply it (Patch_NpcPathing.PatchMethods is empty, 1.6 and 1.7). Here: a player's Knight ordered to the border leaves once its footprint reaches it.
    /// </summary>
    [HarmonyPatch(typeof(JobDriver_Goto), "MakeNewToils")]
    public static class Patch_KnightLeavesMap
    {
        // Vehicle Framework keeps vehicles up to three cells clear of the edge (PadForHitbox): the footprint alone does not touch the border
        const int Reach = 3;

        static IEnumerable<Toil> Postfix(IEnumerable<Toil> __result, JobDriver_Goto __instance)
        {
            VehiclePawn v = __instance.pawn as VehiclePawn;
            bool ours = v != null && v.Faction == Faction.OfPlayer && BoardReasons.IsKnight(v);
            bool first = true;
            foreach (Toil t in __result)
            {
                if (ours && first) t.AddPreTickAction(() => TryLeave(v, __instance.job));
                if (ours && !first)
                {
                    System.Action arrived = t.initAction;       // the game's own part must not run once it has left (no map any more)
                    t.initAction = () => { TryLeave(v, __instance.job); if (v.Spawned) arrived?.Invoke(); };
                }
                first = false;
                yield return t;
            }
        }

        static void TryLeave(VehiclePawn v, Job job)
        {
            if (!v.Spawned || job == null || !job.exitMapOnArrival || v.CurJob != job) return;
            Map map = v.Map;
            CellRect r = v.OccupiedRect().ExpandedBy(Reach);
            if (r.minX > 1 && r.minZ > 1 && r.maxX < map.Size.x - 2 && r.maxZ < map.Size.z - 2) return;
            if (!map.exitMapGrid.MapUsesExitGrid || !CaravanExitMapUtility.CanExitMapAndJoinOrCreateCaravanNow(v)) return;
            if (!r.ClipInsideMap(map).Any(c => map.exitMapGrid.IsExitCell(c))) return;
            PathingHelper.ExitMapForVehicle(v, job);
        }
    }
}
