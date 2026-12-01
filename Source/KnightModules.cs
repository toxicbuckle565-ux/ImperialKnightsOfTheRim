using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// KNIGHT MODULES (user 2026-11-30: "any other modules we could build for the knight like the life support? ... I'd like all of them since they
    /// help better customize player knights"). Eight forged items (Defs/Assembly/LIK_Modules.xml, Tools/gen_modules.py) for module slots: one on an
    /// Armiger, two on every other class, each kind once. Fitted like life support (hangar order / refit). Life support and the void shield keep
    /// their own places. Saved on CompKnightHead.modules.
    /// </summary>
    public class KnightModuleDef : Def
    {
        public ThingDef item;
        public int order;
    }

    [DefOf]
    public static class KnightModuleDefOf
    {
        public static KnightModuleDef LIK_Fit_Autosimulacra, LIK_Fit_Ocular, LIK_Fit_Horn, LIK_Fit_Banner, LIK_Fit_Cognis, LIK_Fit_Searchlight, LIK_Fit_Adamantium, LIK_Fit_Flare;
        public static ThoughtDef LIK_HornRally;
        public static ThingDef LIK_SearchlightSpot;
        static KnightModuleDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(KnightModuleDefOf)); }
    }

    [StaticConstructorOnStartup]
    public static class KnightModules
    {
        public const float DamageTaken = 0.85f, PlateSpeed = 0.92f;              // adamantium
        public const float FlareTaken = 0.75f, FlareArc = 120f;                  // flare shield
        public const float CognisFaster = 0.2f;
        public const float BannerRange = 25f, BannerBreakFactor = 0.85f;
        const float RallyRange = 40f, FearRange = 30f, FleeChance = 0.15f, FleeMaxPower = 100f;
        public const int RallyCooldown = 60000;
        const float RepairPerHour = 0.01f;

        static KnightModules()
        {
            StatDef s = StatDefOf.MentalBreakThreshold;
            if (s.parts == null) s.parts = new List<StatPart>();
            s.parts.Add(new StatPart_UnderBanner { parentStat = s });
        }

        public static int Slots(KnightClassDef c) { return c == null ? 0 : c.defName.Contains("Armiger") ? 1 : 2; }
        public static List<KnightModuleDef> All { get { return DefDatabase<KnightModuleDef>.AllDefsListForReading.OrderBy(m => m.order).ToList(); } }
        public static List<KnightModuleDef> Of(VehiclePawn v) { return v?.GetComp<CompKnightHead>()?.modules ?? new List<KnightModuleDef>(); }

        public static bool Has(VehiclePawn v, KnightModuleDef m)
        {
            List<KnightModuleDef> l = v?.GetComp<CompKnightHead>()?.modules;
            return l != null && l.Count > 0 && m != null && l.Contains(m);
        }

        public static bool Same(VehiclePawn v, List<KnightModuleDef> want) { return want == null || new HashSet<KnightModuleDef>(Of(v)).SetEquals(want); }

        /// <summary>What a change to these modules needs (and gives back).</summary>
        public static void RefitNeeds(VehiclePawn v, List<KnightModuleDef> want, List<ThingDef> need, List<ThingDef> returned)
        {
            if (want == null) return;
            List<KnightModuleDef> cur = Of(v);
            foreach (KnightModuleDef m in want) if (!cur.Contains(m)) need.Add(m.item);
            if (returned != null) foreach (KnightModuleDef m in cur) if (!want.Contains(m)) returned.Add(m.item);
        }

        public static void Set(VehiclePawn v, List<KnightModuleDef> want)
        {
            CompKnightHead c = v?.GetComp<CompKnightHead>();
            if (c == null || want == null) return;
            c.modules = want.Where(m => m != null).Distinct().Take(Slots(KnightLoadout.ClassFor(v.VehicleDef))).ToList();
        }

        // ------------------------------------------------------------ blessed autosimulacra
        static bool ReactorWorks(VehiclePawn v)
        {
            VehicleComponent r = null;
            foreach (VehicleComponent c in v.statHandler.components)
                if (c?.props?.categories != null && c.props.categories.Contains(VehicleStatDefOf.MoveSpeed) && c.props.priorityStatEfficiency) r = c;      // the reactor
            return r == null || r.HealthPercent > 0.25f;
        }

        /// <summary>Every 250 ticks.</summary>
        public static void SelfRepair(VehiclePawn v)
        {
            if (v.statHandler?.components == null || !ReactorWorks(v)) return;
            float share = RepairPerHour * 250f / 2500f * (v.Drafted ? 0.5f : 1f);
            foreach (VehicleComponent c in v.statHandler.components)
                if (c != null && c.Health > 0f && c.Health < c.MaxHealth) c.HealComponent(c.MaxHealth * share);
        }

        // ------------------------------------------------------------ war-horn array
        public static void Rally(VehiclePawn v)
        {
            if (!Has(v, KnightModuleDefOf.LIK_Fit_Horn) || !v.Spawned || v.Faction == null) return;
            CompKnightHead comp = v.GetComp<CompKnightHead>();
            int now = Find.TickManager.TicksGame;
            if (comp.rallyTick > 0 && now - comp.rallyTick < RallyCooldown) return;
            comp.rallyTick = now;
            int rallied = 0, fled = 0;
            foreach (Pawn p in v.Map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p is VehiclePawn || p.Dead || p.Downed || p.RaceProps == null || !p.RaceProps.Humanlike || p.Faction == null) continue;
                float d = p.Position.DistanceTo(v.Position);
                if (p.HostileTo(v))
                {
                    if (d > FearRange || p.InMentalState || p.kindDef == null || p.kindDef.combatPower > FleeMaxPower || !Rand.Chance(FleeChance)) continue;
                    if (p.mindState?.mentalStateHandler != null && p.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.PanicFlee, null, true)) fled++;
                }
                else if (d <= RallyRange && p.needs?.mood?.thoughts?.memories != null && (p.Faction == v.Faction || !p.Faction.HostileTo(v.Faction)))
                {
                    p.needs.mood.thoughts.memories.TryGainMemory(KnightModuleDefOf.LIK_HornRally);
                    rallied++;
                }
            }
            if (v.Faction == Faction.OfPlayer && rallied + fled > 0)
                Messages.Message("The war horn of " + v.LabelShort + " rallies " + rallied + " of your own" + (fled > 0 ? " and puts " + fled + " enemies to flight." : "."), v, MessageTypeDefOf.PositiveEvent, false);
        }

        public static string HornNote(VehiclePawn v)
        {
            if (!Has(v, KnightModuleDefOf.LIK_Fit_Horn)) return "";
            CompKnightHead c = v.GetComp<CompKnightHead>();
            int left = c.rallyTick <= 0 ? 0 : RallyCooldown - (Find.TickManager.TicksGame - c.rallyTick);
            return "\n\nWar-horn array: " + (left > 0 ? "the next rally is possible in " + left.ToStringTicksToPeriod() + "." : "this time it rallies allies and unnerves enemies (once a day).");
        }

        // ------------------------------------------------------------ house banner
        public static bool UnderBanner(Pawn p)
        {
            if (p == null || !p.Spawned || p.Faction == null || p is VehiclePawn) return false;
            MapComponent_KnightModules m = p.Map.GetComponent<MapComponent_KnightModules>();
            if (m == null || m.banners.Count == 0) return false;
            foreach (VehiclePawn v in m.banners)
                if (v.Spawned && v.Map == p.Map && v.Faction == p.Faction && v.Position.InHorDistOf(p.Position, BannerRange)) return true;
            return false;
        }

        // ------------------------------------------------------------ damage (adamantium, flare shield)
        public static void Intercept(VehiclePawn v, ref DamageInfo dinfo)
        {
            if (dinfo.Def == null || dinfo.Amount <= 0f) return;
            if (Has(v, KnightModuleDefOf.LIK_Fit_Adamantium)) dinfo.SetAmount(dinfo.Amount * DamageTaken);
            if (!Has(v, KnightModuleDefOf.LIK_Fit_Flare) || !v.Spawned || !v.Drafted || !(dinfo.Def.isRanged || dinfo.Def.isExplosive)) return;
            Thing inst = dinfo.Instigator;
            if (inst == v) return;
            float from = inst != null && inst.Spawned && inst.Map == v.Map ? (inst.DrawPos - v.DrawPos).Yto0().AngleFlat() : dinfo.Angle + 180f;
            float rel = Mathf.DeltaAngle(IonShield.FacingAngle(v), from);
            if (Mathf.Abs(rel) > FlareArc / 2f) return;
            dinfo.SetAmount(dinfo.Amount * FlareTaken);
            IonShieldDraw.Hit(v, rel, 1.8f);
        }
    }

    /// <summary>Per map: self repair, the list of banner bearers, the searchlights' lit spots.</summary>
    public class MapComponent_KnightModules : MapComponent
    {
        public readonly List<VehiclePawn> banners = new List<VehiclePawn>();
        public readonly Dictionary<VehiclePawn, Searchlight.Beam> beams = new Dictionary<VehiclePawn, Searchlight.Beam>();       // lit searchlights (Searchlight.cs)
        readonly List<VehiclePawn> fitted = new List<VehiclePawn>();

        public MapComponent_KnightModules(Map map) : base(map) { }

        public override void MapComponentTick()
        {
            int now = Find.TickManager.TicksGame;
            if (now % 60 == 0 || fitted.Count == 0 && now % 30 == 0)
            {
                fitted.Clear();
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                    if (p is VehiclePawn v && KnightModules.Of(v).Count > 0) fitted.Add(v);
                banners.Clear();
                banners.AddRange(fitted.Where(v => KnightModules.Has(v, KnightModuleDefOf.LIK_Fit_Banner)));
            }
            if (now % 250 == 0)
                foreach (VehiclePawn v in fitted)
                    if (v.Spawned && !v.Dead && KnightModules.Has(v, KnightModuleDefOf.LIK_Fit_Autosimulacra)) KnightModules.SelfRepair(v);
            Lights(now);
        }

        void Lights(int now)
        {
            if (beams.Count == 0 && fitted.Count == 0) return;
            if (now % 15 == 0)
            {
                bool dark = map.skyManager.CurSkyGlow < 0.5f;
                foreach (VehiclePawn v in beams.Keys.ToList())                  // the Knight is gone, it is day, or it was switched off
                    if (!Wanted(v, dark)) Off(v);
                foreach (VehiclePawn v in fitted)
                    if (!beams.ContainsKey(v) && Wanted(v, dark)) beams[v] = new Searchlight.Beam { v = v, angle = IonShield.FacingAngle(v) };
            }
            foreach (Searchlight.Beam b in beams.Values)
            {
                if (!b.v.Spawned || b.v.Map != map) continue;
                if (now % 30 == 0) b.Look();
                b.Tick();
                if (now % 6 != 0) continue;
                IntVec3 c = b.Spot.ToIntVec3().ClampInsideMap(map);             // the lit ground follows the beam
                if (b.glow != null && b.glow.Spawned && b.glow.Position == c) continue;
                if (b.glow != null && !b.glow.Destroyed) b.glow.Destroy();
                b.glow = GenSpawn.Spawn(KnightModuleDefOf.LIK_SearchlightSpot, c, map);
            }
        }

        public override void MapComponentUpdate()
        {
            if (beams.Count == 0 || Find.CurrentMap != map) return;
            foreach (Searchlight.Beam b in beams.Values) if (b.v.Spawned && b.v.Map == map) Searchlight.Draw(b);
        }

        bool Wanted(VehiclePawn v, bool dark)
        {
            return dark && v != null && v.Spawned && v.Map == map && !v.Dead && KnightModules.Has(v, KnightModuleDefOf.LIK_Fit_Searchlight) && v.GetComp<CompKnightHead>().lightsOn;
        }

        void Off(VehiclePawn v)
        {
            Searchlight.Beam b;
            if (!beams.TryGetValue(v, out b)) return;
            beams.Remove(v);
            if (b.glow != null && !b.glow.Destroyed) b.glow.Destroy();
        }
    }

    public class ThoughtWorker_UnderBanner : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn p) { return KnightModules.UnderBanner(p); }
    }

    /// <summary>Near the house banner: slower to break.</summary>
    public class StatPart_UnderBanner : StatPart
    {
        public override void TransformValue(StatRequest req, ref float val)
        {
            if (req.HasThing && req.Thing is Pawn p && KnightModules.UnderBanner(p)) val *= KnightModules.BannerBreakFactor;
        }

        public override string ExplanationPart(StatRequest req)
        {
            return req.HasThing && req.Thing is Pawn p && KnightModules.UnderBanner(p) ? "Under a house banner: x" + KnightModules.BannerBreakFactor.ToStringPercent() : null;
        }
    }

    /// <summary>After the ion shield (Priority.First), before the void shield (Normal).</summary>
    [HarmonyPatch(typeof(VehicleStatHandler), nameof(VehicleStatHandler.ApplyDamage))]
    public static class Patch_ModuleDamage
    {
        static readonly AccessTools.FieldRef<VehicleStatHandler, VehiclePawn> vehicleRef = AccessTools.FieldRefAccess<VehicleStatHandler, VehiclePawn>("vehicle");

        [HarmonyPriority(Priority.HigherThanNormal)]
        static void Prefix(VehicleStatHandler __instance, ref DamageInfo __0)
        {
            VehiclePawn v;
            try { v = vehicleRef(__instance); } catch { return; }
            if (v != null) KnightModules.Intercept(v, ref __0);
        }
    }

    [HarmonyPatch(typeof(VehicleStatHandler), nameof(VehicleStatHandler.GetStatValue), new[] { typeof(VehicleStatDef) })]
    public static class Patch_ModuleSpeed
    {
        static readonly AccessTools.FieldRef<VehicleStatHandler, VehiclePawn> vehicleRef = AccessTools.FieldRefAccess<VehicleStatHandler, VehiclePawn>("vehicle");

        static void Postfix(VehicleStatHandler __instance, VehicleStatDef vehicleStatDef, ref float __result)
        {
            if (vehicleStatDef == VehicleStatDefOf.MoveSpeed && KnightModules.Has(vehicleRef(__instance), KnightModuleDefOf.LIK_Fit_Adamantium)) __result *= KnightModules.PlateSpeed;
        }
    }

    /// <summary>Ocular augmetics: weather and smoke count half; far shots are a little surer. (Darkness only matters through a shooter's Ideology offsets.)</summary>
    [HarmonyPatch(typeof(TurretShotReport), nameof(TurretShotReport.HitReportFor))]
    public static class Patch_OcularAccuracy
    {
        static readonly AccessTools.StructFieldRef<TurretShotReport, float> Weather = AccessTools.StructFieldRefAccess<TurretShotReport, float>("factorFromWeather"),
            Gas = AccessTools.StructFieldRefAccess<TurretShotReport, float>("factorFromCoveringGas"), Dark = AccessTools.StructFieldRefAccess<TurretShotReport, float>("offsetFromDarkness"),
            Shooter = AccessTools.StructFieldRefAccess<TurretShotReport, float>("factorFromShooterAndDist"), Dist = AccessTools.StructFieldRefAccess<TurretShotReport, float>("distance");

        [HarmonyPriority(Priority.Low)]           // after Patch_PilotingAccuracy
        static void Postfix(VehiclePawn vehicle, ref TurretShotReport __result)
        {
            if (!KnightModules.Has(vehicle, KnightModuleDefOf.LIK_Fit_Ocular)) return;
            if (Weather(ref __result) < 1f) Weather(ref __result) = Mathf.Lerp(Weather(ref __result), 1f, 0.5f);
            if (Gas(ref __result) < 1f) Gas(ref __result) = Mathf.Lerp(Gas(ref __result), 1f, 0.5f);
            if (Dark(ref __result) < 0f) Dark(ref __result) *= 0.5f;
            if (Dist(ref __result) > 25f && Shooter(ref __result) < 1f) Shooter(ref __result) = Mathf.Lerp(Shooter(ref __result), 1f, 0.15f);
        }
    }

    /// <summary>Cognis targeter: shorter aiming ...</summary>
    [HarmonyPatch(typeof(VehicleTurret), nameof(VehicleTurret.ResetPrefireTimer))]
    public static class Patch_CognisAim
    {
        static readonly System.Reflection.MethodInfo setter = AccessTools.PropertySetter(typeof(VehicleTurret), "PrefireTickCount");

        static void Postfix(VehicleTurret __instance)
        {
            if (setter == null || __instance.PrefireTickCount <= 1 || !KnightModules.Has(__instance.vehicle, KnightModuleDefOf.LIK_Fit_Cognis)) return;
            setter.Invoke(__instance, new object[] { Mathf.Max(1, Mathf.RoundToInt(__instance.PrefireTickCount * (1f - KnightModules.CognisFaster))) });
        }
    }

    /// <summary>... and faster turning.</summary>
    [HarmonyPatch(typeof(VehicleTurret), "TurretRotationTick")]
    public static class Patch_CognisTurn
    {
        static void Prefix(VehicleTurret __instance, out float __state) { __state = __instance.TurretRotation; }

        static void Postfix(VehicleTurret __instance, float __state)
        {
            if (__instance.def == null || __instance.attachedTo != null || !KnightModules.Has(__instance.vehicle, KnightModuleDefOf.LIK_Fit_Cognis)) return;
            float moved = Mathf.DeltaAngle(__state, __instance.TurretRotation), left = Mathf.DeltaAngle(__instance.TurretRotation, __instance.TurretRotationTargeted);
            if (Mathf.Abs(moved) < 0.001f || Mathf.Abs(moved) > __instance.def.rotationSpeed + 0.2f || moved * left <= 0f) return;      // not turning, or a snap / the Knight itself turned
            float extra = moved * KnightModules.CognisFaster;
            if (Mathf.Abs(extra) < Mathf.Abs(left)) __instance.TurretRotation = __instance.TurretRotation + extra;
        }
    }

    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.GetGizmos))]
    public static class Patch_SearchlightGizmo
    {
        static Texture2D icon;

        static void Postfix(VehiclePawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (__instance.Faction != Faction.OfPlayer || !KnightModules.Has(__instance, KnightModuleDefOf.LIK_Fit_Searchlight)) return;
            CompKnightHead c = __instance.GetComp<CompKnightHead>();
            if (icon == null) icon = KnightModuleDefOf.LIK_Fit_Searchlight.item.uiIcon;
            __result = __result.Concat(new Gizmo[]
            {
                new Command_Toggle
                {
                    defaultLabel = "Searchlight",
                    defaultDesc = "Light up the ground " + Searchlight.Reach.ToString("F0") + " cells ahead of the Knight when it is dark. In a fight it sweeps over the enemies. Everyone shooting at someone caught in the light hits " + Searchlight.AimBonus.ToStringPercent() + " more often - the enemy too.",
                    icon = icon,
                    isActive = () => c.lightsOn,
                    toggleAction = () => c.lightsOn = !c.lightsOn
                }
            });
        }
    }

    // ------------------------------------------------------------ the hangar window
    public partial class Window_ConfigureKnight
    {
        readonly KnightModuleDef[] modSel = new KnightModuleDef[2];

        List<KnightModuleDef> Mods
        {
            get { return classes.Count == 0 ? new List<KnightModuleDef>() : modSel.Take(KnightModules.Slots(classes[classIdx])).Where(m => m != null).Distinct().ToList(); }
        }

        void LoadMods(List<KnightModuleDef> from)
        {
            for (int i = 0; i < modSel.Length; i++) modSel[i] = from != null && i < from.Count ? from[i] : null;
        }

        /// <summary>One module slot on the cogitator (click: choose).</summary>
        void ModuleSlot(Rect r, int i, int slots)
        {
            KnightModuleDef m = modSel[i];
            bool over = Mouse.IsOver(r);
            CogUI.Fill(r, m != null ? CogUI.PANEL_SEL : CogUI.PANEL);
            CogUI.Border(r, over ? CogUI.G4 : m != null ? CogUI.G2 : CogUI.G1, 1f);
            if (m != null) GUI.DrawTexture(new Rect(r.x + 2f, r.y + 1f, r.height - 2f, r.height - 2f), m.item.uiIcon, ScaleMode.ScaleToFit);
            CogUI.Label(new Rect(r.x + 28f, r.y, r.width - 30f, r.height), m != null ? m.label.ToUpperInvariant() : slots > 1 ? "MODULE SLOT " + (i + 1) : "MODULE SLOT", m != null ? CogUI.G4 : CogUI.G2, 13, false, TextAnchor.MiddleLeft, false, true);
            TooltipHandler.TipRegion(r, m != null ? m.LabelCap + " (" + Stock(m.item) + " in stock)\n\n" + m.description + "\n\nClick to change." : "Empty module slot. Click to choose a module forged at the manufactorum.");
            if (Widgets.ButtonInvisible(r)) OpenModuleMenu(i);
        }

        void OpenModuleMenu(int i)
        {
            var menu = new List<FloatMenuOption> { new FloatMenuOption("None", () => modSel[i] = null) };
            foreach (KnightModuleDef d in KnightModules.All)
            {
                KnightModuleDef m = d;
                if (modSel.Contains(m)) continue;                              // each kind once
                menu.Add(new FloatMenuOption(devFree ? m.LabelCap.ToString() : m.LabelCap + "  (" + Stock(m.item) + " in stock)", () => modSel[i] = m, m.item.uiIcon, Color.white)
                { tooltip = m.description });
            }
            Find.WindowStack.Add(new FloatMenu(menu));
        }
    }
}
