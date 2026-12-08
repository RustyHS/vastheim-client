using System;
using System.Collections.Generic;
using UnityEngine;

namespace RustyCrowd
{
    // Szenen fuer den Spieltest: passenden Ort suchen (freier Huegel / flache Wiese) und Baeume/Steine wegraeumen,
    // damit man die Bots auch sieht und nicht mitten im Wald steht.
    public static class CrowdScenes
    {
        private static float H(float x, float z) => WorldGenerator.instance.GetHeight(x, z);
        public static int LastCleared;
        private const float Water = 31.5f;

        // ---------------------------------------------------------------- Huegel fuer die Horde
        // Gute Stelle: Wiese, freie Sicht bis zur Kuppe ~200 m vor einem, kein Wasser im Laufweg
        private static float HillScore(Vector3 at, float yaw)
        {
            Vector3 d = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            Vector3 r = new Vector3(d.z, 0f, -d.x);
            float ground = H(at.x, at.z);
            if (ground < 33f) return -999f;
            float eye = ground + 1.8f;
            int vis = 0, n = 0;
            for (float dist = 30f; dist <= 230f; dist += 10f)
            {
                Vector3 q = at + d * dist;
                float th = H(q.x, q.z) + 1.0f;
                bool ok = true;
                for (float t = 10f; t < dist - 5f; t += 10f)
                {
                    Vector3 m = at + d * t;
                    float line = eye + (th - eye) * (t / dist);
                    if (H(m.x, m.z) > line - 0.3f) { ok = false; break; }
                }
                n++; if (ok) vis++;
            }
            float bad = 0f;
            for (float dist = 0f; dist <= 260f; dist += 26f)
                for (float lat = -60f; lat <= 60f; lat += 30f)
                {
                    Vector3 q = at + d * dist + r * lat;
                    if (H(q.x, q.z) < Water) bad += 1f;
                    if (WorldGenerator.instance.GetBiome(q.x, q.z) != Heightmap.Biome.Meadows) bad += 0.5f;
                }
            Vector3 c = at + d * 200f;
            float crest = H(c.x, c.z);
            // leicht ansteigend zur Kuppe = die Horde "kommt ueber den Huegel"
            return (float)vis / n * 30f + Mathf.Clamp(crest - ground, -6f, 12f) * 0.8f - bad * 3f;
        }

        public static bool FindHill(Vector3 start, out Vector3 pos, out float yaw)
        {
            pos = start; yaw = 0f;
            if (WorldGenerator.instance == null) return false;
            float best = float.MinValue;
            for (float dx = -600f; dx <= 600f; dx += 50f)
                for (float dz = -600f; dz <= 600f; dz += 50f)
                {
                    Vector3 at = start + new Vector3(dx, 0f, dz);
                    if (WorldGenerator.instance.GetBiome(at.x, at.z) != Heightmap.Biome.Meadows) continue;
                    for (int a = 0; a < 360; a += 20)
                    {
                        float sc = HillScore(at, a) - new Vector2(dx, dz).magnitude * 0.004f;
                        if (sc > best) { best = sc; pos = at; yaw = a; }
                    }
                }
            pos.y = H(pos.x, pos.z);
            return best > 0f;
        }

        // ---------------------------------------------------------------- flache Wiese (Schlacht, Mobs, Bauen)
        private static float FlatScore(Vector3 at, float radius)
        {
            float g = H(at.x, at.z);
            if (g < 33f) return -999f;
            float var = 0f, bad = 0f;
            for (float rr = radius * 0.33f; rr <= radius + 0.1f; rr += radius * 0.33f)
                for (int a = 0; a < 360; a += 30)
                {
                    Vector3 q = at + Quaternion.Euler(0f, a, 0f) * Vector3.forward * rr;
                    float h = H(q.x, q.z);
                    var += Mathf.Abs(h - g);
                    if (h < Water) bad += 2f;
                    if (WorldGenerator.instance.GetBiome(q.x, q.z) != Heightmap.Biome.Meadows) bad += 1f;
                }
            return -var * 0.5f - bad * 3f;
        }

