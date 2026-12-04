using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// MACHINE SPIRIT + STRAIN FEEDBACK (user design 2026-12-02; replaces the old time-based neural strain and pilot ageing).
    /// Lore it follows (see memory knights-pilot-training-lore):
    ///  - every Knight has its own spirit; its Throne keeps the imprint of every noble who sat it (lineage)
    ///  - the Ritual of Becoming is sat in ONE Knight's Throne (Codex IK 8th p7) -> full Accord with that spirit; other riders must win it
    ///    ("negotiate with the dataghosts", Lexicanum 7th)
    ///  - Sacristans keep the spirit content with rites; a neglected or badly hurt spirit sulks and may refuse to wake
    ///  - psychostigmatic feedback: Knight damage is mirrored on the pilot's matching body part, pain for hours to days, bones can break
    ///  - the spirit's aggression presses on the pilot in battle; at the peak it may seize the Throne (Spirit Wrath: charges, ignores orders)
    ///  - nobles are slowly overwhelmed by the ancestors, Bondsmen lose their sense of self, isolated Freeblades go mad: Lost to the Throne,
    ///    PERMANENT (user), only slowed by company / Preceptor / rites
    ///  - a slain pilot's Throne may take control and fight on for a while ("not unheard of", fandom citing Codex IK)
    ///  - the Throne survives a wreck (not a meltdown) as a relic that can go into a new hull
    /// </summary>
    public enum SpiritTemper { Wrathful, Proud, Steadfast, Restless, Ancient }

    public class MachineSpirit : IExposable
    {
        public string name;
        public SpiritTemper temper;
        public List<string> lineage = new List<string>();          // every noble who imprinted on / won the Throne
        public Dictionary<int, float> accord = new Dictionary<int, float>();   // pawn thingIDNumber -> 0..1
        public int imprintedId = -1;
        public string imprintedName;
        public int lastRiteTick = -1;
        public int refuseUntil;            // sullen: refused to wake, try again after this tick
        public int wrathUntil;             // Spirit Wrath active until this tick
        public int ghostUntil;             // the Throne fights on (slain pilot) until this tick
        public string ghostName;           // the pilot it fights on for

        public void ExposeData()
        {
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref temper, "temper", SpiritTemper.Steadfast);
            Scribe_Collections.Look(ref lineage, "lineage", LookMode.Value);
            Scribe_Collections.Look(ref accord, "accord", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref imprintedId, "imprintedId", -1);
            Scribe_Values.Look(ref imprintedName, "imprintedName");
            Scribe_Values.Look(ref lastRiteTick, "lastRiteTick", -1);
            Scribe_Values.Look(ref refuseUntil, "refuseUntil", 0);
            Scribe_Values.Look(ref wrathUntil, "wrathUntil", 0);
            Scribe_Values.Look(ref ghostUntil, "ghostUntil", 0);
            Scribe_Values.Look(ref ghostName, "ghostName");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (lineage == null) lineage = new List<string>();
                if (accord == null) accord = new Dictionary<int, float>();
            }
        }
    }

    [DefOf]
    public static class SpiritDefOf
    {
        public static HediffDef LIK_SpiritPressure;
        public static HediffDef LIK_PhantomAgony;
        public static HediffDef LIK_LostToThrone;
        public static ThoughtDef LIK_AncestorCounsel;
        public static ThoughtDef LIK_WhisperingEngrams;
        public static JobDef LIK_SpiritRites;
        public static ThingDef LIK_ThroneRelic;
        static SpiritDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(SpiritDefOf)); }
    }

    public static class SpiritUtil
    {
        public static bool issuing;            // our own orders / drafting (wrath, ghost) get past the order block
        public static bool expectedDeath;      // catastrophic feedback death: no 'died inside an intact Knight' warning

        static readonly string[] Adj = { "Unyielding", "Iron", "Ashen", "Gilded", "Thunder", "Grim", "Righteous", "Eternal", "Blazing", "Silent", "Crimson", "Vigilant", "Sundered", "Oathbound", "Wrathful", "Ancient" };
        static readonly string[] Noun = { "Oath", "Fury", "Bastion", "Lance", "Warden", "Judgement", "Herald", "Sentinel", "Crown", "Vow", "Tempest", "Aegis", "Reckoning", "Banner", "Hammer", "Requiem" };

        // ------------------------------------------------------------------ the spirit itself
        public static MachineSpirit Of(VehiclePawn v)
        {
            CompKnightHead c = v?.GetComp<CompKnightHead>();
            if (c == null) return null;
            if (c.spirit == null) c.spirit = Generate();
            return c.spirit;
        }

        public static MachineSpirit Generate()
        {
            return new MachineSpirit
            {
                name = Adj.RandomElement() + " " + Noun.RandomElement(),
                temper = (SpiritTemper)Rand.RangeInclusive(0, 4),
                lastRiteTick = Find.TickManager != null ? Find.TickManager.TicksGame : 0
            };
        }

        public static string TemperLabel(SpiritTemper t)
        {
            switch (t)
            {
                case SpiritTemper.Wrathful: return "wrathful";
                case SpiritTemper.Proud: return "proud";
                case SpiritTemper.Restless: return "restless";
                case SpiritTemper.Ancient: return "ancient";
                default: return "steadfast";
            }
        }

        public static string TemperDesc(SpiritTemper t)
        {
            switch (t)
            {
                case SpiritTemper.Wrathful: return "builds pressure fast in battle; aims truer while it rages";
                case SpiritTemper.Proud: return "slow to accept a new rider, steady once it trusts them";
                case SpiritTemper.Restless: return "sulks quickly without the rites; quick to accept a rider";
                case SpiritTemper.Ancient: return "very slow to accept a rider, full of voices; wise counsel once won";
                default: return "low pressure, steady and forgiving";
            }
        }

        static float PressureMult(SpiritTemper t) { return t == SpiritTemper.Wrathful ? 1.5f : t == SpiritTemper.Steadfast ? 0.6f : t == SpiritTemper.Restless ? 1.15f : 1f; }
        static float AccordStart(SpiritTemper t) { return t == SpiritTemper.Proud || t == SpiritTemper.Ancient ? 0.05f : t == SpiritTemper.Restless ? 0.3f : 0.15f; }
        static float AccordGainMult(SpiritTemper t) { return t == SpiritTemper.Proud ? 0.6f : t == SpiritTemper.Ancient ? 0.4f : t == SpiritTemper.Restless ? 1.5f : 1f; }
        public static float NeglectDays(SpiritTemper t) { return t == SpiritTemper.Restless ? 8f : t == SpiritTemper.Ancient ? 20f : 15f; }

        /// <summary>Armiger: Helm Mechanicum, no Throne and no ancestors (lore check 2026-12-03). Independent of the skill setting.</summary>
        public static bool IsHelm(VehiclePawn v) { return v != null && KnightLoadout.ClassFor(v.VehicleDef)?.defName.Contains("Armiger") == true; }

        public static float Accord(MachineSpirit sp, Pawn p, VehiclePawn v)
        {
            if (sp == null || p == null) return 1f;
            float a;
            if (sp.accord.TryGetValue(p.thingIDNumber, out a)) return a;
            if (sp.imprintedId < 0 && sp.lineage.Count == 0) a = 0.5f;          // an unclaimed Throne (new hull, older save): half way
            else a = AccordStart(sp.temper);
            if (IsHelm(v)) a = Mathf.Max(a, 0.3f);                             // a Helm Mechanicum is a lighter link
            return a;
        }

        public static void AddAccord(MachineSpirit sp, Pawn p, VehiclePawn v, float amount)
        {
            if (sp == null || p == null) return;
            float before = Accord(sp, p, v);
            float a = Mathf.Clamp01(before + amount);
            sp.accord[p.thingIDNumber] = a;
            if (before < 0.5f && a >= 0.5f && !sp.lineage.Contains(p.LabelShort))
            {
                sp.lineage.Add(p.LabelShort);
                Messages.Message("The machine spirit " + sp.name + " has accepted " + p.LabelShort + " as its rider.", p, MessageTypeDefOf.PositiveEvent, false);
            }
        }

        public static void Imprint(MachineSpirit sp, Pawn p)
        {
            if (sp == null || p == null) return;
            sp.imprintedId = p.thingIDNumber;
            sp.imprintedName = p.LabelShort;
            sp.accord[p.thingIDNumber] = 1f;
            if (!sp.lineage.Contains(p.LabelShort)) sp.lineage.Add(p.LabelShort);
        }

        public static bool Sullen(MachineSpirit sp, VehiclePawn v)
        {
            if (sp == null || Find.TickManager == null) return false;
            if (sp.lastRiteTick < 0) sp.lastRiteTick = Find.TickManager.TicksGame;
            float days = (Find.TickManager.TicksGame - sp.lastRiteTick) / 60000f;
            return days > NeglectDays(sp.temper) || TollUtil.Integrity(v) < 0.4f;
        }

        public static bool InWrath(VehiclePawn v) { CompKnightHead c = v?.GetComp<CompKnightHead>(); return c?.spirit != null && c.spirit.wrathUntil > Find.TickManager.TicksGame; }
        public static bool Ghost(VehiclePawn v) { CompKnightHead c = v?.GetComp<CompKnightHead>(); return c?.spirit != null && c.spirit.ghostUntil > Find.TickManager.TicksGame; }

        // ------------------------------------------------------------------ Lost to the Throne
        /// <summary>-1 none, 0 echoes, 1 drowning, 2 lost.</summary>
        public static int LostStage(Pawn p)
        {
            Hediff h = p?.health?.hediffSet?.GetFirstHediffOfDef(SpiritDefOf.LIK_LostToThrone);
            if (h == null || h.Severity < 0.3f) return -1;
            return h.Severity < 1f ? 0 : h.Severity < 2f ? 1 : 2;
        }

        public static void AddLost(Pawn p, float amount, VehiclePawn knight)
        {
            if (p?.health == null || amount <= 0f || SpiritDefOf.LIK_LostToThrone == null) return;
            bool helm = IsHelm(knight);
            if (helm) amount *= 0.5f;      // user 2026-12-03: a Bondsman loses their sense of self in the Helm (Codex IK 8th p58-59) - slower, no ancestors
            int before = LostStage(p);
            Hediff h = p.health.GetOrAddHediff(SpiritDefOf.LIK_LostToThrone);
            h.Severity = Mathf.Min(h.def.maxSeverity, h.Severity + amount);
            int after = LostStage(p);
            if (after <= before) return;
            if (helm)
            {
                if (after == 2 && knight != null) GameComponent_MachineSpirit.Instance?.SetLostTo(p, knight);
                if (after == 0)
                    Messages.Message(p.LabelShortCap + " is losing their sense of self in the Helm Mechanicum: the Armiger's spirit lingers in their mind even away from it.", p, MessageTypeDefOf.NegativeEvent, false);
                else
                    Find.LetterStack.ReceiveLetter(after == 1 ? "Losing self in the Helm: " + p.LabelShort : "Lost in the Helm: " + p.LabelShort,
                        after == 1
                            ? p.LabelShortCap + " is losing their sense of self to the Helm Mechanicum, as Bondsmen do. The spirit's wrath takes them more easily now. This cannot be undone - only slowed by company, a Knight Preceptor and the Sacristans' rites."
                            : p.LabelShortCap + " is lost in the Helm" + (knight != null ? " of " + Of(knight)?.name : "") + ". They are whole only in their Armiger: they will pilot no other Knight, the spirit seizes it often, and among people they are cold and erratic. This is permanent.",
                        LetterDefOf.NegativeEvent, p);
                return;
            }
            if (after == 0)
                Messages.Message(p.LabelShortCap + " hears the echoes of the Throne's ancestors even away from the Knight.", p, MessageTypeDefOf.NegativeEvent, false);
            else
            {
                AncestorTrait(p);
                if (after == 2 && knight != null) GameComponent_MachineSpirit.Instance?.SetLostTo(p, knight);
                Find.LetterStack.ReceiveLetter(after == 1 ? "Drowning in the Throne: " + p.LabelShort : "Lost to the Throne: " + p.LabelShort,
                    after == 1
                        ? p.LabelShortCap + " is drowning in the voices of the Throne. The spirit's wrath takes them more easily now, and the ancestors' ways are replacing their own. This cannot be undone - only slowed by company, a Knight Preceptor and the Sacristans' rites."
                        : p.LabelShortCap + " is lost to the Throne" + (knight != null ? " of " + Of(knight)?.name : "") + ". Like the mad Freeblades of legend, they are whole only in their Knight: they will sit no other Throne, the spirit seizes it often, and among people they are cold and erratic. This is permanent.",
                    LetterDefOf.NegativeEvent, p);
            }
        }

        static readonly string[] AncestorTraits = { "Bloodlust", "Abrasive", "Ascetic" };

        /// <summary>The ancestors' ways replace the pilot's own: one fitting trait gained (a random one of theirs given up if they already have three).</summary>
        static void AncestorTrait(Pawn p)
        {
            TraitSet ts = p.story?.traits;
            if (ts == null) return;
            var options = new List<Trait>();
            foreach (string n in AncestorTraits)
            {
                TraitDef d = DefDatabase<TraitDef>.GetNamedSilentFail(n);
                if (d != null && !ts.HasTrait(d)) options.Add(new Trait(d, 0, true));
            }
            TraitDef nerves = DefDatabase<TraitDef>.GetNamedSilentFail("Nerves");
            if (nerves != null && !ts.HasTrait(nerves)) options.Add(new Trait(nerves, 1, true));     // steadfast: the ancestors' resolve
            options.RemoveAll(t => ts.allTraits.Any(o => o.def.conflictingTraits.Contains(t.def) || t.def.conflictingTraits.Contains(o.def)));
            if (options.Count == 0) return;
            Trait gain = options.RandomElement();
            if (ts.allTraits.Count >= 3)
            {
                Trait lose = ts.allTraits.Where(t => t.sourceGene == null && !t.ScenForced).RandomElementWithFallback();
                if (lose != null) ts.RemoveTrait(lose);
            }
            ts.GainTrait(gain);
            Messages.Message(p.LabelShortCap + " is changed by the Throne's ancestors: now " + gain.LabelCap + ".", p, MessageTypeDefOf.NegativeEvent, false);
        }

        /// <summary>What slows Lost to the Throne (it never heals): good spirits, recent rites on their Knight, a Knight Preceptor nearby.</summary>
        public static float LostMitigation(Pawn p, VehiclePawn knight)
        {
            float f = 1f;
            if (p.needs?.mood != null && p.needs.mood.CurLevelPercentage >= 0.6f) f *= 0.75f;
            MachineSpirit sp = knight != null ? Of(knight) : null;
            if (sp != null && Find.TickManager.TicksGame - sp.lastRiteTick < 3 * 60000) f *= 0.75f;
            Map m = knight?.Map ?? p.MapHeld;
            if (m != null && m.mapPawns.FreeColonistsSpawned.Any(o => o != p && PilotTraining.IsPreceptor(o))) f *= 0.75f;
            return f;
        }

        // ------------------------------------------------------------------ effects on the Knight
        /// <summary>Gunnery multiplier from the spirit: low Accord shoots worse, rage and a Throne-lost pilot in their own Knight shoot truer.</summary>
        public static float HitFactor(VehiclePawn v, Pawn pilot)
        {
            MachineSpirit sp = Of(v);
            if (sp == null) return 1f;
            if (pilot == null) return Ghost(v) ? 0.9f : 1f;
            float a = Accord(sp, pilot, v);
            float f = Mathf.Lerp(0.8f, 1f, a);
            int st = LostStage(pilot);
            if (st >= 0 && a >= 0.5f) f += st == 0 ? 0.05f : st == 1 ? 0.08f : 0.12f;
            if (InWrath(v)) f += 0.10f;
            if (sp.temper == SpiritTemper.Wrathful && Pressure(pilot) > 0.6f) f += 0.05f;
            return f;
        }

        public static float SpeedFactor(VehiclePawn v, Pawn pilot)
        {
            MachineSpirit sp = Of(v);
            if (sp == null || pilot == null) return 1f;
            return Mathf.Lerp(0.9f, 1f, Accord(sp, pilot, v));
        }

        public static float Pressure(Pawn p)
        {
            Hediff h = p?.health?.hediffSet?.GetFirstHediffOfDef(SpiritDefOf.LIK_SpiritPressure);
            return h == null ? 0f : h.Severity;
        }

        public static void ChangePressure(Pawn p, float amount)
        {
            if (p?.health == null || SpiritDefOf.LIK_SpiritPressure == null || amount == 0f) return;
            Hediff h = p.health.hediffSet.GetFirstHediffOfDef(SpiritDefOf.LIK_SpiritPressure);
            if (h == null) { if (amount < 0f) return; h = p.health.AddHediff(SpiritDefOf.LIK_SpiritPressure); h.Severity = 0.001f; }
            h.Severity = Mathf.Clamp(h.Severity + amount, 0f, 1f);
            if (h.Severity <= 0.001f) p.health.RemoveHediff(h);
        }

        /// <summary>Chance the pilot holds the spirit back at peak pressure.</summary>
        static float ResistChance(Pawn p)
        {
            float r = 0.4f;
            TraitDef nerves = DefDatabase<TraitDef>.GetNamedSilentFail("Nerves");
            if (nerves != null && p.story?.traits != null && p.story.traits.HasTrait(nerves))
            {
                int d = p.story.traits.DegreeOfTrait(nerves);
                r = d >= 2 ? 0.7f : d == 1 ? 0.55f : d == -1 ? 0.25f : 0.15f;
            }
            int st = LostStage(p);
            r *= st < 0 ? 1f : st == 0 ? 0.85f : st == 1 ? 0.6f : 0.3f;
            return r;
        }

        static readonly Dictionary<int, int> lastResistMsg = new Dictionary<int, int>();

        public static void PeakPressure(VehiclePawn v, Pawn p)
        {
            if (InWrath(v)) return;
            if (Rand.Chance(ResistChance(p)))
            {
                Hediff h = p.health.hediffSet.GetFirstHediffOfDef(SpiritDefOf.LIK_SpiritPressure);
                if (h != null) h.Severity = 0.75f;
                int now = Find.TickManager.TicksGame, last;
                if (!lastResistMsg.TryGetValue(p.thingIDNumber, out last) || now - last > 2500)
                {
                    lastResistMsg[p.thingIDNumber] = now;
                    Messages.Message(p.LabelShortCap + " holds back the fury of " + Of(v)?.name + ".", v, MessageTypeDefOf.NeutralEvent, false);
                }
                return;
            }
            StartWrath(v, p);
        }

        public static void StartWrath(VehiclePawn v, Pawn p)
        {
            MachineSpirit sp = Of(v);
            if (sp == null) return;
            int now = Find.TickManager.TicksGame;
            sp.wrathUntil = now + Mathf.RoundToInt(Rand.Range(1200f, 2400f) * Mathf.Max(0.1f, LIKMod.I.wrathLength));
            Hediff h = p.health.hediffSet.GetFirstHediffOfDef(SpiritDefOf.LIK_SpiritPressure);
            if (h != null) h.Severity = 0.25f;
            AddLost(p, 0.15f * LIKMod.I.driftMult * LostMitigation(p, v), v);
            issuing = true;
            try { if (!v.Drafted && v.ignition != null) v.ignition.Drafted = true; } catch { } finally { issuing = false; }
            Messages.Message("SPIRIT WRATH: the machine spirit " + sp.name + " seizes the Throne from " + p.LabelShort + "! The " + v.LabelShort + " charges the enemy and ignores all orders.", v, MessageTypeDefOf.ThreatSmall, true);
            FleckMaker.ThrowLightningGlow(v.DrawPos, v.Map, 2.5f);
        }

        // ------------------------------------------------------------------ psychostigmatic feedback
        public static void Feedback(VehiclePawn v, VehicleComponent c, float lost, bool destroyed)
        {
            LIKSettings s = LIKMod.I;
            if (s.wrathMult <= 0f || v == null || c == null || lost <= 0f) return;
            var ext = v.def.GetModExtension<DefModExtension_KnightToll>();
            if (ext == null) return;
            float lsS, lsF, lsA;
            TollUtil.LifeSupportFactors(v, out lsS, out lsF, out lsA);
            float frac = lost / Mathf.Max(1f, c.MaxHealth);
            float baseAmt = (frac + (destroyed ? 0.8f : 0f)) * ext.feedbackScale * s.wrathMult * lsF * Mathf.Sqrt(TollUtil.SizeFactor(v));
            string key = c.props?.key ?? "";
            foreach (Pawn p in TollUtil.Pilots(v).ToList())
            {
                if (p.Dead) continue;
                float tS, tF, tA;
                TollUtil.PilotFactors(p, out tS, out tF, out tA);
                float amt = baseAmt * tF;
                BodyPartRecord part = PartFor(p, key);
                if (amt > 0.005f) AddAgony(p, part, amt);
                if (v.Faction == Faction.OfPlayer) ChangePressure(p, frac * 0.4f * s.strainMult);
                if (destroyed && part != null && (part.def.defName == "Leg" || part.def.defName == "Arm") && Rand.Chance(0.12f))
                {
                    HediffDef crack = DefDatabase<HediffDef>.GetNamedSilentFail("Crack");
                    if (crack != null)
                    {
                        Hediff ch = HediffMaker.MakeHediff(crack, p, part);
                        ch.Severity = 6f;
                        p.health.AddHediff(ch);
                        Messages.Message("The feedback as the " + v.LabelShort + "'s " + c.props.label + " fails cracks " + p.LabelShort + "'s " + part.Label + ".", p, MessageTypeDefOf.NegativeHealthEvent, false);
                    }
                }
                if (destroyed && key == "Throne" && Rand.Chance(0.35f))
                {
                    Find.LetterStack.ReceiveLetter("Catastrophic feedback: " + p.LabelShort,
                        "The Throne Mechanicum of the " + v.LabelShort + " was destroyed with " + p.LabelShort + " still linked to it. The neural feedback burst through the interface: they are dead.",
                        LetterDefOf.Death, p);
                    expectedDeath = true;
                    try { p.Kill(null); } finally { expectedDeath = false; }
                }
            }
        }

        static void AddAgony(Pawn p, BodyPartRecord part, float amt)
        {
            if (SpiritDefOf.LIK_PhantomAgony == null) return;
            Hediff h = p.health.hediffSet.hediffs.FirstOrDefault(x => x.def == SpiritDefOf.LIK_PhantomAgony && x.Part == part);
            if (h == null)
            {
                h = HediffMaker.MakeHediff(SpiritDefOf.LIK_PhantomAgony, p, part);
                h.Severity = Mathf.Min(h.def.maxSeverity, amt);
                p.health.AddHediff(h);
            }
            else h.Severity = Mathf.Min(h.def.maxSeverity, h.Severity + amt);
        }

        /// <summary>Knight part -> the pilot's matching body part.</summary>
        static BodyPartRecord PartFor(Pawn p, string key)
        {
            switch (key)
            {
                case "LeftLeg": return PartOf(p, "Leg", "left");
                case "RightLeg": return PartOf(p, "Leg", "right");
                case "LeftArmor": return PartOf(p, "Arm", "left");
                case "RightArmor": return PartOf(p, "Arm", "right");
                case "Servos": return Rand.Bool ? PartOf(p, "Leg", Rand.Bool ? "left" : "right") : PartOf(p, "Arm", Rand.Bool ? "left" : "right");
                case "Throne": return PartOf(p, "Brain", null);
                default: return PartOf(p, "Torso", null);
            }
        }

        static BodyPartRecord PartOf(Pawn p, string def, string side)
        {
            var parts = p.health.hediffSet.GetNotMissingParts().Where(x => x.def.defName == def).ToList();
            if (parts.Count == 0) return def == "Torso" ? p.RaceProps?.body?.corePart : PartOf(p, "Torso", null);
            if (side != null) { var s = parts.FirstOrDefault(x => x.Label.ToLowerInvariant().Contains(side)); if (s != null) return s; }
            return parts[0];
        }

        // ------------------------------------------------------------------ text
        public static string Inspect(VehiclePawn v)
        {
            MachineSpirit sp = Of(v);
            if (sp == null || Find.TickManager == null) return null;
            string s = "Machine spirit: " + sp.name + " (" + TemperLabel(sp.temper) + ")";
            if (Ghost(v)) s += " - THE THRONE FIGHTS ON";
            else if (InWrath(v)) s += " - WRATH";
            else if (v.Faction == Faction.OfPlayer && Sullen(sp, v)) s += " - sullen (needs the rites)";
            foreach (Pawn p in TollUtil.Pilots(v))
                s += "\nAccord with " + p.LabelShort + ": " + Mathf.RoundToInt(Accord(sp, p, v) * 100f) + "%" + (Pressure(p) >= 0.3f ? ", pressure " + Mathf.RoundToInt(Pressure(p) * 100f) + "%" : "");
            if (sp.lineage.Count > 0) s += "\nRiders: " + string.Join(", ", sp.lineage.Skip(Mathf.Max(0, sp.lineage.Count - 4)));
            return s;
        }

        public static string RelicText(MachineSpirit sp)
        {
            if (sp == null) return null;
            return "Spirit: " + sp.name + " (" + TemperLabel(sp.temper) + ": " + TemperDesc(sp.temper) + ")"
                   + (sp.lineage.Count > 0 ? "\nRiders: " + string.Join(", ", sp.lineage) : "");
        }

        // ------------------------------------------------------------------ hangar: install a throne relic
        public static IEnumerable<Gizmo> HangarGizmos(Building_KnightHangar h)
        {
            VehiclePawn k = h.ServicedKnight;
            if (k == null || SpiritDefOf.LIK_ThroneRelic == null) yield break;
            KnightClassDef cls = KnightLoadout.ClassFor(k.VehicleDef);
            var relics = h.Map.listerThings.ThingsOfDef(SpiritDefOf.LIK_ThroneRelic)
                .Where(t => t.TryGetComp<CompThroneRelic>()?.classDefName == cls?.defName && !t.IsForbidden(Faction.OfPlayer)).ToList();
            if (relics.Count == 0) yield break;
            yield return new Command_Action
            {
                defaultLabel = "Install throne relic",
                defaultDesc = "Have the Sacristans move a salvaged Throne Mechanicum into the " + k.LabelShort + ". Its machine spirit, temperament and riders come with it; the Knight's present Throne is kept as a relic.",
                icon = ContentFinder<Texture2D>.Get("Things/Knights/Parts/questoris_throne", false) ?? BaseContent.BadTex,
                action = delegate
                {
                    var opts = new List<FloatMenuOption>();
                    foreach (Thing t in relics)
                    {
                        Thing rt = t;
                        CompThroneRelic rc = rt.TryGetComp<CompThroneRelic>();
                        opts.Add(new FloatMenuOption((rc.spirit?.name ?? "unknown spirit") + " (" + (rc.spirit != null ? TemperLabel(rc.spirit.temper) : "?") + ")", delegate { InstallRelic(h, k, rt); }));
                    }
                    Find.WindowStack.Add(new FloatMenu(opts));
                }
            };
        }

        static void InstallRelic(Building_KnightHangar h, VehiclePawn k, Thing relic)
        {
            CompKnightHead head = k.GetComp<CompKnightHead>();
            CompThroneRelic rc = relic.TryGetComp<CompThroneRelic>();
            if (head == null || rc?.spirit == null || relic.Destroyed) return;
            MachineSpirit old = head.spirit;
            head.spirit = rc.spirit;
            head.spirit.wrathUntil = head.spirit.ghostUntil = 0;
            IntVec3 at = relic.PositionHeld;
            Map map = relic.MapHeld ?? h.Map;
            relic.Destroy();
            if (old != null)
            {
                Thing back = ThingMaker.MakeThing(SpiritDefOf.LIK_ThroneRelic);
                CompThroneRelic bc = back.TryGetComp<CompThroneRelic>();
                bc.spirit = old; bc.classDefName = rc.classDefName;
                GenPlace.TryPlaceThing(back, h.InteractionCell.IsValid ? h.InteractionCell : at, h.Map, ThingPlaceMode.Near);
            }
            Messages.Message("The Throne of " + head.spirit.name + " now sits in the " + k.LabelShort + ".", new LookTargets(h), MessageTypeDefOf.PositiveEvent, false);
        }
    }

    // ------------------------------------------------------------------ relic item
    public class CompProperties_ThroneRelic : CompProperties { public CompProperties_ThroneRelic() { compClass = typeof(CompThroneRelic); } }

    public class CompThroneRelic : ThingComp
    {
        public MachineSpirit spirit;
        public string classDefName;

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Deep.Look(ref spirit, "spirit");
            Scribe_Values.Look(ref classDefName, "classDefName");
        }

        public override string TransformLabel(string label)
        {
            KnightClassDef c = classDefName != null ? DefDatabase<KnightClassDef>.GetNamedSilentFail(classDefName) : null;
            return label + (spirit != null ? " (" + spirit.name + (c != null ? ", " + c.label : "") + ")" : "");
        }

        public override string CompInspectStringExtra() { return SpiritUtil.RelicText(spirit); }
    }

    // ------------------------------------------------------------------ per-pawn tracking (isolation, Lost-to Knight)
    public class GameComponent_MachineSpirit : GameComponent
    {
        public static GameComponent_MachineSpirit Instance { get { return Current.Game?.GetComponent<GameComponent_MachineSpirit>(); } }

        public Dictionary<int, int> aboardToday = new Dictionary<int, int>();   // ticks aboard a Knight today
        public Dictionary<int, int> isolatedDays = new Dictionary<int, int>();  // streak of days spent mostly in the Knight
        public Dictionary<int, int> lostTo = new Dictionary<int, int>();        // pawn -> Knight thingIDNumber they are Lost to

        public GameComponent_MachineSpirit(Game game) { }

        public void SetLostTo(Pawn p, VehiclePawn v) { lostTo[p.thingIDNumber] = v.thingIDNumber; }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref aboardToday, "aboardToday", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref isolatedDays, "isolatedDays", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref lostTo, "lostTo", LookMode.Value, LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (aboardToday == null) aboardToday = new Dictionary<int, int>();
                if (isolatedDays == null) isolatedDays = new Dictionary<int, int>();
                if (lostTo == null) lostTo = new Dictionary<int, int>();
            }
        }
    }

    /// <summary>Every 250 ticks: spirit pressure, Accord, ancestor voices, drift, wrath and the Throne fighting on.</summary>
    public static class SpiritTick
    {
        public const int Interval = 250;

        public static void Run(Map map)
        {
            LIKSettings s = LIKMod.I;
            int now = Find.TickManager.TicksGame;
            float hours = Interval / 2500f;
            bool hourly = now % 2500 == 0, daily = now % 60000 == 0;
            GameComponent_MachineSpirit gc = GameComponent_MachineSpirit.Instance;
            var aboard = new HashSet<Pawn>();

            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Pawn).ToList())
            {
                VehiclePawn v = t as VehiclePawn;
                if (v == null || v.def.GetModExtension<DefModExtension_KnightToll>() == null || v.Faction != Faction.OfPlayer) continue;
                MachineSpirit sp = SpiritUtil.Of(v);
                if (sp == null) continue;
                if (sp.ghostUntil > 0 && sp.ghostUntil <= now) EndGhost(v, sp);
                if (sp.wrathUntil > 0 && sp.wrathUntil <= now) EndWrath(v, sp);
                float combat = v.Drafted ? TollUtil.CombatFactor(v) : 1f;
                float enemies = Mathf.Max(0f, combat - 1f) / TollUtil.CombatPerEnemy;     // enemies near (x combat setting)
                float wreck = TollUtil.DamageStrainFactor(v);
                foreach (Pawn p in TollUtil.Pilots(v))
                {
                    aboard.Add(p);
                    if (gc != null) { int a; gc.aboardToday.TryGetValue(p.thingIDNumber, out a); gc.aboardToday[p.thingIDNumber] = a + Interval; }
                    if (!v.Drafted) { SpiritUtil.ChangePressure(p, -1f * hours); continue; }
                    if (PilotingDefOf.LIK_Piloting != null && p.skills != null) p.skills.Learn(PilotingDefOf.LIK_Piloting, 150f * hours * s.trainingMult);
                    float acc = SpiritUtil.Accord(sp, p, v);
                    SpiritUtil.AddAccord(sp, p, v, hours / 120f * (enemies > 0f ? 2f : 1f) * AccordGain(sp));
                    int st = SpiritUtil.LostStage(p);
                    if (enemies > 0.01f && s.strainMult > 0f)
                    {
                        float tS, tF, tA;
                        TollUtil.PilotFactors(p, out tS, out tF, out tA);
                        float gain = 0.06f * enemies * wreck * TemperPressure(sp) * (1.6f - 0.8f * acc) * tS * (st < 0 ? 1f : st == 0 ? 1.15f : st == 1 ? 1.5f : 2f) * s.strainMult;
                        SpiritUtil.ChangePressure(p, gain * hours);
                        if (SpiritUtil.Pressure(p) >= 0.999f) SpiritUtil.PeakPressure(v, p);
                    }
                    else SpiritUtil.ChangePressure(p, -0.4f * hours);
                    // prolonged use of the Throne: about 480 hours at the helm per stage
                    SpiritUtil.AddLost(p, hours / 480f * s.driftMult * SpiritUtil.LostMitigation(p, v), v);
                    if (hourly && !SpiritUtil.IsHelm(v) && p.needs?.mood?.thoughts?.memories != null)     // ancestor voices: Thrones only (a Helm has no ancestors)
                    {
                        if (acc < 0.35f || st >= 1 || (sp.temper == SpiritTemper.Ancient && acc < 0.6f))
                            p.needs.mood.thoughts.memories.TryGainMemory(SpiritDefOf.LIK_WhisperingEngrams);
                        else if (acc >= 0.75f)
                            p.needs.mood.thoughts.memories.TryGainMemory(SpiritDefOf.LIK_AncestorCounsel);
                    }
                }
                if (SpiritUtil.InWrath(v) || SpiritUtil.Ghost(v)) Charge(v, sp);
            }

            // pressure fades away from the Knight
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                if (!aboard.Contains(p)) SpiritUtil.ChangePressure(p, -1f * hours);

            if (daily && gc != null) DailyIsolation(map, gc, aboard, s);
        }

        static float AccordGain(MachineSpirit sp) { return sp.temper == SpiritTemper.Proud ? 0.6f : sp.temper == SpiritTemper.Ancient ? 0.4f : sp.temper == SpiritTemper.Restless ? 1.5f : 1f; }
        static float TemperPressure(MachineSpirit sp) { return sp.temper == SpiritTemper.Wrathful ? 1.5f : sp.temper == SpiritTemper.Steadfast ? 0.6f : sp.temper == SpiritTemper.Restless ? 1.15f : 1f; }

        /// <summary>Freeblade lore: a pilot who spends most of each day shut in their Knight, day after day, drifts into the Throne.</summary>
        static void DailyIsolation(Map map, GameComponent_MachineSpirit gc, HashSet<Pawn> aboard, LIKSettings s)
        {
            var pawns = new HashSet<Pawn>(map.mapPawns.FreeColonistsSpawned);
            pawns.UnionWith(aboard);
            foreach (Pawn p in pawns)
            {
                int id = p.thingIDNumber, ticks, streak;
                gc.aboardToday.TryGetValue(id, out ticks);
                gc.isolatedDays.TryGetValue(id, out streak);
                streak = ticks >= 42000 ? streak + 1 : Mathf.Max(0, streak - 2);     // 70 % of the day in the Knight
                gc.isolatedDays[id] = streak;
                gc.aboardToday[id] = 0;
                if (streak >= Mathf.RoundToInt(s.isolationDays))
                {
                    VehiclePawn k = PilotingUtil.KnightOf(p);
                    SpiritUtil.AddLost(p, (1f / 30f) * s.driftMult * SpiritUtil.LostMitigation(p, k), k);
                    if (streak == Mathf.RoundToInt(s.isolationDays))
                        Messages.Message(p.LabelShortCap + " has barely left their Knight for " + streak + " days. The Throne's voices are closing in (see Lost to the Throne).", p, MessageTypeDefOf.NegativeEvent, false);
                }
            }
        }

        static readonly Dictionary<int, IntVec3> lastDest = new Dictionary<int, IntVec3>();

        /// <summary>Wrath / the Throne fighting on: drafted, every gun on auto, walking at the nearest enemy; no orders taken.</summary>
        static void Charge(VehiclePawn v, MachineSpirit sp)
        {
            bool ghost = SpiritUtil.Ghost(v);
            SpiritUtil.issuing = true;
            try
            {
                if (!v.Drafted && v.ignition != null) v.ignition.Drafted = true;
                if (v.CompVehicleTurrets != null)
                    foreach (VehicleTurret tr in v.CompVehicleTurrets.Turrets)
                        if (tr.CanAutoTarget && !tr.AutoTarget) tr.AutoTarget = true;
                Thing target = NearestEnemy(v);
                if (target == null)
                {
                    if (!ghost) { EndWrath(v, sp); }
                    return;
                }
                IntVec3 last;
                bool have = lastDest.TryGetValue(v.thingIDNumber, out last);
                if (have && last.DistanceTo(target.Position) < 5f && v.vehiclePather.Moving) return;
                if (v.Position.DistanceTo(target.Position) < 6f) return;          // close enough: let the guns and the stomp work
                IntVec3 dest = IntVec3.Invalid;
                foreach (IntVec3 c in GenRadial.RadialCellsAround(target.Position, 8f, true))
                {
                    if (!c.InBounds(v.Map) || c.DistanceTo(target.Position) < 3f) continue;
                    if (!v.DrivableRectOnCell(c, Ext_Vehicles.DestinationHitboxReq.AnyRotation)) continue;
                    if (!v.CanReachVehicle(c, PathEndMode.OnCell, Danger.Deadly, TraverseMode.ByPawn)) continue;
                    dest = c; break;
                }
                if (!dest.IsValid) return;
                Job job = JobMaker.MakeJob(JobDefOf.Goto, dest);
                job.locomotionUrgency = LocomotionUrgency.Sprint;
                if (v.jobs.TryTakeOrderedJob(job, JobTag.Misc, false)) lastDest[v.thingIDNumber] = dest;
            }
            catch (System.Exception e) { Log.WarningOnce("[LIK] machine spirit charge failed: " + e.Message, 7734121); }
            finally { SpiritUtil.issuing = false; }
        }

        static Thing NearestEnemy(VehiclePawn v)
        {
            Thing best = null; float bd = float.MaxValue;
            foreach (IAttackTarget at in v.Map.attackTargetsCache.GetPotentialTargetsFor(v))
            {
                Thing th = at.Thing;
                if (th == null || !th.Spawned || at.ThreatDisabled(v) || !GenHostility.HostileTo(th, v) || th.Position.Fogged(v.Map)) continue;
                Pawn p = th as Pawn;
                if (p == null || p.Downed || p.Dead) continue;
                float d = v.Position.DistanceToSquared(th.Position);
                if (d < bd) { bd = d; best = th; }
            }
            return best;
        }

        public static void EndWrath(VehiclePawn v, MachineSpirit sp)
        {
            sp.wrathUntil = 0;
            lastDest.Remove(v.thingIDNumber);
            Messages.Message("The fury of " + sp.name + " is spent. The " + v.LabelShort + " answers its pilot again.", v, MessageTypeDefOf.NeutralEvent, false);
        }

        public static void StartGhost(VehiclePawn v, Pawn pilot)
        {
            MachineSpirit sp = SpiritUtil.Of(v);
            if (sp == null) return;
            sp.ghostUntil = Find.TickManager.TicksGame + Rand.RangeInclusive(1800, 3600);
            sp.ghostName = pilot.LabelShort;
            v.CompVehicleTurrets?.RecacheTurretPermissions();
            Find.LetterStack.ReceiveLetter("The Throne fights on",
                pilot.LabelShortCap + " is dead, but the Throne Mechanicum of the " + v.LabelShort + " has taken control. Guided by the echoes of the nobles who sat it, " + sp.name + " fights on for a while, answering no orders, before it falls silent.",
                LetterDefOf.NeutralEvent, v);
        }

        static void EndGhost(VehiclePawn v, MachineSpirit sp)
        {
            sp.ghostUntil = 0;
            lastDest.Remove(v.thingIDNumber);
            v.CompVehicleTurrets?.RecacheTurretPermissions();
            SpiritUtil.issuing = true;
            try { if (v.Drafted && TollUtil.Pilots(v).Count == 0 && v.ignition != null) v.ignition.Drafted = false; } catch { } finally { SpiritUtil.issuing = false; }
            Messages.Message("The Throne of " + sp.name + " falls silent. It fought on for " + (sp.ghostName ?? "its rider") + ".", v, MessageTypeDefOf.NeutralEvent, false);
        }
    }

    // ------------------------------------------------------------------ Sacristan rites
    public class WorkGiver_SpiritRites : WorkGiver_Scanner
    {
        public const int RiteEveryTicks = 2 * 60000;
        public override PathEndMode PathEndMode { get { return PathEndMode.OnCell; } }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            foreach (ThingDef d in HangarGeo.AllDefs)
                foreach (Thing t in pawn.Map.listerThings.ThingsOfDef(d)) yield return t;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            Building_KnightHangar h = t as Building_KnightHangar;
            if (h == null || t.IsForbidden(pawn)) return false;
            VehiclePawn k = h.ServicedKnight;
            if (k == null) return false;
            MachineSpirit sp = SpiritUtil.Of(k);
            if (sp == null || (!forced && Find.TickManager.TicksGame - sp.lastRiteTick < RiteEveryTicks)) return false;
            if (pawn.skills == null || pawn.skills.GetSkill(SkillDefOf.Crafting).Level < 4) { JobFailReason.Is("needs Crafting 4 (a Sacristan's skill)"); return false; }
            return RiteCell(pawn, h).IsValid;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            Building_KnightHangar h = (Building_KnightHangar)t;
            return JobMaker.MakeJob(SpiritDefOf.LIK_SpiritRites, h, RiteCell(pawn, h));
        }

        static IntVec3 RiteCell(Pawn pawn, Building_KnightHangar h)
        {
            IntVec3 bay = h.BayCell;
            for (int r = 0; r < 5; r++)
                foreach (IntVec3 c in GenRadial.RadialCellsAround(bay + h.KnightFacing.FacingCell * 3, r, true))
                    if (c.InBounds(h.Map) && c.Standable(h.Map) && pawn.CanReserveAndReach(c, PathEndMode.OnCell, Danger.Some)) return c;
            return IntVec3.Invalid;
        }
    }

    public class JobDriver_SpiritRites : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) { return pawn.Reserve(job.targetB, job, 1, -1, null, errorOnFailed); }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);
            Toil rite = new Toil { defaultCompleteMode = ToilCompleteMode.Delay, defaultDuration = 2500, socialMode = RandomSocialMode.Off, handlingFacing = true };
            rite.WithProgressBarToilDelay(TargetIndex.B);
            rite.tickAction = delegate
            {
                pawn.rotationTracker.FaceCell(((Building_KnightHangar)TargetThingA).BayCell);
                pawn.skills?.Learn(SkillDefOf.Crafting, 0.05f);
                if (pawn.IsHashIntervalTick(300)) FleckMaker.ThrowMicroSparks(pawn.DrawPos, pawn.Map);
                if (pawn.IsHashIntervalTick(700)) FleckMaker.ThrowSmoke(pawn.DrawPos, pawn.Map, 0.6f);
            };
            yield return rite;
            yield return new Toil
            {
                defaultCompleteMode = ToilCompleteMode.Instant,
                initAction = delegate
                {
                    VehiclePawn k = ((Building_KnightHangar)TargetThingA).ServicedKnight;
                    MachineSpirit sp = SpiritUtil.Of(k);
                    if (sp == null) return;
                    bool wasSullen = SpiritUtil.Sullen(sp, k);
                    sp.lastRiteTick = Find.TickManager.TicksGame;
                    sp.refuseUntil = 0;
                    foreach (int id in sp.accord.Keys.ToList()) sp.accord[id] = Mathf.Min(1f, sp.accord[id] + 0.03f);
                    Messages.Message(pawn.LabelShortCap + " anointed the " + k.LabelShort + " and sang the litanies to " + sp.name + (wasSullen ? ". The spirit is appeased." : "."), k.Spawned ? new LookTargets(k) : new LookTargets(TargetThingA), MessageTypeDefOf.PositiveEvent, false);
                }
            };
        }
    }

    // ------------------------------------------------------------------ patches
    /// <summary>Psychostigmatic feedback on every hit (CE too: VehicleStatHandler.ApplyDamage runs either way): compare part health before/after.</summary>
    [HarmonyPatch(typeof(VehicleStatHandler), nameof(VehicleStatHandler.ApplyDamage))]
    public static class Patch_SpiritFeedback
    {
        static readonly AccessTools.FieldRef<VehicleStatHandler, VehiclePawn> vehicleRef = AccessTools.FieldRefAccess<VehicleStatHandler, VehiclePawn>("vehicle");

        [HarmonyPriority(Priority.High)]
        static void Prefix(VehicleStatHandler __instance, out float[] __state)
        {
            __state = null;
            if (__instance?.components == null) return;
            __state = new float[__instance.components.Count];
            for (int i = 0; i < __state.Length; i++) __state[i] = __instance.components[i].Health;
        }

        [HarmonyPriority(Priority.High)]
        static void Postfix(VehicleStatHandler __instance, float[] __state)
        {
            if (__state == null || __instance?.components == null) return;
            VehiclePawn v;
            try { v = vehicleRef(__instance); } catch { return; }
            if (v == null || v.def.GetModExtension<DefModExtension_KnightToll>() == null) return;
            int n = Mathf.Min(__state.Length, __instance.components.Count);
            for (int i = 0; i < n; i++)
            {
                VehicleComponent c = __instance.components[i];
                float lost = __state[i] - c.Health;
                if (lost <= 0f) continue;
                SpiritUtil.Feedback(v, c, lost, c.Health <= 0.01f && __state[i] > 0.01f);
            }
        }
    }

    /// <summary>During Spirit Wrath / while the Throne fights on, the Knight takes no orders.</summary>
    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob))]
    public static class Patch_SpiritIgnoresOrders
    {
        static readonly AccessTools.FieldRef<Pawn_JobTracker, Pawn> pawnRef = AccessTools.FieldRefAccess<Pawn_JobTracker, Pawn>("pawn");
        static int lastMsg = -9999;

        static bool Prefix(Pawn_JobTracker __instance, ref bool __result)
        {
            if (SpiritUtil.issuing) return true;
            VehiclePawn v = pawnRef(__instance) as VehiclePawn;
            if (v == null || v.Faction != Faction.OfPlayer || (!SpiritUtil.InWrath(v) && !SpiritUtil.Ghost(v))) return true;
            __result = false;
            if (Find.TickManager.TicksGame - lastMsg > 300)
            {
                lastMsg = Find.TickManager.TicksGame;
                Messages.Message("The machine spirit of the " + v.LabelShort + " ignores your command.", v, MessageTypeDefOf.RejectInput, false);
            }
            return false;
        }
    }

    /// <summary>Wrath / ghost: can't be stood down. Sullen spirit: half the time it refuses to wake (then 10 s before the next try).</summary>
    [HarmonyPatch(typeof(VehicleIgnitionController), nameof(VehicleIgnitionController.Drafted), MethodType.Setter)]
    public static class Patch_SpiritIgnition
    {
        static readonly AccessTools.FieldRef<VehicleIgnitionController, VehiclePawn> vehicleRef = AccessTools.FieldRefAccess<VehicleIgnitionController, VehiclePawn>("vehicle");

        static bool Prefix(VehicleIgnitionController __instance, bool value)
        {
            if (SpiritUtil.issuing || Find.TickManager == null) return true;
            VehiclePawn v;
            try { v = vehicleRef(__instance); } catch { return true; }
            if (v == null || v.Faction != Faction.OfPlayer || v.def.GetModExtension<DefModExtension_KnightToll>() == null) return true;
            if (value == __instance.Drafted) return true;
            if (!value) return !(SpiritUtil.InWrath(v) || SpiritUtil.Ghost(v));
            MachineSpirit sp = SpiritUtil.Of(v);
            if (sp == null || !SpiritUtil.Sullen(sp, v)) return true;
            int now = Find.TickManager.TicksGame;
            if (now < sp.refuseUntil) return false;
            if (Rand.Chance(0.5f))
            {
                sp.refuseUntil = now + 600;
                Messages.Message("The machine spirit " + sp.name + " is sullen and refuses to wake. Try again, or have a Sacristan perform the rites at a hangar.", v, MessageTypeDefOf.RejectInput, false);
                return false;
            }
            return true;
        }
    }

    /// <summary>The Throne fights on: the Knight counts as crewed (moves and fires) without its pilot.</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.HasEnoughOperators), MethodType.Getter)]
    public static class Patch_SpiritGhostOperators
    {
        static void Postfix(VehiclePawn __instance, ref bool __result)
        {
            if (!__result && Find.TickManager != null && SpiritUtil.Ghost(__instance)) __result = true;
        }
    }

    [HarmonyPatch(typeof(VehicleTurret), nameof(VehicleTurret.RecacheMannedStatus))]
    public static class Patch_SpiritGhostManned
    {
        static readonly MethodInfo setManned = AccessTools.PropertySetter(typeof(VehicleTurret), nameof(VehicleTurret.IsManned));

        static void Postfix(VehicleTurret __instance)
        {
            if (__instance.IsManned || __instance.vehicle == null || Find.TickManager == null || !SpiritUtil.Ghost(__instance.vehicle)) return;
            setManned?.Invoke(__instance, new object[] { true });
        }
    }

    /// <summary>A slain pilot's Throne may take control ("not unheard of"): chance from the settings.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
    public static class Patch_SpiritThroneFightsOn
    {
        static void Prefix(Pawn __instance, out VehiclePawn __state)
        {
            __state = null;
            if (!PilotSafeUtil.InIntactKnight(__instance)) return;
            VehicleRoleHandler h = __instance.ParentHolder as VehicleRoleHandler;
            if (h == null || (h.role.HandlingTypes & HandlingType.Movement) == 0) return;
            VehiclePawn v = h.vehicle;
            if (v == null || !v.Spawned || v.Faction != Faction.OfPlayer) return;
            if (SpiritUtil.IsHelm(v)) return;     // an Armiger has no Throne to fight on (lore check 2026-12-03)
            if (!Rand.Chance(LIKMod.I.ghostChance)) return;
            __state = v;
        }

        static void Postfix(Pawn __instance, VehiclePawn __state)
        {
            if (__state == null || !__state.Spawned || __state.Destroyed || !__instance.Dead) return;
            if (TollUtil.Pilots(__state).Any(p => !p.Dead)) return;     // someone else still drives it
            SpiritTick.StartGhost(__state, __instance);
        }
    }

    /// <summary>A Knight that falls without a meltdown leaves its Throne as a relic.</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.Kill), new[] { typeof(DamageInfo?), typeof(DestroyMode), typeof(bool) })]
    public static class Patch_SpiritRelicOnDeath
    {
        public class State { public MachineSpirit sp; public string cls; public Map map; public IntVec3 pos; }

        [HarmonyPriority(Priority.Low)]        // after Patch_KnightMeltdownOnDeath decided whether the reactor goes critical
        static void Prefix(VehiclePawn __instance, out State __state)
        {
            __state = null;
            VehiclePawn v = __instance;
            if (v == null || !v.Spawned || v.Faction != Faction.OfPlayer || v.def.GetModExtension<DefModExtension_KnightToll>() == null) return;
            if (Meltdown.CriticalIds.Contains(v.thingIDNumber)) return;
            CompKnightHead c = v.GetComp<CompKnightHead>();
            KnightClassDef cls = KnightLoadout.ClassFor(v.VehicleDef);
            if (c?.spirit == null || cls == null) return;
            c.spirit.wrathUntil = c.spirit.ghostUntil = 0;
            __state = new State { sp = c.spirit, cls = cls.defName, map = v.Map, pos = v.Position };
        }

        static void Postfix(State __state)
        {
            if (__state == null || SpiritDefOf.LIK_ThroneRelic == null) return;
            Thing relic = ThingMaker.MakeThing(SpiritDefOf.LIK_ThroneRelic);
            CompThroneRelic rc = relic.TryGetComp<CompThroneRelic>();
            rc.spirit = __state.sp; rc.classDefName = __state.cls;
            if (GenPlace.TryPlaceThing(relic, __state.pos, __state.map, ThingPlaceMode.Near))
                Messages.Message("The Throne Mechanicum of " + __state.sp.name + " survived the wreck and can be recovered.", relic, MessageTypeDefOf.NeutralEvent, false);
        }
    }
}
