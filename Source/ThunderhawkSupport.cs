using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace LIK
{
    /// <summary>
    /// AIR SUPPORT (user 2026-11-29, approved from the swoop preview v5). The Thunderhawk is sent from its pad to a map and stays ON STATION, high
    /// above and out of sight, for a limited time. A vox panel calls the pilot in: each call is one fast low pass (about 95 cells a second) with the
    /// Hellstrike missiles, the guns, or the dorsal lascannon. When the time or the weapons run out it flies home to refuel and rearm.
    /// </summary>
    public static class SupportUtil
    {
        public static ThingDef StormDef { get { return DefDatabase<ThingDef>.GetNamedSilentFail("LIK_StormbirdSupport"); } }
        public static ThingDef Def { get { return DefDatabase<ThingDef>.GetNamedSilentFail("LIK_ThunderhawkSupport"); } }

        public static IEnumerable<ThunderhawkSupport> All()
        {
            foreach (ThingDef d in new[] { Def, StormDef })
            {
                if (d == null) continue;
                foreach (Map m in Find.Maps)
                    foreach (Thing t in m.listerThings.ThingsOfDef(d).ToList())
                        if (t is ThunderhawkSupport s) yield return s;
            }
        }

        public static ThunderhawkSupport On(Map m)
        {
            if (m == null) return null;
            ThingDef d = Def, e = StormDef;
            return (d == null ? null : m.listerThings.ThingsOfDef(d).OfType<ThunderhawkSupport>().FirstOrDefault()) ?? (e == null ? null : m.listerThings.ThingsOfDef(e).OfType<ThunderhawkSupport>().FirstOrDefault());
        }

        public static Command Gizmo(Building_LandingPad pad, Building_ThunderhawkCraft craft)
        {
            PadCraft kind = PadCraft.Of(craft.def);
            int fuel = kind.SupportFuel;
            var c = new Command_Action
            {
                defaultLabel = "Air support",
                defaultDesc = "Send the " + kind.label + " to support a place on the ground. It stays on station for " + ThunderhawkSupport.StationTicks / 60 + " seconds; call the pilot in with the vox panel: " +
                              (kind.Storm ? "bolter broadsides and fans, or Dreadstrike missiles." : "Hellstrike missiles, guns, or the dorsal lascannon.") + " Then it returns to refuel and rearm.\n\nAttacks hit everything in their path, friend or foe. Overhead mountain protects what is under it.\n\nNeeds a pilot aboard. Uses " +
                              fuel + " promethium.",
                icon = GizmoIcons.Get("LIK_StrafingRun", null, TexCommand.Attack),
                action = () => Choose(pad, craft)
            };
            string why = pad.NotReady ?? pad.NoPilot ?? pad.RearmState;
            if (why != null) c.Disable(why.CapitalizeFirst() + ".");
            else if (craft.FuelLevel < fuel) c.Disable("Needs " + fuel + " promethium (" + craft.FuelLevel.ToString("F0") + " in the tank).");
            return c;
        }

        static void Choose(Building_LandingPad pad, Building_ThunderhawkCraft craft)
        {
            var opts = new List<FloatMenuOption>();
            foreach (Map m in Find.Maps)
            {
                if (m == pad.Map || OrbitalDropUtil.InOrbit(m) || m.IsPocketMap) continue;
                Map map = m;
                if (On(map) != null) { opts.Add(new FloatMenuOption(map.Parent.LabelCap + " - already supported", null)); continue; }
                opts.Add(new FloatMenuOption(map.Parent.LabelCap, () => Begin(pad, craft, map)));
            }
            if (opts.Count == 0) opts.Add(new FloatMenuOption("No place on the ground to support (a map must be loaded)", null));
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        static void Begin(Building_LandingPad pad, Building_ThunderhawkCraft craft, Map map)
        {
            if (pad.NotReady != null || pad.NoPilot != null || pad.RearmState != null || pad.CraftThing != craft || craft.FuelLevel < PadCraft.Of(craft.def).SupportFuel || On(map) != null)
            { Messages.Message("The craft is no longer ready.", MessageTypeDefOf.RejectInput, false); return; }
            PadCraft kind = PadCraft.Of(craft.def);
            ThingDef sd = kind.Storm ? StormDef : Def;
            if (sd == null) return;
            craft.RefuelableComp.ConsumeFuel(kind.SupportFuel);
            KnightThunderhawk.SpawnTakeoff(pad);
            var s = (ThunderhawkSupport)ThingMaker.MakeThing(sd);
            s.home = pad;
            s.delay = RecoveryOrder.FlightTicks + FlightTime.Between(pad.Map, map);
            if (kind.Storm) s.las = 0;
            GenSpawn.Spawn(s, map.Center, map);
            Messages.Message("The " + kind.label + " is on its way to " + map.Parent.LabelCap + " - on station in " + FlightTime.Say(s.delay) + ".", new LookTargets(map.Parent), MessageTypeDefOf.PositiveEvent, false);
        }
    }

    /// <summary>Missiles = the long stick (every missile left, in a line), Focused = two on one spot (user 2026-11-30); both use the same stock of six.</summary>
    ///<summary>The Stormbird's (user 2026-11-30, views/stormbird_*_PREVIEW.mp4): Broadside = flies past beside the target, the turrets of one side (random) fire into it;
    /// Fan = starts narrow and opens out, the rear gun rakes the lane behind; Salvo = all missiles on one spot; Hail = spread wide. Everything in the zone is hit.</summary>
    public enum AttackKind { Missiles, Guns, Lascannon, Focused, Broadside, Fan, Salvo, Hail }

    /// <summary>One sortie over a map.</summary>
    [StaticConstructorOnStartup]
    public class ThunderhawkSupport : Thing
    {
        public const int StationTicks = 5400;                       // 90 seconds at normal speed
        public const int MissileStock = 6, FocusedCount = 2, GunRuns = 3, LasRuns = 1;
        public int delay = RecoveryOrder.FlightTicks;                  // user 2026-12-03: + the flight between the maps (FlightTime); saved
        int Delay { get { return delay; } }
        public int ArrivesIn { get { return Mathf.Max(0, Delay - age); } }

        public Building_LandingPad home;
        public int missiles = MissileStock, guns = GunRuns, las = LasRuns;        // missiles: single missiles left
        int age;
        bool leaving;
        public string reply = "";
        int replyAt = -9999;

        public bool OnStation { get { return age >= Delay; } }
        public int TicksLeft { get { return Mathf.Max(0, Delay + StationTicks - age); } }
        public float LeftFraction { get { return TicksLeft / (float)StationTicks; } }
        public bool Busy { get { return run != null; } }
        public bool Leaving { get { return leaving; } }
        public string Reply { get { return Find.TickManager.TicksGame - replyAt < 420 ? reply : ""; } }
        public static bool IsMissile(AttackKind k) { return k == AttackKind.Missiles || k == AttackKind.Focused || k == AttackKind.Salvo || k == AttackKind.Hail; }
        public static bool IsGuns(AttackKind k) { return k == AttackKind.Guns || k == AttackKind.Broadside || k == AttackKind.Fan; }
        static bool IsStorm(AttackKind k) { return k >= AttackKind.Broadside; }
        /// <summary>user 2026-12-02/03: these fire from long range, early in one long straight dive (the user's sketch); the focused pair stays close.</summary>
        static bool LongRange(AttackKind k) { return k == AttackKind.Missiles || k == AttackKind.Salvo || k == AttackKind.Hail; }
        static bool Dives(AttackKind k) { return LongRange(k) || k == AttackKind.Guns || k == AttackKind.Lascannon; }      // user 2026-12-03: the lascannon too (it sat on the ground)
        /// <summary>This craft's own sound for an event (Sounds/Knights/Aircraft).</summary>
        string Snd(string ev) { return "LIK_Snd_" + (Storm ? "stormbird_" : "thunderhawk_") + ev; }
        public bool Storm { get { return def == SupportUtil.StormDef; } }
        public string CraftName { get { return Storm ? "Stormbird" : "Thunderhawk"; } }
        public int Ammo(AttackKind k) { return IsMissile(k) ? missiles : IsGuns(k) ? guns : las; }
        /// <summary>Missiles the next run of this kind fires.</summary>
        public int Shots(AttackKind k) { return k == AttackKind.Focused ? Mathf.Min(FocusedCount, missiles) : missiles; }

        // ------------------------------------------------------------------ a pass
        class Run
        {
            public AttackKind kind; public IntVec3 target; public Rot4 dir; public int t; public int launched, count, first, side = 1; public bool struck; public bool sounded; public int soundAt, shotAge, lastLaunch = -99; public Vector3 muzzle;
        }
        Run run;
        // user 2026-12-01: it came in again from where it had started ('looks like its teleporting to the other side of the tile'): the next run starts from the side
        // it left by; any other way in takes longer, it has to come about first
        Rot4 wentOut = Rot4.Invalid;
        int ComeAbout(Rot4 dir) { return !wentOut.IsValid || dir == wentOut.Opposite ? 0 : dir == wentOut ? 210 : 120; }
        static int Fly(AttackKind k) { return k == AttackKind.Broadside ? 100 : IsStorm(k) ? 62 : 84; }       // user 2026-12-01, twice: the Stormbird needs more speed (was 216 broadside, 114 the rest; then 140 / 84)
        const int Approach = 78;                      // the call, then the pass: 133 cells in 84 ticks = 95 cells a second
        const float Span = 133f;
        static int Out(AttackKind k) { return Mathf.CeilToInt(125f * Fly(k) / Span); }                  // flies on until it is out of sight (user 2026-12-01: popping)

        public void Call(AttackKind k, IntVec3 target, Rot4 dir)
        {
            if (!OnStation || leaving || run != null || Ammo(k) <= 0) return;
            int about = ComeAbout(dir);
            run = new Run { kind = k, target = target, dir = dir, side = Rand.Bool ? 1 : -1, t = -about };
            if (IsMissile(k)) { run.count = Shots(k); run.first = MissileStock - missiles; missiles -= run.count; }
            else if (IsGuns(k)) guns--; else las--;
            if (about > 0) { Say("+++ Coming about for your heading. +++"); return; }
            if (IsStorm(k))
            {
                Say(k == AttackKind.Broadside ? (Rand.Bool ? "+++ Coming alongside. Broadside. +++" : "+++ Guns run out. Holding level. +++") : k == AttackKind.Fan ? "+++ Rolling in. Rear gun ready. +++" : k == AttackKind.Salvo ? "+++ All of them, on your mark. +++" : "+++ Dreadstrikes, spread wide. +++");
                return;
            }
            Say(k == AttackKind.Focused ? "+++ Copy. Two on your mark. +++" : k == AttackKind.Missiles ? "+++ Copy. Hellstrikes away. +++" : k == AttackKind.Guns ? "+++ Rolling in, guns hot. +++" : "+++ Target locked. Firing lance. +++");
        }

        public void ReturnHome(string say)
        {
            if (leaving) return;
            leaving = true;
            Say(say);
        }

        void Say(string s) { reply = s; replyAt = Find.TickManager.TicksGame; SoundDefOf.CommsWindow_Open.PlayOneShotOnCamera(); }

        static Vector3 Fwd(Rot4 d) { return d == Rot4.West ? Vector3.left : d == Rot4.East ? Vector3.right : d == Rot4.North ? Vector3.forward : Vector3.back; }
        static Vector3 Side(Rot4 d) { return d.IsHorizontal ? Vector3.forward : Vector3.right; }
        static float Ez(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }
        static Vector2 Px(float x, float y) { return new Vector2((x - 1376f) / 128f, (1376f - y) / 128f); }

        struct Pose { public Vector3 pos, ground; public float along, height, tilt; }

        /// <summary>0 at both ends, 1 in the middle, soft.</summary>
        static float Hump(float t) { t = Mathf.Clamp01(t); float q = Mathf.Sin(Mathf.PI * t); return q * q; }

        /// <summary>u = 0..1 through the pass.</summary>
        static Pose PoseAt(Run r, float u)
        {
            var p = new Pose { along = -Span / 2f + Span * u };
            u = Mathf.Clamp01(u);                                   // beyond the pass (2026-12-01): straight on at the same speed
            if (r.kind == AttackKind.Broadside)
            {
                // beside the target: straight and level. Horizontal: picture height hides what is north of it, so from the south it keeps farther off
                float off = r.dir.IsHorizontal ? (r.side > 0 ? 9.5f : 20f) : 13f;
                float far = Mathf.Max(0f, Mathf.Abs(p.along) - GunHalf);                     // user 2026-12-01: bolter runs swoop; 'too sharp': a long shallow one, level while the guns fire
                p.height = (r.dir.IsHorizontal ? 11f : 8f) + (p.along < 0f ? 8f : 11f) * Ez(far / 95f);
                if (r.dir.IsHorizontal) p.tilt = (p.along < 0f ? 5f : -7f) * Hump(far / 95f) * (r.dir == Rot4.East ? 1f : -1f);
                p.ground = r.target.ToVector3Shifted() + Fwd(r.dir) * p.along + Side(r.dir) * (r.side * off);
                p.pos = p.ground + new Vector3(0f, 0f, p.height);
                return p;
            }
            if (r.kind == AttackKind.Fan)
            {
                float down = Mathf.Clamp01((p.along + 125f) / 110f), up = Mathf.Max(0f, p.along - 4f) / 105f;      // down from 125 cells out to 15 short of the target, up again after it
                p.height = 18f - 10f * Ez(down) + 14f * Ez(up);
                p.tilt = 6f * Hump(down) - 8f * Hump(up);
            }
            else if (Dives(r.kind))
            {
                bool sb = IsStorm(r.kind);
                p.height = DiveHeight(p.along, sb);
                p.tilt = SlopeTilt(DiveHeight(p.along - 0.5f, sb), DiveHeight(p.along + 0.5f, sb));
            }
            else if (IsStorm(r.kind))
            {
                p.height = u < 0.5f ? 13.2f - 4f * Ez(u / 0.5f) : 9.2f + 13.2f * Ez((u - 0.5f) / 0.5f);
                p.tilt = 5f * Ez(u / 0.1f) * (1f - Ez((u - 0.35f) / 0.15f)) - 13f * Ez((u - 0.5f) / 0.25f);
            }
            else
            {
                p.height = u < 0.5f ? 12.4f - 4.5f * Ez(u / 0.5f) : 7.9f + 13.7f * Ez((u - 0.5f) / 0.5f);
                p.tilt = 6f * Ez(u / 0.1f) * (1f - Ez((u - 0.35f) / 0.15f)) - 17f * Ez((u - 0.5f) / 0.2f);
            }
            if (!r.dir.IsHorizontal) p.tilt = 0f;
            p.tilt *= r.dir == Rot4.East ? 1f : -1f;                  // nose down: clockwise facing east, anticlockwise facing west
            p.ground = r.target.ToVector3Shifted() + Fwd(r.dir) * p.along;
            p.pos = p.ground + new Vector3(0f, 0f, p.height);
            return p;
        }

        /// <summary>Nose down (+) or up (-) from the slope of the flight path, like a real strafing run (user 2026-12-02); a cell apart.</summary>
        static float SlopeTilt(float before, float after) { return Mathf.Clamp(-Mathf.Atan2(after - before, 1f) * Mathf.Rad2Deg * 0.85f, -25f, 25f); }
        static float Herm(float a, float a0, float a1, float h0, float h1, float m0, float m1)
        {
            float L = a1 - a0, q = (a - a0) / L, q2 = q * q, q3 = q2 * q;
            return (2f * q3 - 3f * q2 + 1f) * h0 + (q3 - 2f * q2 + q) * L * m0 + (-2f * q3 + 3f * q2) * h1 + (q3 - q2) * L * m1;
        }
        /// <summary>The user's sketch (2026-12-02): high, then one long straight dive (~19 degrees) to ~7.5 over the target, then a climb out.</summary>
        const float DiveSlope = 0.34f, DiveTop = 40f;
        /// user 2026-12-03: the Stormbird's way in was 'a bit too sharp, should be smooth' - its bend into the dive and its round-out are longer
        /// (it is faster, so the same bend went by in a quarter second). Both bends are parabolas that meet the straight dive exactly (no kink).
        static float DiveHeight(float a, bool storm)
        {
            const float B = 7.5f, m = DiveSlope;
            float Lb = storm ? 95f : 45f, Lt = storm ? 75f : 33f;            // round-out over the target / the bend at the top into the dive
            float atLb = B + m * Lb / 2f;                                     // the straight dive meets the round-out here
            float ax = -Lb - (DiveTop - atLb) / m;                            // ... and the top level here
            if (a < ax - Lt / 2f) return DiveTop;
            if (a < ax + Lt / 2f) { float q = a - (ax - Lt / 2f); return DiveTop - m / (2f * Lt) * q * q; }
            if (a < -Lb) return atLb + m * (-Lb - a);
            if (a < 0f) { float q = -a; return B + m / (2f * Lb) * q * q; }
            if (a < 45f) return Herm(a, 0f, 45f, B, 22f, 0f, 0.32f);
            return 22f + 0.32f * (a - 45f);
        }
        // picture points (west painted; east mirrored)
        static readonly Vector2[] GunsW = { Px(330, 1760), Px(1290, 1915) }, GunsS = { Px(1090, 2100), Px(1660, 2100), Px(800, 1700), Px(1950, 1700) }, GunsN = { Px(1230, 900), Px(1520, 900), Px(800, 1560), Px(1950, 1560) };
        static readonly Vector2[] MountW = { Px(1440, 2010), Px(1440, 1470), Px(1430, 2120), Px(1430, 1400), Px(1420, 2230), Px(1420, 1330) };
        static readonly Vector2[] MountNS = { Px(560, 1720), Px(2192, 1720), Px(660, 1700), Px(2092, 1700), Px(760, 1680), Px(1992, 1680) };
        static readonly Vector2 DorW = Px(745, 1205), DorS = Px(1376, 1575), DorN = Px(1376, 800);
        static readonly Vector2[] NozW = { Px(2256, 1715), Px(2620, 1572) }, NozN = { Px(1065, 2025), Px(1687, 2025), Px(1374, 2268) }, NozS = { Px(1065, 985), Px(1687, 985), Px(1377, 820) };

        static Vector3 At(Pose p, Rot4 d, Vector2 o) { return p.pos + Quaternion.AngleAxis(p.tilt, Vector3.up) * new Vector3(d == Rot4.East ? -o.x : o.x, 0f, o.y); }
        static Vector2[] StormGuns(Rot4 d) { return d.IsHorizontal ? StormbirdGfx.GunsW : d == Rot4.South ? StormbirdGfx.GunsS : StormbirdGfx.GunsN; }
        static Vector2[] Guns(Rot4 d) { return d.IsHorizontal ? GunsW : d == Rot4.South ? GunsS : GunsN; }
        static Vector3 Dorsal(Pose p, Rot4 d) { return At(p, d, d.IsHorizontal ? DorW : d == Rot4.South ? DorS : DorN); }

        // ------------------------------------------------------------------ weapons
        const float MissileAhead = 57f, MissileSpacing = 10f, FocusSpacing = 1.6f, HailSpacing = 8f, HailSide = 6f, BroadHalfWide = 4f, GunAhead = 70f, GunHalf = 24f, GunWide = 5f, LongAhead = 114f, LasCharge = 12f, LasHalf = 10f, LasLead = 75f, LasLeadNS = 75f;      // fired from the straight dive, whose line runs through the target: the shot goes straight out along the nose
        const int MissileTicks = 22, EarlyTicks = 14, LasShotTicks = 12;                // the first missiles of a long stick are fired before the craft comes into the pass

        class Missile { public Vector3 from, to; public int age, ticks = MissileTicks; public bool straight; public Vector3 last; public float radius = 4.4f; public int damage = 130; public string impact; }
        class Round { public Vector3 from, to; public int age, flight; public float lag; public bool hidden; }
        class Late { public Vector3 at; public int due; public float radius; public int damage; }
        class Boom { public Vector3 at; public float r; public int age, seed; }
        readonly List<Boom> booms = new List<Boom>();
        const int BoomTicks = 110;
        class Smoke { public Vector3 at; public int age, life, k; public float size; }
        readonly List<Missile> missilesOut = new List<Missile>();
        readonly List<Round> rounds = new List<Round>();
        readonly List<Late> late = new List<Late>();
        readonly List<Smoke> smoke = new List<Smoke>();
        bool beam; Vector3 beamA, beamB; float charge, beamAlpha = 1f; Vector3 chargeAt;

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned) return;
            age++;
            if (age == Delay) { Say("+++ " + CraftName + " on station. Awaiting orders. +++"); Messages.Message("The " + CraftName + " is on station. Call it in with the vox panel.", new TargetInfo(Map.Center, Map), MessageTypeDefOf.PositiveEvent, false); }
            beam = false; charge = 0f;
            if (run != null) TickRun();
            TickShots();
            if (!OnStation || run != null) return;
            if (!leaving && TicksLeft <= 0) ReturnHome("+++ Bingo fuel. Returning to ship. +++");
            if (!leaving && missiles + guns + las <= 0) ReturnHome("+++ Weapons dry. Returning to ship. +++");
            if (leaving && missilesOut.Count == 0 && rounds.Count == 0 && late.Count == 0 && booms.Count == 0 && smoke.Count == 0 && Find.TickManager.TicksGame - replyAt > 120)
            {
                if (home != null && home.Spawned) WorldComponent_ThunderhawkTransit.Home(home, Map, true);       // flies home; rearming starts when it lands
                Destroy();
            }
        }

        void TickRun()
        {
            Run r = run;
            r.t++;
            if (r.t < Approach)
            {
                if (r.t == Approach - 55) Play(Snd("strafe_pass"), r.target);
                if (r.t >= 0)
                {
                    Pose ap = PoseAt(r, (r.t - Approach) / (float)Fly(r.kind));
                    // user 2026-12-03: long-range missiles leave early in the dive; the gun run opens up far back - both still in the approach
                    if (IsMissile(r.kind) && (LongRange(r.kind) || r.t >= Approach - EarlyTicks)) Launch(r, ap);
                    else if (r.kind == AttackKind.Guns) GunRun(r, ap);
                }
                return;
            }
            int t = r.t - Approach;
            int FlyTicks = Fly(r.kind);
            if (t >= FlyTicks + Out(r.kind))
            {
                gunRounds = gunPawnHits = gunKills = gunBlocked = 0;
                wentOut = r.dir;
                lastDir = r.dir.Opposite;                            // the next one the other way, unless the player turns it
                run = null;
                return;
            }
            if (t >= FlyTicks) return;
            float u = t / (float)FlyTicks;
            Pose p = PoseAt(r, u);
            Vector3 f = Fwd(r.dir), c = r.target.ToVector3Shifted();
            if (IsMissile(r.kind)) Launch(r, p);
            else if (r.kind == AttackKind.Broadside) Broadside(r, p, t);
            else if (r.kind == AttackKind.Fan) Fan(r, p, t);
            else if (r.kind == AttackKind.Guns) GunRun(r, p);
            else
            {
                // user 2026-12-02: a lascannon is a CANNON - one straight shot with a crack; 2026-12-03: fired from the same straight dive as the other runs
                Vector3 m = Dorsal(p, r.dir);
                float end = p.along + (r.dir.IsHorizontal ? LasLead : LasLeadNS);
                if (!r.struck)
                {
                    if (end > -LasCharge && end < 0f) { charge = Mathf.Clamp01((end + LasCharge) / LasCharge); chargeAt = m; }
                    if (end >= 0f)
                    {
                        r.struck = true; r.shotAge = age; r.muzzle = m;
                        Play(Snd("lascannon_shot"), r.target);
                        Blast(c, 6.9f, 450, 2f, Snd("lascannon_strike"), 1.6f);
                        Burn(c, 1.6f, 45);
                        for (int k = 0; k < 4; k++)
                            late.Add(new Late { at = c + new Vector3(Rand.Range(-3f, 3f), 0f, Rand.Range(-2.4f, 2.4f)), due = age + Rand.Range(8, 70), radius = 2.4f, damage = 30 });
                    }
                }
                int since = age - r.shotAge;
                if (r.struck && since < LasShotTicks)
                {
                    beam = true; beamA = r.muzzle; beamB = c;
                    beamAlpha = since < 3 ? 1f : 1f - (since - 3f) / (LasShotTicks - 3f);
                }
            }
        }

        /// <summary>Heavy bolters, user 2026-12-03: fired far back in the dive (rounds land ~70 cells ahead), a wide lane, and only then the craft goes over it.</summary>
        void GunRun(Run r, Pose p)
        {
            Vector3 f = Fwd(r.dir), s = Side(r.dir), c = r.target.ToVector3Shifted();
            float ix = p.along + GunAhead;
            if (Mathf.Abs(ix) > GunHalf) return;
            if (!r.sounded) { r.sounded = true; r.soundAt = r.t; Play(Snd("heavybolter_burst"), (c + f * ix).ToIntVec3()); }
            if (r.t == r.soundAt + 8) Play(Snd("heavybolter_impacts"), r.target);
            Vector2[] gs = Guns(r.dir);
            for (int n = 0; n < 12; n++)
            {
                float lane = r.dir.IsHorizontal ? (n % 6 - 2.5f) * 1.6f : gs[n % gs.Length].x * 1.2f;
                rounds.Add(new Round { to = c + f * (ix + Rand.Range(-3f, 3f)) + s * (lane + Rand.Range(-1.2f, 1.2f)), flight = Rand.Range(6, 10), hidden = true });
                gunRounds++;
            }
            Vector3 mid = Vector3.zero;
            foreach (Vector2 g in gs) mid += At(p, r.dir, g) / gs.Length;
            Vector3 aim = c + f * ix - mid;
            if (!r.dir.IsHorizontal) aim.x = 0f;
            aim.y = 0f;
            for (int n = 0; n < 6; n++)
            {
                Vector3 from = At(p, r.dir, gs[(n + r.t * 6) % gs.Length]);
                rounds.Add(new Round { from = from, to = from + aim + f * Rand.Range(-2f, 2f) + s * Rand.Range(-GunWide + 1f, GunWide - 1f), flight = 8, lag = (n / gs.Length) / (6f / gs.Length) });
            }
            if (Find.CurrentMap == Map) Find.CameraDriver.shaker.DoShake(0.3f);
        }

        // ------------------------------------------------------------------ the Stormbird's bolters (hidden rounds do the damage, like the Thunderhawk's guns; the tracers are picture)
        /// <summary>Half the width of the fan's lane at this place along the run.</summary>
        static float FanHalf(float along) { return 1.2f + Mathf.Max(0f, along + GunHalf) * 0.27f; }

        /// <summary>Side turrets of one flank, straight out to the side (like a C-130 gunship): each hoses its own stretch to and fro.</summary>
        void Broadside(Run r, Pose p, int t)
        {
            if (Mathf.Abs(p.along) > GunHalf) return;
            Vector3 f = Fwd(r.dir), s = Side(r.dir), c = r.target.ToVector3Shifted();
            if (t - run.soundAt >= 80 || !run.sounded) { run.sounded = true; run.soundAt = t; Play(Snd("heavybolter_burst"), (c + f * p.along).ToIntVec3()); }
            if (t == run.soundAt + 8) Play(Snd("heavybolter_impacts"), (c + f * p.along).ToIntVec3());
            // it flies on side * Side of the target, so the guns of the other flank fire
            Vector2[] gs = StormGuns(r.dir);
            int first = r.dir.IsHorizontal ? (r.side > 0 ? 0 : 2) : (r.side > 0 ? 0 : 2);
            for (int n = 0; n < 8; n++)
            {
                float wob = 1.8f * Mathf.Sin(t * 0.085f + n % 2 * 2.2f) + (n % 2 == 0 ? 1.9f : -1.9f);
                float ix = Mathf.Clamp(p.along + wob + Rand.Range(-1.1f, 1.1f), -GunHalf, GunHalf);
                Vector3 to = c + f * ix + s * Rand.Range(-BroadHalfWide + 0.5f, BroadHalfWide - 0.5f);
                rounds.Add(new Round { to = to, flight = Rand.Range(5, 8), hidden = true });
                gunRounds++;
                Vector3 from = At(p, r.dir, gs[first + n % 2]) + f * Rand.Range(-0.15f, 0.15f);
                rounds.Add(new Round { from = from, to = to, flight = 6, lag = n / 2 * 0.5f });
            }
            if (Find.CurrentMap == Map) Find.CameraDriver.shaker.DoShake(0.25f);
        }

        /// <summary>Forward fire that opens out; behind it the rear gun rakes the lane again.</summary>
        void Fan(Run r, Pose p, int t)
        {
            Vector3 f = Fwd(r.dir), s = Side(r.dir), c = r.target.ToVector3Shifted();
            Vector2[] gs = StormGuns(r.dir);
            float ix = p.along + GunAhead;
            if (Mathf.Abs(ix) <= GunHalf)
            {
                if (!r.sounded) { r.sounded = true; r.soundAt = t; Play(Snd("heavybolter_burst"), (c + f * ix).ToIntVec3()); }
                if (t == r.soundAt + 8) Play(Snd("heavybolter_impacts"), (c + f * ix).ToIntVec3());
                float w = FanHalf(ix);
                for (int n = 0; n < 15; n++)
                {
                    float at = Mathf.Clamp(ix + Rand.Range(-2.5f, 2.5f), -GunHalf, GunHalf);
                    rounds.Add(new Round { to = c + f * at + s * Rand.Range(-w, w), flight = Rand.Range(4, 7), hidden = true });
                    gunRounds++;
                }
                for (int n = 0; n < 6; n++)
                {
                    int g = (n + t) % gs.Length;
                    Vector3 from = At(p, r.dir, gs[g]);
                    float sgn = r.dir.IsHorizontal ? (g < 2 ? -1f : 1f) : (g < 2 ? -1f : 1f);
                    rounds.Add(new Round { from = from, to = c + f * (ix + Rand.Range(-1.5f, 1.5f)) + s * (sgn * Rand.Range(0f, w)), flight = 6, lag = n / 4 });
                }
                if (Find.CurrentMap == Map) Find.CameraDriver.shaker.DoShake(0.3f);
            }
            float back = p.along - 12f;                              // parting shots
            if (back < -GunHalf || back > GunHalf - 6f) return;
            Vector3 rear = At(p, r.dir, r.dir.IsHorizontal ? StormbirdGfx.RearW : r.dir == Rot4.South ? StormbirdGfx.RearS : StormbirdGfx.RearN);
            if (!r.struck) { r.struck = true; Play(Snd("heavybolter_burst"), (c + f * back).ToIntVec3()); }       // the rear gun: its own burst
            for (int n = 0; n < 4; n++)
            {
                float at = Mathf.Clamp(back + Rand.Range(-3f, 3f), -GunHalf, GunHalf), w = Mathf.Min(2.4f, FanHalf(at));
                Vector3 to = c + f * at + s * Rand.Range(-w, w);
                rounds.Add(new Round { to = to, flight = Rand.Range(5, 8), hidden = true });
                rounds.Add(new Round { from = rear, to = to, flight = 6, lag = n * 0.5f });
                gunRounds++;
            }
        }

        /// <summary>At most one missile a tick, when the craft is the right distance short of its place in the line.</summary>
        void Launch(Run r, Pose p)
        {
            if (r.launched >= r.count) return;
            bool focus = r.kind == AttackKind.Focused;
            bool storm = IsStorm(r.kind);
            float hit = (r.launched - (r.count - 1) / 2f) * (focus ? FocusSpacing : r.kind == AttackKind.Hail ? HailSpacing : r.kind == AttackKind.Salvo ? 0.6f : MissileSpacing);
            bool far = LongRange(r.kind);
            if (far)
            {
                // all from the same place early in the dive, 3 ticks apart (the faster Stormbird lets go further out, so they still land before it is over them)
                float speed = Span / Fly(r.kind), ahead = LongAhead * speed / (Span / 84f);
                if (p.along < -ahead || r.t - r.lastLaunch < 3) return;
            }
            else if (p.along < hit - MissileAhead) return;
            r.lastLaunch = r.t;
            Vector3 f = Fwd(r.dir), s = Side(r.dir), c = r.target.ToVector3Shifted();
            Vector2[] mounts = storm ? (r.dir.IsHorizontal ? StormbirdGfx.MountW : r.dir == Rot4.South ? StormbirdGfx.MountS : StormbirdGfx.MountN) : r.dir.IsHorizontal ? MountW : MountNS;
            Vector2 m = mounts[Mathf.Clamp(r.first + r.launched, 0, MissileStock - 1)];
            float side = focus ? (r.launched % 2 == 0 ? -0.7f : 0.7f) + Rand.Range(-0.2f, 0.2f) : (r.launched % 3 - 1) * 1.6f + Rand.Range(-0.5f, 0.5f);
            if (r.kind == AttackKind.Hail) side = (r.launched % 2 == 0 ? -HailSide : HailSide) + Rand.Range(-0.6f, 0.6f);
            else if (r.kind == AttackKind.Salvo) side = 2f * Mathf.Sin(r.launched * 1.05f);
            Vector3 from = At(p, r.dir, m);
            Vector3 to = c + f * (hit + (r.kind == AttackKind.Salvo ? 2f * Mathf.Cos(r.launched * 1.05f) : 0f)) + s * side;
            var mis = new Missile { from = from, to = to, last = from, radius = storm ? 4.9f : 4.4f, damage = storm ? 150 : 130, impact = Snd(Storm ? "dreadstrike_impact" : "hellstrike_impact") };
            if (far)
            {
                // straight to the target like a real missile (user 2026-12-02): leaves at about the craft's speed and speeds up (95 + 280 t cells/s)
                Vector3 d = to - from; d.y = 0f;
                float tf = (-95f + Mathf.Sqrt(95f * 95f + 4f * 140f * d.magnitude)) / (2f * 140f);
                mis.straight = true; mis.ticks = Mathf.Max(8, Mathf.CeilToInt(tf * 60f));
            }
            missilesOut.Add(mis);
            Vector3 fromCell = from; fromCell.y = 0f;
            IntVec3 heard = fromCell.ToIntVec3().InBounds(Map) ? fromCell.ToIntVec3() : r.target;
            Play(Snd(Storm ? "dreadstrike_launch" : "hellstrike_launch"), heard);
            if (r.launched % 3 == 0) Play(Snd("missile_flight"), r.target);
            r.launched++;
        }

        void TickShots()
        {
            for (int i = rounds.Count - 1; i >= 0; i--)
            {
                Round q = rounds[i];
                if (++q.age < q.flight) continue;
                rounds.RemoveAt(i);
                if (q.hidden) GunHit(q.to);                          // the seen tracers are picture only
            }
            for (int i = missilesOut.Count - 1; i >= 0; i--)
            {
                Missile m = missilesOut[i];
                m.last = MissilePos(m, m.age);
                m.age++;
                Vector3 now = MissilePos(m, m.age);
                if (m.age > 2)
                    for (int k = 0; k < 2; k++) smoke.Add(new Smoke { at = Vector3.Lerp(m.last, now, (k + Rand.Value) / 2f) + new Vector3(Rand.Range(-0.1f, 0.1f), 0f, Rand.Range(-0.1f, 0.1f)), life = Rand.Range(90, 140), k = Rand.Range(0, 4), size = Rand.Range(0.8f, 1.2f) });
                if (m.age < m.ticks) continue;
                missilesOut.RemoveAt(i);
                Blast(m.to, m.radius, m.damage, 0.9f, m.impact ?? "LIK_Snd_impact_explosion_large", 0.9f);
                for (int k = 0; k < 2; k++)
                    late.Add(new Late { at = m.to + new Vector3(Rand.Range(-3.2f, 3.2f), 0f, Rand.Range(-2f, 2f)), due = age + Rand.Range(12, 68), radius = 2.4f, damage = 35 });
            }
            for (int i = late.Count - 1; i >= 0; i--)
            {
                if (age < late[i].due) continue;
                Late l = late[i];
                late.RemoveAt(i);
                Blast(l.at, l.radius, l.damage, 0.4f, "LIK_Snd_impact_explosion_small", 0.2f);
            }
            booms.RemoveAll(b => ++b.age >= BoomTicks);
            for (int i = smoke.Count - 1; i >= 0; i--) if (++smoke[i].age >= smoke[i].life) smoke.RemoveAt(i);
        }

        static Vector3 MissilePos(Missile m, float age)
        {
            float z = age / 60f, T = m.ticks / 60f;
            if (m.straight)
            {
                float e(float q) { return 95f * q + 140f * q * q; }
                return Vector3.Lerp(m.from, m.to, Mathf.Clamp01(e(z) / e(T)));
            }
            float d(float q) { return 95f * q + 237f * Mathf.Pow(Mathf.Max(0f, q - 0.04f), 2f); }
            float u = Mathf.Clamp01(d(z) / d(T));
            Vector3 v = Vector3.Lerp(m.from, m.to, u);
            if (Mathf.Abs(m.to.x - m.from.x) > Mathf.Abs(m.to.z - m.from.z)) v.z = Mathf.Lerp(m.from.z, m.to.z, Mathf.Pow(u, 1.5f));       // nearly level until the end
            return v;
        }

        bool Shielded(IntVec3 c) { RoofDef r = c.GetRoof(Map); return r != null && r.isThickRoof; }

        void Blast(Vector3 at, float radius, int damage, float ap, string sound, float shake)
        {
            IntVec3 c = at.ToIntVec3();
            if (!c.InBounds(Map) || Shielded(c)) return;
            SoundDef snd = DefDatabase<SoundDef>.GetNamedSilentFail(sound);
            GenExplosion.DoExplosion(c, Map, radius, DamageDefOf.Bomb, null, damage, ap, snd, doVisualEffects: false);
            booms.Add(new Boom { at = at, r = radius * 0.54f, seed = Rand.Int });          // the game's own picture is one square tile per cell
            for (int i = 0; i < 2 + radius; i++)
            {
                Vector3 q = at + new Vector3(Rand.Range(-radius, radius), 0f, Rand.Range(-radius, radius)) * 0.8f;
                if (!q.ToIntVec3().InBounds(Map)) continue;
                FleckMaker.ThrowSmoke(q, Map, Rand.Range(1.4f, 2.6f) + radius * 0.15f);
                if (i % 2 == 0) FleckMaker.ThrowFireGlow(q, Map, Rand.Range(0.8f, 1.4f));
                if (Rand.Chance(0.35f)) FireUtility.TryStartFireIn(q.ToIntVec3(), Map, Rand.Range(0.25f, 0.7f), null);
                if (Rand.Chance(0.4f)) FilthMaker.TryMakeFilth(q.ToIntVec3(), Map, ThingDefOf.Filth_Ash);
            }
            FleckDef rock = KnightDropDefOf.LIK_ImpactRock;
            if (rock != null)
                for (int i = 0; i < radius * 5f; i++)
                {
                    FleckCreationData fd = FleckMaker.GetDataStatic(at, Map, rock, Rand.Range(0.4f, 0.9f));
                    fd.velocityAngle = Rand.Range(0f, 360f); fd.velocitySpeed = Rand.Range(3f, 7f) + radius; fd.rotationRate = Rand.Range(-400f, 400f);
                    Map.flecks.CreateFleck(fd);
                }
            if (Find.CurrentMap == Map && shake > 0.05f) Find.CameraDriver.shaker.DoShake(shake);
        }

        int gunRounds, gunPawnHits, gunKills, gunBlocked;

        void GunHit(Vector3 at)
        {
            IntVec3 c = at.ToIntVec3();
            if (!c.InBounds(Map)) return;
            if (Rand.Chance(0.6f)) FleckMaker.ThrowDustPuff(at, Map, Rand.Range(1.1f, 2f));
            if (Rand.Chance(0.5f)) FleckMaker.ThrowFireGlow(at, Map, 0.8f);
            if (Rand.Chance(0.2f)) FleckMaker.ThrowSmoke(at, Map, Rand.Range(0.9f, 1.6f));
            if (Rand.Chance(0.1f)) FleckMaker.ThrowMicroSparks(at, Map);
            if (Rand.Chance(0.2f)) FilthMaker.TryMakeFilth(c, Map, ThingDefOf.Filth_RubbleRock);
            if (Shielded(c)) { gunBlocked++; return; }
            GunBurst(c);
            if (Rand.Chance(0.06f)) late.Add(new Late { at = at, due = age + Rand.Range(2, 45), radius = 1.9f, damage = 35 });
        }

        /// <summary>user 2026-12-01: the lane was mown to a clean rectangle. Grass and trees are only torn up in patches (soft noise), dense along the middle and thinning out
        /// to ragged edges and ends; people and walls in the zone are hit as before.</summary>
        bool PlantSpared(IntVec3 x)
        {
            Run r = run;
            if (r == null) return Rand.Chance(0.6f);
            Vector3 d = (x - r.target).ToVector3();
            float along = Mathf.Abs(Vector3.Dot(d, Fwd(r.dir))), across = Mathf.Abs(Vector3.Dot(d, Side(r.dir)));
            float wide = r.kind == AttackKind.Fan ? FanHalf(Vector3.Dot(d, Fwd(r.dir))) : r.kind == AttackKind.Broadside ? BroadHalfWide : GunWide + 0.5f;
            float e = Mathf.Max(across / (wide + 1f), Mathf.Pow(along / GunHalf, 3f));
            float n = 0.65f * Mathf.PerlinNoise(x.x * 0.21f + r.target.z * 0.37f, x.z * 0.21f + r.target.x * 0.37f) + 0.35f * Mathf.PerlinNoise(x.x * 0.63f + 31.7f, x.z * 0.63f + 8.3f);
            return n < 0.3f + 0.45f * e * e;
        }

        /// <summary>A heavy bolter shell: explodes inside what it hits - people in the cell and beside it, and walls (x3).</summary>
        void GunBurst(IntVec3 c)
        {
            hitNow.Clear();
            foreach (IntVec3 x in GenRadial.RadialCellsAround(c, 1.5f, true))
            {
                if (!x.InBounds(Map)) continue;
                bool centre = x == c;
                foreach (Thing t in x.GetThingList(Map).ToList())
                {
                    if (t.Destroyed || !hitNow.Add(t)) continue;
                    if (t is Pawn p)
                    {
                        bool was = p.Dead;
                        gunPawnHits++;
                        // half as a blast: a personal shield or a lucky plate does not swallow the whole shell
                        p.TakeDamage(new DamageInfo(DamageDefOf.Bullet, centre ? 21 : 12, 0.9f));
                        if (!p.Dead && !p.Destroyed) p.TakeDamage(new DamageInfo(DamageDefOf.Blunt, centre ? 11 : 6, 0.9f));
                        if (!was && p.Dead) gunKills++;
                    }
                    else if (t.def.useHitPoints && (t.def.category == ThingCategory.Building || (t.def.category == ThingCategory.Plant && !PlantSpared(x))))
                        t.TakeDamage(new DamageInfo(DamageDefOf.Bomb, centre ? 75 : 33, 0.9f));
                }
            }
        }

        void Burn(Vector3 at, float radius, int damage)
        {
            IntVec3 c = at.ToIntVec3();
            if (!c.InBounds(Map) || Shielded(c)) return;
            Burst(at, radius, damage, 1.2f, DamageDefOf.Burn);
            FleckMaker.ThrowFireGlow(at, Map, 1.4f);
            FleckMaker.ThrowSmoke(at, Map, 1.6f);
            if (Rand.Chance(0.6f)) FireUtility.TryStartFireIn(c, Map, 0.5f, null);
            FilthMaker.TryMakeFilth(c, Map, ThingDefOf.Filth_Ash);
        }

        static readonly HashSet<Thing> hitNow = new HashSet<Thing>();
        void Burst(Vector3 at, float radius, int damage, float ap, DamageDef dd)
        {
            hitNow.Clear();
            foreach (IntVec3 x in GenRadial.RadialCellsAround(at.ToIntVec3(), radius, true))
            {
                if (!x.InBounds(Map)) continue;
                foreach (Thing t in x.GetThingList(Map).ToList())
                    if (hitNow.Add(t) && (t is Pawn || (t.def.useHitPoints && (t.def.category == ThingCategory.Building || t.def.category == ThingCategory.Plant))) && !t.Destroyed)
                        t.TakeDamage(new DamageInfo(dd, damage, ap));
            }
        }

        void Play(string name, IntVec3 at)
        {
            SoundDef s = DefDatabase<SoundDef>.GetNamedSilentFail(name);
            if (s != null && !s.sustain && at.InBounds(Map)) s.PlayOneShot(new TargetInfo(at, Map));
        }

        // ------------------------------------------------------------------ drawing
        public static readonly Material HullS = MaterialPool.MatFrom("Things/Knights/Thunderhawk/hull_south", ShaderDatabase.Transparent);
        public static readonly Material HullN = MaterialPool.MatFrom("Things/Knights/Thunderhawk/hull_north", ShaderDatabase.Transparent);
        static readonly Material MissileMat = MaterialPool.MatFrom("Things/Knights/Thunderhawk/missile", ShaderDatabase.Transparent);
        static readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        const float Size = 21.5f;

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            float hull = AltitudeLayer.FogOfWar.AltitudeFor() + 0.2f, under = hull - 0.25f, over = hull + 0.1f;
            for (int i = 0; i < booms.Count; i++) DrawBoom(booms[i], AltitudeLayer.MoteOverhead.AltitudeFor() + 0.02f + i % 60 * 0.003f);
            for (int i = 0; i < smoke.Count; i++)
            {
                Smoke q = smoke[i];
                float v = q.age / (float)q.life, sz = q.size * (1f + 1.9f * v);
                ThunderhawkGfx.Quad(ThunderhawkGfx.Puff[q.k], q.at + new Vector3(0f, 0f, 0.7f * v), under - 0.1f + i * 0.0002f, sz, sz, Quaternion.identity, 0.75f * Mathf.Pow(1f - v, 1.4f));
            }
            foreach (Missile m in missilesOut)
            {
                Vector3 a = MissilePos(m, m.age), b = MissilePos(m, m.age + 0.6f), d = b - a;
                if (d.sqrMagnitude < 0.0001f) continue;
                Quaternion rot = Quaternion.AngleAxis(-Mathf.Atan2(d.z, d.x) * Mathf.Rad2Deg, Vector3.up);
                if (m.age > 2)
                {
                    float len = 3.4f * Rand.Range(0.85f, 1.15f);
                    Quaternion back = rot * Quaternion.AngleAxis(180f, Vector3.up);
                    ThunderhawkGfx.Quad(ThunderhawkGfx.Flame[Find.TickManager.TicksGame / 2 % 4], a + back * new Vector3(1.0f + len / 2f, 0f, 0f), under + 0.01f, len, 1.5f, back);
                }
                ThunderhawkGfx.Quad(MissileMat, a, under + 0.02f, 2.6f, 2.6f * 260f / 760f, rot);
            }
            foreach (Round q in rounds)
            {
                if (q.hidden) continue;
                float u0 = Mathf.Clamp01((q.age - q.lag) / q.flight), u1 = Mathf.Clamp01((q.age - q.lag + 0.4f) / q.flight);
                Vector3 a = Vector3.Lerp(q.from, q.to, u0), b = Vector3.Lerp(q.from, q.to, u1);
                Line(a, b, under + 0.03f, 0.2f, new Color(1f, 0.55f, 0.15f, 0.45f));
                Line(a, b, under + 0.04f, 0.085f, new Color(1f, 0.9f, 0.6f, 1f));
            }
            if (run == null) return;
            int t = run.t - Approach;
            int FlyTicks = Fly(run.kind);
            if (t >= FlyTicks + Out(run.kind)) return;
            if (t < -Approach) return;                               // still coming about, far out
            DrawCraft(PoseAt(run, t / (float)FlyTicks), run.dir, hull, Map, Storm, home != null && home.Spawned ? home.CraftThing : null);
            foreach (Round q in rounds) if (!q.hidden && q.age <= 1) DropLaunchFx.Quad(ThunderhawkGfx.Late(DropLaunchFx.Glow, 2), q.from, over, 1.1f, 1.1f, new Color(1f, 0.75f, 0.35f, 1f));
            if (charge > 0f) DropLaunchFx.Quad(ThunderhawkGfx.Late(DropLaunchFx.Glow, 2), chargeAt, over, 1.2f + 2.2f * charge, 1.2f + 2.2f * charge, new Color(1f, 0.25f, 0.2f, 1f));
            if (beam)
            {
                float ba = beamAlpha;
                Line(beamA, beamB, over + 0.01f, 2.1f, new Color(1f, 0.12f, 0.08f, 0.35f * ba));
                Line(beamA, beamB, over + 0.02f, 1.1f, new Color(1f, 0.25f, 0.18f, 0.7f * ba));
                Line(beamA, beamB, over + 0.03f, 0.5f, new Color(1f, 0.65f, 0.55f, ba));
                Line(beamA, beamB, over + 0.04f, 0.22f, new Color(1f, 0.98f, 0.95f, ba));
                DropLaunchFx.Quad(DropLaunchFx.Glow, beamA, over + 0.05f, 2.4f, 2.4f, new Color(1f, 0.45f, 0.3f, ba));
                DropLaunchFx.Quad(DropLaunchFx.Glow, beamB, over + 0.05f, 5f, 4f, new Color(1f, 0.5f, 0.25f, ba));
            }
        }

        /// <summary>The approved preview's fireball: a flash and shock ring, eleven lumps of fire that cool into rising smoke.</summary>
        static void DrawBoom(Boom b, float alt)
        {
            var rnd = new System.Random(b.seed);
            float R(float lo, float hi) { return lo + (hi - lo) * (float)rnd.NextDouble(); }
            float v = b.age / (float)BoomTicks, rr = b.r, z = 1f - b.age / 26f;
            if (b.age < 10)
            {
                float u = b.age / 10f, w = rr * (0.5f + 2f * u) * 2f;
                MeltdownFxArt.Quad(MeltdownFxArt.Ring, b.at, alt + 0.0015f, w, w * 0.7f, new Color(1f, 0.92f, 0.78f) * (0.6f * (1f - u)));
            }
            if (z > 0f) MeltdownFxArt.Quad(MeltdownFxArt.Additive, b.at, alt - 0.001f, rr * 6f, rr * 4.6f, new Color(1f, 0.5f, 0.16f) * (0.55f * z));      // light on the ground
            for (int i = 0; i < 11; i++)
            {
                float bx = R(-0.9f, 0.9f), bz = R(-0.7f, 0.7f), bs = R(0.4f, 0.85f), rot = R(0f, 360f), da = i * 0.0001f;
                float s = rr * bs * (0.45f + 0.85f * Mathf.Sqrt(v)) * 2.3f, g = 0.38f - 0.16f * v;
                Vector3 at = b.at + new Vector3(bx * rr * (1f + 1.5f * v), 0f, bz * rr * 0.7f + v * rr * 1.7f);
                MeltdownFxArt.Quad(MeltdownFxArt.Puff, at, alt + da, s, s * 0.9f, new Color(g, g * 0.95f, g * 0.88f, 0.65f * Mathf.Pow(1f - v, 1.3f)), rot + v * 30f);
                if (z <= 0f) continue;
                s = rr * bs * (0.5f + 0.45f * (1f - z)) * (0.4f + 0.6f * z) * 2.6f;
                at = b.at + new Vector3(bx * rr * 0.8f, 0f, bz * rr * 0.6f + (1f - z) * rr * 0.35f);
                MeltdownFxArt.Quad(MeltdownFxArt.Puff, at, alt + 0.0015f + da, s, s * 0.9f, new Color(1f, 0.46f, 0.1f, 0.9f * z), rot);
                MeltdownFxArt.Quad(MeltdownFxArt.Additive, at, alt + 0.0027f + da * 0.1f, s, s * 0.9f, new Color(1f, 0.8f, 0.45f) * (0.8f * z));
            }
        }

        static void DrawCraft(Pose p, Rot4 d, float hull, Map map, bool storm, Building_ThunderhawkCraft craft)
        {
            bool inside = KnightThunderhawk.Inside(map, p.pos);               // late pass: shadows, fog and the lighting stay under it, so it takes the sky's light itself
            float light = inside ? KnightThunderhawk.SkyLight(map) : 1f;
            float Size = storm ? StormbirdGfx.Size : ThunderhawkSupport.Size;
            Vector2[] NozW = storm ? StormbirdGfx.NozW : ThunderhawkSupport.NozW, NozS = storm ? StormbirdGfx.NozS : ThunderhawkSupport.NozS, NozN = storm ? StormbirdGfx.NozN : ThunderhawkSupport.NozN;
            Quaternion rot = Quaternion.AngleAxis(p.tilt, Vector3.up);
            bool mirror = d == Rot4.East;
            ThunderhawkGfx.Quad(storm ? StormbirdGfx.Shadow : ThunderhawkGfx.Shadow, p.ground + new Vector3(0.5f + p.height * 0.12f, 0f, 0f), AltitudeLayer.Shadows.AltitudeFor(), Size, d.IsHorizontal ? Size * 0.45f : Size * 0.6f,
                Quaternion.identity, Mathf.Lerp(0.42f, 0.2f, p.height / 21f), mirror ? MeshPool.GridPlaneFlip(Vector2.one) : null);
            Material mat = CraftPaint.Mat(craft, storm, d.IsHorizontal ? CraftPaint.West : d == Rot4.South ? CraftPaint.South : CraftPaint.North);
            if (inside) mat = ThunderhawkGfx.Late(mat);
            // two fainter copies behind it: speed
            for (int i = 2; i >= 0; i--)
                ThunderhawkGfx.Quad(mat, p.pos - Fwd(d) * (i * 0.55f), hull - i * 0.01f, Size, Size, rot, i == 0 ? 1f : 0.35f / i, mirror ? MeshPool.GridPlaneFlip(Vector2.one) : null, light);
            Quaternion dir = d == Rot4.West ? rot : d == Rot4.East ? rot * Quaternion.AngleAxis(180f, Vector3.up) : Quaternion.AngleAxis(d == Rot4.North ? 90f : -90f, Vector3.up);
            foreach (Vector2 n in d.IsHorizontal ? NozW : d == Rot4.South ? NozS : NozN)
            {
                float len = 5.6f * Rand.Range(0.9f, 1.1f);
                Material fm = ThunderhawkGfx.Flame[Find.TickManager.TicksGame / 3 % 4];
                if (inside) fm = ThunderhawkGfx.Late(fm, d == Rot4.South ? -1 : 1);
                ThunderhawkGfx.Quad(fm, At(p, d, n) + dir * new Vector3(len / 2f, 0f, 0f), d == Rot4.South ? hull - 0.05f : hull + 0.02f, len, 3.4f, dir);
            }
        }

        static void Line(Vector3 a, Vector3 b, float alt, float w, Color c)
        {
            Vector3 d = b - a; d.y = 0f;
            if (d.magnitude < 0.02f) return;
            mpb.SetColor(ShaderPropertyIDs.Color, c);
            Vector3 m = (a + b) / 2f;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(new Vector3(m.x, alt, m.z), Quaternion.LookRotation(d), new Vector3(w, 1f, d.magnitude)), ThunderhawkGfx.Late(ThunderhawkGfx.Tracer, 2), 0, null, 0, mpb);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref home, "home");
            Scribe_Values.Look(ref missiles, "missileStock", -1);
            if (Scribe.mode == LoadSaveMode.LoadingVars && missiles < 0)         // saves from before 2026-11-30 counted runs of six
            {
                int runs = 1;
                Scribe_Values.Look(ref runs, "missiles", 1);
                missiles = Mathf.Clamp(runs, 0, 1) * MissileStock;
            }
            Scribe_Values.Look(ref guns, "guns", GunRuns);
            Scribe_Values.Look(ref las, "las", LasRuns);
            Scribe_Values.Look(ref age, "supportAge", 0);
            Scribe_Values.Look(ref delay, "flightDelay", RecoveryOrder.FlightTicks);
            Scribe_Values.Look(ref leaving, "leaving", false);
        }

        // ------------------------------------------------------------------ choosing the target
        static Rot4 lastDir = Rot4.West;

        /// <summary>The ground an attack covers: half its length along the run and half its width.</summary>
        static void Extent(AttackKind k, int shots, out float half, out float wide)
        {
            half = IsGuns(k) ? GunHalf : LasHalf + 5f;
            wide = k == AttackKind.Broadside ? BroadHalfWide + 2f : k == AttackKind.Fan ? FanHalf(GunHalf) + 1f : k == AttackKind.Guns ? GunWide + 3f : IsMissile(k) ? 6f : 8f;
            if (!IsMissile(k)) return;
            half = k == AttackKind.Salvo ? 7f : (shots - 1) / 2f * (k == AttackKind.Focused ? FocusSpacing : k == AttackKind.Hail ? HailSpacing : MissileSpacing) + 5f;
            if (k == AttackKind.Salvo) wide = 7f;
            if (k == AttackKind.Hail) wide = HailSide + 5f;
        }

        static bool InZone(AttackKind k, IntVec3 c, Rot4 d, int shots, IntVec3 x)
        {
            float half, wide;
            Extent(k, shots, out half, out wide);
            Vector3 v = (x - c).ToVector3();
            float along = Vector3.Dot(v, Fwd(d)), side = Mathf.Abs(Vector3.Dot(v, Side(d)));
            return Mathf.Abs(along) <= half + 0.5f && side <= (k == AttackKind.Fan ? FanHalf(along) + 1f : wide) + 0.5f;
        }

        static List<IntVec3> Zone(AttackKind k, IntVec3 c, Rot4 d, Map map, int shots)
        {
            float half, wide;
            Extent(k, shots, out half, out wide);
            int hx = Mathf.RoundToInt(d.IsHorizontal ? half : wide), hz = Mathf.RoundToInt(d.IsHorizontal ? wide : half);
            IEnumerable<IntVec3> all = CellRect.FromLimits(c.x - hx, c.z - hz, c.x + hx, c.z + hz).ClipInsideMap(map).Cells;
            return k == AttackKind.Fan ? all.Where(x => InZone(k, c, d, shots, x)).ToList() : all.ToList();
        }

        static string NameOf(AttackKind k, int shots)
        {
            switch (k)
            {
                case AttackKind.Focused: return "Focused missiles (" + shots + ")";
                case AttackKind.Missiles: return "Missile long stick (" + shots + ")";
                case AttackKind.Guns: return "Gun run";
                case AttackKind.Broadside: return "Broadside (from one side, at random)";
                case AttackKind.Fan: return "Fan strafe";
                case AttackKind.Salvo: return "Dreadstrike salvo (" + shots + ")";
                case AttackKind.Hail: return "Dreadstrike hail (" + shots + ")";
                default: return "Dorsal lascannon";
            }
        }

        public void Target(AttackKind k)
        {
            Map map = Map;
            var tp = new TargetingParameters { canTargetLocations = true, canTargetPawns = false, canTargetBuildings = false, canTargetItems = false };
            Find.Targeter.BeginTargeting(tp,
                lt => Call(k, lt.Cell, lastDir),
                lt =>
                {
                    if (!lt.IsValid || !lt.Cell.InBounds(map)) return;
                    GenDraw.DrawFieldEdges(Zone(k, lt.Cell, lastDir, map, Shots(k)), Own(k, lt.Cell, lastDir, map) ? Color.red : new Color(1f, 0.75f, 0.2f));
                    Vector3 c = lt.Cell.ToVector3Shifted(), f = Fwd(lastDir) * 5f;
                    GenDraw.DrawLineBetween(c - f, c + f, SimpleColor.White);
                    GenDraw.DrawLineBetween(c + f, c + f * 0.6f + Side(lastDir) * 1.5f, SimpleColor.White);
                    GenDraw.DrawLineBetween(c + f, c + f * 0.6f - Side(lastDir) * 1.5f, SimpleColor.White);
                },
                lt => lt.IsValid && lt.Cell.InBounds(map) && !lt.Cell.Fogged(map), null, null, null, true,
                lt =>
                {
                    if (KeyBindingDefOf.Designator_RotateRight.KeyDownEvent) { lastDir.Rotate(RotationDirection.Clockwise); Event.current.Use(); }
                    else if (KeyBindingDefOf.Designator_RotateLeft.KeyDownEvent) { lastDir.Rotate(RotationDirection.Counterclockwise); Event.current.Use(); }
                    string s = NameOf(k, Shots(k)) + "\nTurn the run: " +
                               KeyBindingDefOf.Designator_RotateLeft.MainKeyLabel + " / " + KeyBindingDefOf.Designator_RotateRight.MainKeyLabel;
                    if (lt.IsValid && lt.Cell.InBounds(map) && Own(k, lt.Cell, lastDir, map)) s += "\nYOUR OWN PEOPLE ARE IN THE WAY";
                    Widgets.MouseAttachedLabel(s);
                });
        }

        bool Own(AttackKind k, IntVec3 c, Rot4 d, Map map)
        {
            int shots = Shots(k);
            foreach (Pawn p in map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer)) if (InZone(k, c, d, shots, p.Position)) return true;
            return false;
        }
    }

    /// <summary>Opens the vox panel while a Thunderhawk supports the map being looked at.</summary>
    public class MapComponent_ThunderhawkVox : MapComponent
    {
        public MapComponent_ThunderhawkVox(Map map) : base(map) { }
        public override void MapComponentUpdate()
        {
            if (Find.CurrentMap != map || Time.frameCount % 15 != 0) return;
            if (SupportUtil.On(map) != null && !Find.WindowStack.IsOpen<Window_Vox>()) Find.WindowStack.Add(new Window_Vox());
        }
    }

    public class Window_Vox : Window
    {
        static Vector2 pos = new Vector2(-1f, -1f);
        public override Vector2 InitialSize { get { return new Vector2(440f, 262f); } }
        protected override float Margin { get { return 0f; } }

        public Window_Vox()
        {
            layer = WindowLayer.GameUI; draggable = true; preventCameraMotion = false; absorbInputAroundWindow = false; closeOnCancel = false; closeOnAccept = false; closeOnClickedOutside = false;
            doCloseX = false; doCloseButton = false; doWindowBackground = false; drawShadow = false; focusWhenOpened = false; forcePause = false; soundAppear = SoundDefOf.CommsWindow_Open;
        }

        protected override void SetInitialSizeAndPosition()
        {
            Vector2 s = InitialSize;
            if (pos.x < 0f) pos = new Vector2(UI.screenWidth - s.x - 230f, 110f);
            windowRect = new Rect(Mathf.Clamp(pos.x, 0f, UI.screenWidth - s.x), Mathf.Clamp(pos.y, 0f, UI.screenHeight - s.y), s.x, s.y);
        }

        public override void WindowUpdate()
        {
            base.WindowUpdate();
            pos = windowRect.position;
            if (Find.CurrentMap == null || RimWorld.Planet.WorldRendererUtility.WorldSelected || SupportUtil.On(Find.CurrentMap) == null) Close(false);
        }

        public override void DoWindowContents(Rect r)
        {
            ThunderhawkSupport s = SupportUtil.On(Find.CurrentMap);
            if (s == null) return;
            // the case: dark metal, brass edge, green screen
            Widgets.DrawBoxSolid(r, new Color(0.17f, 0.155f, 0.14f));
            CogUI.Border(r, new Color(0.04f, 0.03f, 0.03f), 3f);
            Rect S = r.ContractedBy(10f);
            CogUI.Border(S.ExpandedBy(3f), new Color(0.59f, 0.48f, 0.27f), 2f);
            if (CogUI.crtBg != null) { GUI.DrawTexture(S, CogUI.crtBg, ScaleMode.StretchToFill); if (CogUI.crtOver != null) GUI.DrawTexture(S, CogUI.crtOver, ScaleMode.StretchToFill); }
            else Widgets.DrawBoxSolid(S, CogUI.INK);
            CogUI.Label(new Rect(S.x + 12f, S.y + 8f, S.width - 24f, 22f), "VOX-LINK // " + s.CraftName.ToUpperInvariant(), CogUI.G3, 17, true);
            int secs = s.TicksLeft / 60;
            string st = !s.OnStation ? "INBOUND  " + FlightTime.Say(s.ArrivesIn) : s.Leaving ? "RETURNING" : "ON STATION  " + secs / 60 + ":" + (secs % 60).ToString("00");
            CogUI.Label(new Rect(S.x + 12f, S.y + 34f, 180f, 20f), st, CogUI.G2, 13, false, TextAnchor.UpperLeft, false, true);
            Rect bar = new Rect(S.x + 190f, S.y + 36f, S.width - 204f, 14f);
            CogUI.Border(bar, CogUI.G2, 1f);
            if (s.OnStation) CogUI.Fill(new Rect(bar.x + 2f, bar.y + 2f, (bar.width - 4f) * s.LeftFraction, bar.height - 4f), s.LeftFraction < 0.2f ? CogUI.RED : CogUI.G2);
            if (s.Storm)
            {
                float w2 = (S.width - 24f - 8f) / 2f;
                Button(new Rect(S.x + 12f, S.y + 62f, w2, 62f), s, fan ? AttackKind.Fan : AttackKind.Broadside, "BOLTERS", fan
                    ? "Fan strafe: the turrets fire ahead, starting narrow and opening out, and the rear gun rakes the lane behind."
                    : "Broadside: it flies past beside the target and the turrets of one side pour fire into it. Which side is the pilot's choice.", fan ? "FAN STRAFE" : "BROADSIDE", () => fan = !fan);
                Button(new Rect(S.x + 12f + w2 + 8f, S.y + 62f, w2, 62f), s, hail ? AttackKind.Hail : AttackKind.Salvo, "MISSILES", hail
                    ? "Dreadstrike hail: all six missiles, spread wide, fired from long range."
                    : "Dreadstrike salvo: all six missiles on one spot, fired from long range.", hail ? "HAIL" : "SALVO", () => hail = !hail);
            }
            float w = (S.width - 24f - 16f) / 3f;
            if (!s.Storm) {
            Button(new Rect(S.x + 12f, S.y + 62f, w, 62f), s, focused ? AttackKind.Focused : AttackKind.Missiles, "MISSILES", focused
                ? "Focused: two Hellstrike missiles on one spot."
                : "Long stick: every missile left, fired from long range early in the dive, in a line 10 cells apart. The fewer are left, the shorter the line.", focused ? "FOCUSED" : "LONG STICK", () => focused = !focused);
            Button(new Rect(S.x + 12f + w + 8f, S.y + 62f, w, 62f), s, AttackKind.Guns, "GUNS", "The heavy bolters open up far back in the dive and tear up a long, wide lane; then the craft flies over it.");
            Button(new Rect(S.x + 12f + 2f * (w + 8f), S.y + 62f, w, 62f), s, AttackKind.Lascannon, "LASCANNON", "The dorsal lascannon: a steep swoop down, then ONE straight cannon shot - a very big strike.");
            }
            if (CogUI.Button(new Rect(S.x + 12f, S.y + 134f, S.width - 24f, 30f), "Return to ship") && s.OnStation && !s.Leaving && !s.Busy) s.ReturnHome("+++ Understood. Returning to ship. +++");
            CogUI.Label(new Rect(S.x + 12f, S.y + 176f, S.width - 24f, 44f), s.Reply, CogUI.G4, 14, false, TextAnchor.UpperLeft, true);
        }

        static bool focused, fan, hail;                                // the runs picked last

        static void Button(Rect r, ThunderhawkSupport s, AttackKind k, string label, string tip, string pattern = null, System.Action next = null)
        {
            int n = s.Ammo(k);
            bool ok = n > 0 && s.OnStation && !s.Leaving && !s.Busy && !Find.Targeter.IsTargeting;
            bool over = ok && Mouse.IsOver(r);
            CogUI.Fill(r, over ? CogUI.PANEL_SEL : CogUI.PANEL);
            CogUI.Border(r, over ? CogUI.G4 : ok ? CogUI.G2 : CogUI.G1, over ? 2f : 1f);
            bool pat = pattern != null;
            CogUI.Label(new Rect(r.x, r.y + (pat ? 1f : 8f), r.width, 24f), label, over ? CogUI.G4 : ok ? CogUI.G3 : CogUI.G1, 16, true, TextAnchor.MiddleCenter);
            if (pat)                                                    // the line that changes the pattern
            {
                Rect line = new Rect(r.x + 4f, r.y + 24f, r.width - 8f, 18f);
                bool on = Mouse.IsOver(line) && !Find.Targeter.IsTargeting;
                CogUI.Border(line, on ? CogUI.G4 : CogUI.G1, 1f);
                CogUI.Label(line, "< " + pattern + " >", on ? CogUI.G4 : CogUI.G2, 12, false, TextAnchor.MiddleCenter, false, true);
                TooltipHandler.TipRegion(line, "Click to change the run.");
                if (!Find.Targeter.IsTargeting && Widgets.ButtonInvisible(line)) { next(); SoundDefOf.Tick_Tiny.PlayOneShotOnCamera(); return; }
            }
            CogUI.Label(new Rect(r.x, r.y + (pat ? 42f : 34f), r.width, 20f), "x " + n, n > 0 ? CogUI.G2 : CogUI.RED, 13, false, TextAnchor.MiddleCenter);
            TooltipHandler.TipRegion(r, tip + "\n\nHits everything in its path, friend or foe.");
            if (ok && Widgets.ButtonInvisible(r)) s.Target(k);
        }
    }
}