        public static bool FindFlat(Vector3 start, float radius, out Vector3 pos)
        {
            pos = start;
            if (WorldGenerator.instance == null) return false;
            float best = float.MinValue;
            for (float dx = -500f; dx <= 500f; dx += 40f)
                for (float dz = -500f; dz <= 500f; dz += 40f)
                {
                    Vector3 at = start + new Vector3(dx, 0f, dz);
                    if (WorldGenerator.instance.GetBiome(at.x, at.z) != Heightmap.Biome.Meadows) continue;
                    float sc = FlatScore(at, radius) - new Vector2(dx, dz).magnitude * 0.01f;
                    if (sc > best) { best = sc; pos = at; }
                }
            pos.y = H(pos.x, pos.z);
            return best > -50f;
        }

        // ---------------------------------------------------------------- offenes Wasser (Seeschlacht)
        // Naechste Stelle, an der im Umkreis "radius" ueberall mindestens ~4 m tiefes Wasser ist (Schiffe schwimmen, Bots am Grund sieht man nicht)
        public static bool FindWater(Vector3 start, float radius, out Vector3 pos)
        {
            pos = start;
            if (WorldGenerator.instance == null) return false;
            float best = float.MaxValue;
            for (float dx = -2000f; dx <= 2000f; dx += 50f)
                for (float dz = -2000f; dz <= 2000f; dz += 50f)
                {
                    float dist = new Vector2(dx, dz).magnitude;
                    if (dist >= best) continue;
                    Vector3 at = start + new Vector3(dx, 0f, dz);
                    if (H(at.x, at.z) > 25f) continue;
                    bool ok = true;
                    for (int k = 0; k < 12 && ok; k++)
                    {
                        float a = k * 0.5236f;
                        if (H(at.x + Mathf.Cos(a) * radius, at.z + Mathf.Sin(a) * radius) > 26.5f) ok = false;
                        else if (H(at.x + Mathf.Cos(a) * radius * 0.5f, at.z + Mathf.Sin(a) * radius * 0.5f) > 26.5f) ok = false;
                    }
                    if (!ok) continue;
                    best = dist; pos = at;
                }
            pos.y = 30f;
            return best < float.MaxValue;
        }

        // ---------------------------------------------------------------- Baeume/Steine wegraeumen
        private static readonly Dictionary<int, bool> s_clearable = new Dictionary<int, bool>();
        private static readonly List<ZDO> s_tmp = new List<ZDO>();
        private static readonly int s_botWall = "woodwall".GetStableHashCode();

        private static bool Clearable(int prefabHash)
        {
            if (s_clearable.TryGetValue(prefabHash, out bool ok)) return ok;
            ok = false;
            var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabHash) : null;
            if (pf != null && pf.GetComponent<Piece>() == null && pf.GetComponent<Character>() == null && pf.GetComponent<Container>() == null)
                ok = pf.GetComponent<TreeBase>() != null || pf.GetComponent<TreeLog>() != null || pf.GetComponent<MineRock>() != null
                  || pf.GetComponent<MineRock5>() != null || pf.GetComponent<Destructible>() != null
                  || pf.GetComponent<ItemDrop>() != null;      // Beute vom letzten Kampf (Holz, Trophaeen, Gedaerme ...)
            s_clearable[prefabHash] = ok;
            return ok;
        }

