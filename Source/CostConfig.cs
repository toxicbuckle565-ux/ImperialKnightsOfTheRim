using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LIK
{
    /// <summary>
    /// In-game choice of what Knight parts, weapons and modules cost to forge (user 2026-11-11: "config for prices and materials in game with tiers
    /// like playing for fun, arcade, challenge, realistic"). Mod settings -> Imperial Knights -> "Forge costs".
    ///
    /// The recipe defs (LIK_Make_*, written by the generator) hold the CHALLENGE costs. A tier multiplies every material and the forging work,
    /// and the easier tiers drop the rare materials altogether:
    ///   For fun    steel and components only, a fraction of the amounts, almost no work
    ///   Arcade     adds plasteel and a few advanced components; no gold; about half
    ///   Challenge  as written: steel, plasteel, components, advanced components, gold on the big ones
    ///   Realistic  everything, and much more of it - a Knight weapon is the work of a whole colony
    /// Applied when the game starts and whenever the setting changes; bills already queued simply ask for the new amounts.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class CostConfig
    {
        public class Tier
        {
            public string label, desc;
            public float steel, plasteel, comp, spacer, gold, other, work;
        }

        public static readonly Tier[] Tiers =
        {
            new Tier { label = "Playing for fun", desc = "Steel and components only, a fraction of the amounts, almost no forging work. For trying everything out.",
                       steel = 0.18f, plasteel = 0f, comp = 0.18f, spacer = 0f, gold = 0f, other = 0.18f, work = 0.15f },
            new Tier { label = "Arcade", desc = "About half price. Steel, plasteel, components and a few advanced components. No gold.",
                       steel = 0.45f, plasteel = 0.4f, comp = 0.5f, spacer = 0.3f, gold = 0f, other = 0.45f, work = 0.5f },
            new Tier { label = "Challenge", desc = "The standard late-game costs: every material, gold on the big weapons.",
                       steel = 1f, plasteel = 1f, comp = 1f, spacer = 1f, gold = 1f, other = 1f, work = 1f },
            new Tier { label = "Realistic", desc = "Far more of everything, above all plasteel, advanced components and gold, and twice the work. A Knight weapon is a colony-wide project.",
                       steel = 1.6f, plasteel = 1.8f, comp = 1.6f, spacer = 2f, gold = 2f, other = 1.6f, work = 2f },
        };
        public const int DefaultTier = 2;

        class Original { public List<KeyValuePair<IngredientCount, float>> ingredients; public float work; }
        static readonly Dictionary<RecipeDef, Original> originals = new Dictionary<RecipeDef, Original>();

        // ---- buildings (user 2026-11-30: every level scales buildings and the Thunderhawk like the forged items; Challenge, the default, = the written costs)
        static readonly string[] buildingDefs = { "LIK_KnightHangar", "LIK_KnightHangarWest", "LIK_KnightHangarEast", "LIK_MechanicumManufactorum", "LIK_LandingPad", "LIK_ThunderhawkCraft", "LIK_StormbirdCraft", "IMP_PlasmaReactor" };
        static readonly Dictionary<ThingDef, List<ThingDefCountClass>> buildingOriginals = new Dictionary<ThingDef, List<ThingDefCountClass>>();
        public static int Version;

        public static List<ThingDefCountClass> BuildingCost(List<ThingDefCountClass> written)
        {
            Tier t = Current;
            float extra = LIKMod.I != null ? Mathf.Clamp(LIKMod.I.costExtra, 0.1f, 5f) : 1f;
            var list = new List<ThingDefCountClass>();
            foreach (ThingDefCountClass c in written)
            {
                float f = Factor(t, c.thingDef);
                if (f <= 0f) continue;
                float v = c.count * f * extra;
                int n = c.count < 20 || c.thingDef.defName.StartsWith("Component") ? Mathf.Max(1, Mathf.RoundToInt(v))      // gravcores, components: singly
                      : v >= 100f ? Mathf.RoundToInt(v / 10f) * 10 : Mathf.Max(5, Mathf.RoundToInt(v / 5f) * 5);
                if (c.thingDef.defName == "Gravcore") n = Mathf.Min(n, c.count);             // rare: never more than written
                list.Add(new ThingDefCountClass(c.thingDef, n));
            }
            return list.Count > 0 ? list : written;
        }

        static void ApplyBuildings()
        {
            foreach (KeyValuePair<ThingDef, List<ThingDefCountClass>> kv in buildingOriginals) kv.Key.costList = BuildingCost(kv.Value);
            Version++;
            CostListCalculator.Reset();
        }

        static CostConfig()
        {
            foreach (string n in buildingDefs)
            {
                ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(n);
                if (d?.costList != null) buildingOriginals[d] = d.costList;
            }
            foreach (RecipeDef r in DefDatabase<RecipeDef>.AllDefsListForReading)
            {
                if (r.defName == null || !r.defName.StartsWith("LIK_Make_") || r.ingredients == null) continue;
                originals[r] = new Original { work = r.workAmount, ingredients = r.ingredients.Select(i => new KeyValuePair<IngredientCount, float>(i, i.GetBaseCount())).ToList() };
            }
            Apply();
        }

        /// <summary>user 2026-12-03 ('the cost slider to cover all added costs in the mod'): a running cost the mod charges in code (repairs,
        /// rearming, promethium for flights, the orbital move) at the chosen level and fine tune - the written amount is the Challenge one.</summary>
        public static int Run(ThingDef material, float amount)
        {
            if (amount <= 0f) return 0;
            float extra = LIKMod.I != null ? Mathf.Clamp(LIKMod.I.costExtra, 0.1f, 5f) : 1f;
            float f = Factor(Current, material) * extra;
            if (f <= 0f) f = 0.1f;                                    // a level that drops this material still costs a little of it
            return Mathf.Max(1, Mathf.CeilToInt(amount * f));
        }
        public static int Steel(float amount) { return Run(ThingDefOf.Steel, amount); }
        public static int Fuel(float amount) { return Run(ThingDefOf.Chemfuel, amount); }

        public static Tier Current
        {
            get { return Tiers[Mathf.Clamp(LIKMod.I != null ? LIKMod.I.costTier : DefaultTier, 0, Tiers.Length - 1)]; }
        }

        static float Factor(Tier t, IngredientCount ic)
        {
            return Factor(t, ic.IsFixedIngredient ? ic.FixedIngredient : null);
        }

        static float Factor(Tier t, ThingDef d)
        {
            string n = d != null ? d.defName : "";
            switch (n)
            {
                case "Steel": return t.steel;
                case "Plasteel": return t.plasteel;
                case "ComponentIndustrial": return t.comp;
                case "ComponentSpacer": return t.spacer;
                case "Gold": return t.gold;
                default: return t.other;
            }
        }

        static float Round(IngredientCount ic, float v)
        {
            ThingDef d = ic.IsFixedIngredient ? ic.FixedIngredient : null;
            if (d != null && d.defName.StartsWith("Component")) return Mathf.Max(1f, Mathf.Round(v));
            return v >= 100f ? Mathf.Max(10f, Mathf.Round(v / 10f) * 10f) : Mathf.Max(5f, Mathf.Round(v / 5f) * 5f);
        }

        public static void Apply()
        {
            ApplyBuildings();
            Tier t = Current;
            float extra = LIKMod.I != null ? Mathf.Clamp(LIKMod.I.costExtra, 0.1f, 5f) : 1f;
            foreach (KeyValuePair<RecipeDef, Original> kv in originals)
            {
                var list = new List<IngredientCount>();
                foreach (KeyValuePair<IngredientCount, float> ing in kv.Value.ingredients)
                {
                    float f = Factor(t, ing.Key);
                    if (f <= 0f) continue;                                   // this tier does not ask for the material at all
                    ing.Key.SetBaseCount(Round(ing.Key, ing.Value * f * extra));
                    list.Add(ing.Key);
                }
                if (list.Count == 0 && kv.Value.ingredients.Count > 0)        // never a free recipe: keep the first material at its minimum
                {
                    IngredientCount first = kv.Value.ingredients[0].Key;
                    first.SetBaseCount(Round(first, 1f));
                    list.Add(first);
                }
                kv.Key.ingredients = list;
                kv.Key.workAmount = Mathf.Max(200f, Mathf.Round(kv.Value.work * t.work * extra / 100f) * 100f);
            }
        }
    }
}
