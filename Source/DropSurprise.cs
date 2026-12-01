using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// User 2026-11-29: "all pawns from the base decided to go directly underneath the point where the knight was dropping" / "make them ignore the
    /// knight's drop position till it actually lands". Base defenders hold the centre of their base and SPRINT there when they are further than 12
    /// cells away; on a fresh map that is exactly during the seconds a Knight needs to fall, and the centre is where most drops go. While a player's
    /// drop is being placed or is on its way to a map, defenders who would run to their post stay where they are. Fighting, fleeing and everything
    /// else is untouched, and they act normally again the moment nothing is falling.
    /// </summary>
    public static class DropSurprise
    {
        public static bool Incoming(Map map)
        {
            if (map == null) return false;
            if (OrbitalDropUtil.pendingMap == map) return true;
            ThingDef d = KnightDropDefOf.LIK_KnightDropIncoming;
            if (d == null) return false;
            List<Thing> l = map.listerThings.ThingsOfDef(d);
            for (int i = 0; i < l.Count; i++) if (l[i] is KnightDropFaller f && !f.raidDrop) return true;
            return false;
        }
    }

    [HarmonyPatch(typeof(JobGiver_Wander), "TryGiveJob")]
    public static class Patch_DropSurprise
    {
        static bool Prefix(JobGiver_Wander __instance, Pawn pawn, ref Job __result)
        {
            if (!(__instance is JobGiver_WanderNearDutyLocation) || pawn == null || !pawn.Spawned || pawn.Faction == null || pawn.Faction.IsPlayer) return true;
            if (!pawn.Faction.HostileTo(Faction.OfPlayer) || !DropSurprise.Incoming(pawn.Map)) return true;
            Job j = JobMaker.MakeJob(JobDefOf.Wait_Wander);
            j.expiryInterval = Rand.Range(60, 150);
            __result = j;
            return false;
        }
    }
}