        // Rechteck: von "back" hinter dem Spieler bis "front" vor ihm, "halfWidth" nach links und rechts
        public static int ClearRect(Vector3 center, float yaw, float back, float front, float halfWidth)
        {
            var man = ZDOMan.instance; var scene = ZNetScene.instance;
            if (man == null || scene == null) return 0;
            Vector3 d = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            Vector3 r = new Vector3(d.z, 0f, -d.x);
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (var f in new[] { -back, front })
                foreach (var s in new[] { -halfWidth, halfWidth })
                {
                    Vector3 c = center + d * f + r * s;
                    minX = Mathf.Min(minX, c.x); maxX = Mathf.Max(maxX, c.x); minZ = Mathf.Min(minZ, c.z); maxZ = Mathf.Max(maxZ, c.z);
                }
            var z0 = ZoneSystem.GetZone(new Vector3(minX, 0f, minZ));
            var z1 = ZoneSystem.GetZone(new Vector3(maxX, 0f, maxZ));
            long me = ZDOMan.GetSessionID();
            long myId = Game.instance != null && Game.instance.GetPlayerProfile() != null ? Game.instance.GetPlayerProfile().GetPlayerID() : -1L;
            int n = 0, seen = 0, inRect = 0;
            var other = new Dictionary<string, int>();
            for (int zx = z0.x; zx <= z1.x; zx++)
                for (int zy = z0.y; zy <= z1.y; zy++)
                {
                    s_tmp.Clear();
                    man.FindSectorObjects(new Vector2s(zx, zy), new SimulationDistance(0, 0), s_tmp);
                    foreach (var z in s_tmp)
                    {
                        if (z == null || !z.IsValid()) continue;
                        seen++;
                        Vector3 v = z.GetPosition() - center;
                        float fwd = v.x * d.x + v.z * d.z, side = v.x * r.x + v.z * r.z;
                        if (fwd < -back || fwd > front || Mathf.Abs(side) > halfWidth) continue;
                        inRect++;
                        // Bauteile der Bots (woodwall, Erbauer = Bot) stehen sonst als Labyrinth im Bild; eigene Bauten bleiben
                        // 07.12.: Erbauer 0 = vom Test selbst gesetzte Haeuser (CrowdBase.Build setzt keinen Erbauer) - die bleiben stehen.
                        // Vorher wurden sie als Bot-Waende geloescht: in allen Basis-Tests fehlten im Umkreis 70 m die Waende (nur Boden + Dach).
                        long cre = z.GetLong(ZDOVars.s_creator, 0L);
                        bool botPiece = z.GetPrefab() == s_botWall && cre != 0L && cre != myId;
                        if (!botPiece && !Clearable(z.GetPrefab()))
                        {
                            if (Debug && other.Count < 400)
                            {
                                var pf = scene.GetPrefab(z.GetPrefab());
                                string nm = pf != null ? pf.name : z.GetPrefab().ToString();
                                other.TryGetValue(nm, out int c); other[nm] = c + 1;
                            }
                            continue;
                        }
                        try
                        {
                            var nv = scene.FindInstance(z);
                            if (nv != null) { nv.ClaimOwnership(); scene.Destroy(nv.gameObject); }
                            else { z.SetOwner(me); man.DestroyZDO(z); }
                            n++;
                        }
                        catch (Exception e) { CrowdPlugin.Log.LogWarning("Szene: wegraeumen: " + e.Message); }
                    }
                }
            if (Debug)
            {
                var sb = new System.Text.StringBuilder("Szene: wegraeumen Zonen " + z0 + ".." + z1 + ", Objekte " + seen + ", im Bereich " + inRect + ", weg " + n + ", Rest:");
                foreach (var kv in other) if (kv.Value >= 2) sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
                CrowdPlugin.Log.LogInfo(sb.ToString());
            }
            return n;
        }
        public static bool Debug = true;

