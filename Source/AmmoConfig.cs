using System.Collections.Generic;
using UnityEngine;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// AMMUNITION SLIDER (user 2026-12-03: 'a slider to mod options to have them consume less ammunition / carry more, similar to the cost slider').
    /// Every Knight weapon that loads ammunition (steel or chemfuel) carries x ammoMult rounds per magazine, and each round needs 1/ammoMult of the
    /// ammunition to reload - a full reload costs the same, it just lasts longer. Melee weapons and energy weapons are unchanged.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class AmmoConfig
    {
        class Original { public int cap; public float charge; }
        static readonly Dictionary<VehicleTurretDef, Original> originals = new Dictionary<VehicleTurretDef, Original>();

        static AmmoConfig() { Apply(); }
        public static bool Scaled(VehicleTurretDef d) { return d != null && originals.ContainsKey(d); }

        public static void Apply()
        {
            float m = LIKMod.I != null ? Mathf.Clamp(LIKMod.I.ammoMult, 0.25f, 8f) : 1f;
            foreach (VehicleTurretDef d in DefDatabase<VehicleTurretDef>.AllDefsListForReading)
            {
                if (d == null || d.defName == null || !d.defName.StartsWith("LIK_") || d.ammunition == null) continue;
                if (!originals.TryGetValue(d, out Original o))
                {
                    if (d.magazineCapacity <= 0 || d.magazineCapacity >= 500) continue;      // melee-style 'magazines'
                    originals[d] = o = new Original { cap = d.magazineCapacity, charge = d.chargePerAmmoCount };
                }
                d.magazineCapacity = Mathf.Max(1, Mathf.RoundToInt(o.cap * m));
                d.chargePerAmmoCount = o.charge / m;
            }
        }
    }
}
