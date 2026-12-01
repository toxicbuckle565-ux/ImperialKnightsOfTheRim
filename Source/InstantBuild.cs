using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// INSTANT BUILD BUTTONS (Steam 2026-11-29, Robert: "lacks debug options like instant assembly, service"; user 2026-11-30: hangar,
    /// manufactorum and landing pad, "have them be required to be turned on in mod options"). Off by default; mod settings > Testing.
    /// Free and at once: no parts, materials or work. All Knights, all hangar facings.
    /// </summary>
    public static class InstantBuild
    {
        public static bool On { get { return LIKMod.I.instantBuild; } }

        public static Command_Action Button(string label, string desc, System.Action action, string blocked = null)
        {
            var c = new Command_Action { defaultLabel = label, defaultDesc = desc + "\n\nTesting tool (mod settings > Imperial Knights).", icon = TexCommand.ForbidOff, action = action };
            if (blocked != null) c.Disable(blocked.CapitalizeFirst() + ".");
            return c;
        }

        // ------------------------------------------------------------ manufactorum
        public static IEnumerable<Gizmo> Manufactorum(Building_Manufactorum m)
        {
            yield return Button("Instant forge", "Finish what is in the forge at once, or else one item of a bill without materials. The bill counts down as usual.", () =>
            {
                if (m.Forging) { m.FinishInstantly(); return; }          // something is inside: finish that
                var menu = new List<FloatMenuOption>();
                List<Bill_Production> now = Bills(m);
                foreach (Bill_Production b in now)
                {
                    Bill_Production bill = b;
                    menu.Add(new FloatMenuOption(bill.LabelCap, () => Forge(m, bill)));
                }
                if (now.Count > 1) menu.Insert(0, new FloatMenuOption("Every bill (one item each)", () => { foreach (Bill_Production b in now) Forge(m, b); }));
                if (menu.Count > 0) Find.WindowStack.Add(new FloatMenu(menu));
            }, !m.Forging && Bills(m).Count == 0 ? "add a bill first" : null);
        }

        static List<Bill_Production> Bills(Building_Manufactorum m)
        {
            return m.billStack.Bills.OfType<Bill_Production>()
                .Where(b => !b.deleted && !b.recipe.products.NullOrEmpty() && b.recipe.AvailableNow && !(b.repeatMode == BillRepeatModeDefOf.RepeatCount && b.repeatCount <= 0)).ToList();
        }

        static void Forge(Building_Manufactorum m, Bill_Production b)
        {
            if (!m.Spawned || b.deleted) return;
            MakeProducts(m, b.recipe, b);
        }

        /// <summary>The recipe's products, at the bench; the bill (if it still exists) counts down.</summary>
        public static void MakeProducts(Building_Manufactorum m, RecipeDef recipe, Bill_Production b)
        {
            foreach (ThingDefCountClass p in recipe.products)
            {
                int left = p.count;
                while (left > 0)
                {
                    Thing t = ThingMaker.MakeThing(p.thingDef, p.thingDef.MadeFromStuff ? GenStuff.DefaultStuffFor(p.thingDef) : null);
                    t.stackCount = Mathf.Min(left, p.thingDef.stackLimit);
                    left -= t.stackCount;
                    GenPlace.TryPlaceThing(t, m.InteractionCell, m.Map, ThingPlaceMode.Near);
                }
            }
            if (b != null && b.repeatMode == BillRepeatModeDefOf.RepeatCount && b.repeatCount > 0) b.repeatCount--;
        }

        // ------------------------------------------------------------ hangar
        public static IEnumerable<Gizmo> Hangar(Building_KnightHangar h)
        {
            HangarOrder o = h.order;
            VehiclePawn k = h.ServicedKnight;
            if (o != null && !o.refit)
                yield return Button("Instant assembly", "Assemble the ordered Knight at once, without parts. Parts already delivered are used up.",
                    () => { if (!h.Complete(null, true)) Messages.Message("The assembly could not be completed.", h, MessageTypeDefOf.RejectInput, false); },
                    k != null ? k.LabelShort + " is in the bay" : h.KnightSpotBlocked(o.cls.vehicle));
            if (o != null && o.refit)
                yield return Button("Instant refit", "Finish the ordered refit at once, without the new pieces. The pieces taken off come back as items.",
                    () => { if (!h.Complete(null, true)) Messages.Message("The refit could not be completed.", h, MessageTypeDefOf.RejectInput, false); },
                    k == null ? "dock the Knight in this bay first" : KnightLoadout.ClassFor(k.VehicleDef) != o.cls ? "a different Knight is in the bay" : null);
            if (k != null)
                yield return Button("Instant service", "Repair, rearm and recharge the shields of the Knight in this bay at once, without steel or fuel.", () => Service(h));
        }

        static void Service(Building_KnightHangar h)
        {
            VehiclePawn v = h.ServicedKnight;
            if (v == null) return;
            if (v.statHandler?.components != null)
                foreach (VehicleComponent c in v.statHandler.components)
                    if (c.HealthPercent < 1f) c.HealComponent(c.MaxHealth - c.Health);
            if (v.CompVehicleTurrets?.Turrets != null)
                foreach (VehicleTurret t in v.CompVehicleTurrets.Turrets)
                {
                    if (t.def.ammunition == null || t.shellCount >= t.def.magazineCapacity) continue;     // energy weapons load nothing
                    if (t.loadedAmmo == null) t.loadedAmmo = t.def.ammunition.AllowedThingDefs.FirstOrDefault();
                    if (t.savedAmmoType == null) t.savedAmmoType = t.loadedAmmo;
                    t.SetMagazineCount(t.def.magazineCapacity);
                }
            CompKnightHead head = v.GetComp<CompKnightHead>();
            if (head != null)                                                       // -1 = full at the next use
            {
                head.shieldCharge = -1f;
                head.ionCharge = -1f; head.ionDownUntil = 0;
                head.torsoCharge = -1f; head.torsoDownUntil = 0;
            }
            Messages.Message(v.LabelShort + " is fully repaired and rearmed.", v.Spawned ? new LookTargets(v) : new LookTargets(h), MessageTypeDefOf.PositiveEvent, false);
        }
    }
}