        // Von Bots erzeugte Welt-Objekte (Erkunden-Test legt pro neuer Zone 300 Baeume/Steine an, frueher wild gemischt:
        // "ueberall Felsen"). Bot-Objekte erkennt man an der Kennung (Sitzungsnummern der Bots liegen ab 7300000000000000).
        public static bool IsBotUid(long uid) => uid >= 7300000000000000L && uid < 7300000000000000L + 5000000000L;
        public static int ClearBotJunk(Vector3 center, float radius)
        {
            var man = ZDOMan.instance; var scene = ZNetScene.instance;
            if (man == null || scene == null) return 0;
            var z0 = ZoneSystem.GetZone(center - new Vector3(radius, 0f, radius));
            var z1 = ZoneSystem.GetZone(center + new Vector3(radius, 0f, radius));
            long me = ZDOMan.GetSessionID();
            int n = 0; float r2 = radius * radius;
            for (int zx = z0.x; zx <= z1.x; zx++)
                for (int zy = z0.y; zy <= z1.y; zy++)
                {
                    s_tmp.Clear();
                    man.FindSectorObjects(new Vector2s(zx, zy), new SimulationDistance(0, 0), s_tmp);
                    foreach (var z in s_tmp)
                    {
                        if (z == null || !z.IsValid() || !IsBotUid(z.m_uid.UserID)) continue;
                        int pf = z.GetPrefab();
                        if (pf != s_botWall && !Clearable(pf)) continue;      // Bot-Spieler und Lox bleiben (sind Characters)
                        Vector3 v = z.GetPosition() - center;
                        if (v.x * v.x + v.z * v.z > r2) continue;
                        try
                        {
                            var nv = scene.FindInstance(z);
                            if (nv != null) { nv.ClaimOwnership(); scene.Destroy(nv.gameObject); }
                            else { z.SetOwner(me); man.DestroyZDO(z); }
                            n++;
                        }
                        catch { }
                    }
                }
            if (Debug) CrowdPlugin.Log.LogInfo("Szene: Bot-Objekte weg im Umkreis " + radius.ToString("0") + " m: " + n);
            return n;
        }

        public static int ClearCircle(Vector3 center, float radius) => ClearRect(center, 0f, radius, radius, radius);

        // ---------------------------------------------------------------- Regression: Platz komplett zuruecksetzen (-crowd_reset 1)
        // Raeumt ALLES weg, was ein frueherer Test hinterlassen hat: Bauteile (auch eigene), Tiere/Monster/Beschwoerungen (keine Spieler),
        // Truhen, Grabsteine, Beute, Pflanzen, Fahrzeuge, Glut. Gelaende, Orte und Spieler bleiben. Nur fuer Testlaeufe gedacht.
        private static readonly Dictionary<int, bool> s_resettable = new Dictionary<int, bool>();
        private static bool Resettable(int prefabHash)
        {
            if (s_resettable.TryGetValue(prefabHash, out bool ok)) return ok;
            ok = false;
            var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabHash) : null;
            if (pf != null && pf.GetComponent<Player>() == null)
                ok = pf.GetComponent<Piece>() != null || pf.GetComponent<Character>() != null || pf.GetComponent<Container>() != null
                  || pf.GetComponent<ItemDrop>() != null || pf.GetComponent<Plant>() != null || pf.GetComponent<Ragdoll>() != null
                  || pf.GetComponent<TombStone>() != null || pf.GetComponent<Projectile>() != null || pf.GetComponent<Cinder>() != null
                  || pf.GetComponent<CinderSpawner>() != null || pf.GetComponent<TreeLog>() != null;
            s_resettable[prefabHash] = ok;
            return ok;
        }
        public static int ResetArea(Vector3 center, float radius, int max)
        {
            var man = ZDOMan.instance; var scene = ZNetScene.instance;
            if (man == null || scene == null) return 0;
            var z0 = ZoneSystem.GetZone(center - new Vector3(radius, 0f, radius));
            var z1 = ZoneSystem.GetZone(center + new Vector3(radius, 0f, radius));
            long me = ZDOMan.GetSessionID();
            float r2 = radius * radius;
            int n = 0;
            for (int zx = z0.x; zx <= z1.x && n < max; zx++)
                for (int zy = z0.y; zy <= z1.y && n < max; zy++)
                {
                    s_tmp.Clear();
                    man.FindSectorObjects(new Vector2s(zx, zy), new SimulationDistance(0, 0), s_tmp);
                    foreach (var z in s_tmp)
                    {
                        if (n >= max) break;
                        if (z == null || !z.IsValid()) continue;
                        Vector3 v = z.GetPosition() - center; v.y = 0f;
                        if (v.sqrMagnitude > r2 || !Resettable(z.GetPrefab())) continue;
                        try
                        {
                            var nv = scene.FindInstance(z);
                            if (nv != null) { nv.ClaimOwnership(); scene.Destroy(nv.gameObject); }
                            else { z.SetOwner(me); man.DestroyZDO(z); }
                            n++;
                        }
                        catch (Exception) { }
                    }
                }
            return n;
        }
    }
}
