using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LIK
{
    /// <summary>
    /// Where a flying craft hides what is under it (user 2026-12-01: "effect draw ontop the ship"): glows (candles, weapon lights) are drawn after the
    /// lighting, so they came out on top of the hull whatever their height. They ask here how much of them can still be seen.
    /// And its shadow on the ground: only where there is ground ("it also draws the shadow on the empty space below").
    /// </summary>
    public static class ShipCover
    {
        struct Cov { public Map map; public float x0, x1, z0, z1; }
        static readonly List<Cov> now = new List<Cov>(), last = new List<Cov>();
        static int frame = -1;

        static void Roll()
        {
            if (frame == Time.frameCount) return;
            last.Clear();
            if (frame == Time.frameCount - 1) last.AddRange(now);
            now.Clear();
            frame = Time.frameCount;
        }

        static void Rect(Map map, Vector3 p, float s, float a, float b, float z0, float z1)
        {
            now.Add(new Cov { map = map, x0 = p.x + Mathf.Min(a * s, b * s), x1 = p.x + Mathf.Max(a * s, b * s), z0 = p.z + z0, z1 = p.z + z1 });
        }

        public static void Add(Map map, Vector3 p, bool west, bool storm)
        {
            Roll();
            float s = west ? 1f : -1f;
            if (storm) { Rect(map, p, s, -10.2f, 11.6f, -3.4f, 4f); Rect(map, p, s, 2.5f, 8.5f, 3.5f, 5.4f); Rect(map, p, s, 3.8f, 8.8f, -7.9f, -3f); }
            else { Rect(map, p, s, -9.6f, 8.8f, -3.5f, 2.6f); Rect(map, p, s, -1.5f, 6.5f, 2f, 3.7f); Rect(map, p, s, -0.6f, 2.8f, -8.2f, -3f); }
        }

        /// <summary>1 = in the open, 0 = under a craft. w, h = size of the glow.</summary>
        public static float Seen(Map map, Vector3 c, float w, float h)
        {
            Roll();
            if ((now.Count == 0 && last.Count == 0) || map == null) return 1f;
            float a = 0f;
            foreach (Cov q in last.Count > 0 ? last : now)
            {
                if (q.map != map) continue;
                float ox = Mathf.Min(q.x1, c.x + w / 2f) - Mathf.Max(q.x0, c.x - w / 2f), oz = Mathf.Min(q.z1, c.z + h / 2f) - Mathf.Max(q.z0, c.z - h / 2f);
                if (ox > 0f && oz > 0f) a += ox * oz;
            }
            return 1f - Mathf.Clamp01(a / (w * h) * 3f);
        }

        public static bool Space(Map map, IntVec3 c)
        {
            if (!c.InBounds(map)) return true;
            TerrainDef t = c.GetTerrain(map);
            return t == null || t.defName == "Space";
        }

        // ---- a soft picture laid on the floor cell by cell, nothing over empty space
        static readonly Dictionary<int, Mesh> meshes = new Dictionary<int, Mesh>();
        static readonly List<Vector3> vs = new List<Vector3>();
        static readonly List<Vector2> uv = new List<Vector2>();
        static readonly List<int> tr = new List<int>();

        /// <summary>The mesh in world coordinates (y = 0), or null when nothing of it is over floor. 'key': one mesh per use.</summary>
        public static Mesh OnFloor(int key, Map map, Vector3 c, float w, float h, bool flip)
        {
            vs.Clear(); uv.Clear(); tr.Clear();
            float x0 = c.x - w / 2f, z0 = c.z - h / 2f;
            for (int x = Mathf.FloorToInt(x0); x < x0 + w; x++)
                for (int z = Mathf.FloorToInt(z0); z < z0 + h; z++)
                {
                    if (Space(map, new IntVec3(x, 0, z))) continue;
                    float a = Mathf.Max(x, x0), b = Mathf.Min(x + 1, x0 + w), d = Mathf.Max(z, z0), e = Mathf.Min(z + 1, z0 + h);
                    if (b <= a || e <= d) continue;
                    int n = vs.Count;
                    vs.Add(new Vector3(a, 0f, d)); vs.Add(new Vector3(a, 0f, e)); vs.Add(new Vector3(b, 0f, e)); vs.Add(new Vector3(b, 0f, d));
                    float ua = (a - x0) / w, ub = (b - x0) / w, va = (d - z0) / h, vb = (e - z0) / h;
                    if (flip) { ua = 1f - ua; ub = 1f - ub; }
                    uv.Add(new Vector2(ua, va)); uv.Add(new Vector2(ua, vb)); uv.Add(new Vector2(ub, vb)); uv.Add(new Vector2(ub, va));
                    tr.Add(n); tr.Add(n + 1); tr.Add(n + 2); tr.Add(n); tr.Add(n + 2); tr.Add(n + 3);
                }
            if (vs.Count == 0) return null;
            Mesh m;
            if (!meshes.TryGetValue(key, out m) || m == null) { if (meshes.Count > 40) meshes.Clear(); meshes[key] = m = new Mesh { name = "LIK_floor" }; }
            m.Clear();
            m.vertices = vs.ToArray(); m.uv = uv.ToArray(); m.triangles = tr.ToArray();
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }
    }
}
