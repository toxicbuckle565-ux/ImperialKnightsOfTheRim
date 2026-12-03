using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// KNIGHT WEAPON RELICS (user 2026-12-03 'build the knight relic system'; Ideology). Every Knight weapon item can be an ideoligion relic
    /// (relicChance + CompStyleable in LIK_KnightItems.xml; found through the relic hunt like any relic). A relic weapon fitted in the hangar is
    /// not used up: it is kept aboard the Knight (CompKnightHead.Relics - still in the colony's possession), and refitting another weapon in
    /// its place gives the very same relic back. The Knight fights with it at +10 % damage. If the Knight is destroyed, the relic is lost with it.
    /// </summary>
    public static class KnightRelics
    {
        public const float DamageBonus = 1.1f;

        public static bool IsRelic(Thing t) { return ModsConfig.IdeologyActive && t != null && t.StyleSourcePrecept is Precept_Relic; }

        /// <summary>Fitting an item on a Knight: a relic goes aboard, anything else is used up.</summary>
        public static void Consume(Thing t, VehiclePawn v)
        {
            if (t == null) return;
            CompKnightHead c = v?.GetComp<CompKnightHead>();
            if (c != null && IsRelic(t))
            {
                Thing one = t.stackCount > 1 ? t.SplitOff(1) : t;
                if (one.Spawned) one.DeSpawn();
                else one.holdingOwner?.Remove(one);
                if (c.Relics.TryAdd(one))
                {
                    Messages.Message(v.LabelShortCap + " now bears the relic " + one.LabelShort + ".", v.Spawned ? new LookTargets(v) : LookTargets.Invalid, MessageTypeDefOf.PositiveEvent, false);
                    return;
                }
                Log.Warning("[LIK] relic " + one + " could not go aboard " + v + " - placed back");
                if (v.MapHeld != null) GenPlace.TryPlaceThing(one, v.PositionHeld, v.MapHeld, ThingPlaceMode.Near);
                return;
            }
            t.SplitOff(1).Destroy();
        }

        /// <summary>A piece taken off a Knight: the relic of that kind if it bore one, else a new item.</summary>
        public static Thing TakeOff(ThingDef d, VehiclePawn v)
        {
            CompKnightHead c = v?.GetComp<CompKnightHead>();
            Thing r = c?.Relics.FirstOrDefault(x => x.def == d);
            if (r != null) { c.Relics.Remove(r); return r; }
            return ThingMaker.MakeThing(d);
        }

        /// <summary>Stock to take for a refit: a relic of that kind first.</summary>
        public static IEnumerable<Thing> Prefer(IEnumerable<Thing> things) { return things.OrderByDescending(IsRelic); }

        /// <summary>The projectile was fired by a weapon of this Knight that is a relic it bears.</summary>
        public static bool FiredByRelic(Thing launcher, ThingDef projectile)
        {
            VehiclePawn v = launcher as VehiclePawn;
            CompKnightHead c = v?.GetComp<CompKnightHead>();
            if (c == null || !c.HasRelics || projectile == null || v.CompVehicleTurrets == null) return false;
            KnightClassDef cls = KnightLoadout.ClassFor(v.VehicleDef);
            if (cls == null) return false;
            foreach (VehicleTurret t in v.CompVehicleTurrets.Turrets)
            {
                if (t.def?.projectile != projectile) continue;
                foreach (KnightMount m in cls.mounts)
                    foreach (WeaponOption o in m.options)
                        if (o.turretKey == t.key && o.weapon != null && c.Relics.Any(r => r.def == o.weapon)) return true;
            }
            return false;
        }
    }

    /// <summary>The Knight is destroyed: the relics it bore are lost with it.</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.Kill), new[] { typeof(DamageInfo?), typeof(DestroyMode), typeof(bool) })]
    public static class Patch_KnightRelicsLost
    {
        static void Postfix(VehiclePawn __instance)
        {
            CompKnightHead c = __instance?.GetComp<CompKnightHead>();
            if (c == null || !c.HasRelics || !__instance.Dead) return;
            var lost = c.Relics.ToList();
            if (__instance.Faction == Faction.OfPlayer && lost.Count > 0)
                Find.LetterStack.ReceiveLetter("Relic lost", "The relic " + string.Join(", ", lost.Select(r => r.LabelShort)) + " was lost with " + __instance.LabelShort + ".", LetterDefOf.NegativeEvent);
            c.Relics.ClearAndDestroyContents();
        }
    }
}
