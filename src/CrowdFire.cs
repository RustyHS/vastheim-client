using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace RustyCrowd
{
    // Szenario "Feuer" (Reddit r/valheim: "What happens if fire spread is enabled and 1000 players burn the forests"):
    // eine Holzstadt um dich, Glut faellt auf die Daecher, Valheims eigenes Feuer breitet sich aus (Glut -> Hausfeuer -> neue Glut).
    // Dieser PC ist Besitzer der Glut und der Feuer (wie der Spieler, der es anzuendet).
    internal static class CrowdFire
    {
        public static string Info = "";
        public static int Dropped, Fails;
        private static GameObject s_cinder;

        private static GameObject FindCinder()
        {
            var s = ZNetScene.instance;
            if (s == null) return null;
            if (s_cinder != null) return s_cinder;
            GameObject best = null;
            foreach (var g in s.m_prefabs)
            {
                if (g == null) continue;
                var c = g.GetComponent<Cinder>();
                if (c == null || g.GetComponent<ZNetView>() == null) continue;
                if (c.m_houseFirePrefab == null) continue;
                // die normale Glut bevorzugen (nicht Ashlands-Spezialvarianten)
                if (best == null || g.name.Length < best.name.Length) best = g;
            }
            s_cinder = best;
            return best;
        }

        public static IEnumerator Run(Vector3 center, float perSec, float radius, float seconds)
        {
            Dropped = 0; Fails = 0;
            var cinder = FindCinder();
            Info = "Glut " + (cinder != null ? cinder.name : "-") + (cinder != null ? ", Hausfeuer " + cinder.GetComponent<Cinder>().m_houseFirePrefab.name : "");
            CrowdPlugin.Log.LogInfo("Feuer: " + Info);
            if (cinder == null) yield break;
            try { EnvMan.instance.SetForceEnvironment("Clear"); } catch { }
            int gen = CrowdPlay.TestGen;
            float t0 = Time.unscaledTime, acc = 0f, nextInfo = t0 + 10f;
            var rng = new System.Random(77);
            int startPieces = CrowdBase.AliveCount();
            while (Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                // nur in den ersten 40 s anzuenden, danach soll sich das Feuer selbst ausbreiten
                if (Time.unscaledTime - t0 < 40f)
                {
                    acc += Time.unscaledDeltaTime * perSec;
                    while (acc >= 1f)
                    {
                        acc -= 1f;
                        try
                        {
                            float a = (float)(rng.NextDouble() * Math.PI * 2), r = radius * Mathf.Sqrt((float)rng.NextDouble());
                            Vector3 p = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                            p.y = WorldGenerator.instance.GetHeight(p.x, p.z) + 14f;
                            var go = UnityEngine.Object.Instantiate(cinder, p, Quaternion.identity);
                            var c = go.GetComponent<Cinder>();
                            if (c != null) c.Setup(new Vector3((float)rng.NextDouble() - 0.5f, -6f, (float)rng.NextDouble() - 0.5f), 4);
                            Dropped++;
                        }
                        catch (Exception e) { if (Fails++ < 3) CrowdPlugin.Log.LogWarning("Feuer: " + e.Message); }
                    }
                }
                if (Time.unscaledTime >= nextInfo)
                {
                    nextInfo += 10f;
                    CrowdPlugin.Log.LogInfo("Feuer: " + Stats(startPieces));
                }
                yield return null;
            }
            CrowdPlugin.Log.LogInfo("Feuer Ende: " + Stats(startPieces));
            try { EnvMan.instance.SetForceEnvironment(""); } catch { }
        }

        public static string Stats(int startPieces)
        {
            int fires = Fire.s_fires.Count, burning = 0;
            foreach (var f in Fire.s_fires) if (f != null) burning++;
            return string.Format(CultureInfo.InvariantCulture, "Glut abgeworfen {0}, Feuer gerade {1}, Bauteile {2} von {3}", Dropped, burning, CrowdBase.AliveCount(), startPieces);
        }
    }

    // Szenario "Portale" (Reddit: "what if someone else labels their portals 1,2,3,4?"): 300 Portale um dich, 200 davon heissen gleich.
    internal static class CrowdPortals
    {
        public static int Made;
        public static readonly List<GameObject> Spawned = new List<GameObject>();
        public static IEnumerator Build(Vector3 center, int count, int sameName, Action<string> status)
        {
            Made = 0;
            var s = ZNetScene.instance;
            GameObject portal = s != null ? s.GetPrefab("portal_wood") : null;
            if (portal == null) { status("Portal-Vorlage fehlt"); yield break; }
            int tagHash = "tag".GetStableHashCode();
            for (int k = 0; k < count; k++)
            {
                float a = k * 2.39996323f, r = 10f + 45f * Mathf.Sqrt((k + 0.5f) / count);
                Vector3 p = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                p.y = WorldGenerator.instance.GetHeight(p.x, p.z);
                try
                {
                    var go = UnityEngine.Object.Instantiate(portal, p, Quaternion.Euler(0f, k * 37 % 360, 0f));
                    var nv = go.GetComponent<ZNetView>();
                    if (nv != null && nv.GetZDO() != null) nv.GetZDO().Set(tagHash, k < sameName ? "1" : "p" + k);
                    Spawned.Add(go); Made++;
                }
                catch (Exception e) { CrowdPlugin.Log.LogWarning("Portale: " + e.Message); }
                if (k % 20 == 19) { status("Portale " + Made + "/" + count); yield return null; }
            }
            CrowdPlugin.Log.LogInfo("Portale: " + Made + " gebaut, " + Mathf.Min(sameName, Made) + " heissen \"1\"");
        }
        public static int Connected()
        {
            int n = 0;
            foreach (var g in Spawned)
            {
                if (g == null) continue;
                var nv = g.GetComponent<ZNetView>();
                if (nv != null && nv.GetZDO() != null && nv.GetZDO().GetConnectionZDOID(ZDOExtraData.ConnectionType.Portal) != ZDOID.None) n++;
            }
            return n;
        }
    }
}

namespace RustyCrowd
{
    // Szenario "Fahrzeuge" (Discord, Killowatt: "carts, battering rams, boats, catapults ... could cause a lot of stuttering"):
    // Karren, Rammboecke und Katapulte mitten in der Menge, die Karren und Rammen werden staendig angeschoben (Physik laeuft).
    // Dieser PC ist Besitzer aller Fahrzeuge.
    internal static class CrowdVehicles
    {
        public static string Info = "";
        public static readonly System.Collections.Generic.List<UnityEngine.GameObject> Spawned = new System.Collections.Generic.List<UnityEngine.GameObject>();
        private static UnityEngine.GameObject Find(System.Func<UnityEngine.GameObject, bool> ok)
        {
            var s = ZNetScene.instance;
            if (s == null) return null;
            UnityEngine.GameObject best = null;
            foreach (var g in s.m_prefabs)
                if (g != null && g.GetComponent<ZNetView>() != null && ok(g) && (best == null || g.name.Length < best.name.Length)) best = g;
            return best;
        }
        public static System.Collections.IEnumerator Run(UnityEngine.Vector3 center, int carts, int rams, int catapults, float seconds)
        {
            Spawned.Clear();
            var cart = Find(g => g.GetComponent<Vagon>() != null && g.GetComponent<SiegeMachine>() == null);
            var ram = Find(g => g.GetComponent<SiegeMachine>() != null);
            var cat = Find(g => g.GetComponent<Catapult>() != null);
            Info = "Karren " + (cart != null ? cart.name : "-") + ", Ramme " + (ram != null ? ram.name : "-") + ", Katapult " + (cat != null ? cat.name : "-");
            CrowdPlugin.Log.LogInfo("Fahrzeuge: " + Info);
            var list = new System.Collections.Generic.List<UnityEngine.GameObject>();
            for (int k = 0; k < carts; k++) list.Add(cart);
            for (int k = 0; k < rams; k++) list.Add(ram);
            for (int k = 0; k < catapults; k++) list.Add(cat);
            int n = list.Count, made = 0;
            for (int k = 0; k < n; k++)
            {
                if (list[k] == null) continue;
                float a = k * 2.39996323f, r = 12f + 38f * UnityEngine.Mathf.Sqrt((k + 0.5f) / n);
                var p = center + new UnityEngine.Vector3(UnityEngine.Mathf.Cos(a) * r, 0f, UnityEngine.Mathf.Sin(a) * r);
                p.y = WorldGenerator.instance.GetHeight(p.x, p.z) + 0.6f;
                try { Spawned.Add(UnityEngine.Object.Instantiate(list[k], p, UnityEngine.Quaternion.Euler(0f, k * 53 % 360, 0f))); made++; }
                catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Fahrzeuge: " + e.Message); }
                if (k % 10 == 9) yield return null;
            }
            CrowdPlugin.Log.LogInfo("Fahrzeuge: " + made + " stehen");
            int gen = CrowdPlay.TestGen;
            float t0 = UnityEngine.Time.unscaledTime, next = 0f, nextInfo = t0 + 20f;
            var rng = new System.Random(5);
            long pushes = 0;
            while (UnityEngine.Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                if (UnityEngine.Time.unscaledTime >= next)
                {
                    next = UnityEngine.Time.unscaledTime + 0.5f;
                    foreach (var go in Spawned)
                    {
                        if (go == null || rng.NextDouble() > 0.35) continue;
                        if (go.GetComponent<Catapult>() != null) continue;
                        var rb = go.GetComponent<UnityEngine.Rigidbody>();
                        var nv = go.GetComponent<ZNetView>();
                        if (rb == null || nv == null || !nv.IsOwner()) continue;
                        var dir = UnityEngine.Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f) * UnityEngine.Vector3.forward;
                        rb.WakeUp(); rb.AddForce(dir * rb.mass * 6f, UnityEngine.ForceMode.Impulse); pushes++;
                    }
                }
                if (UnityEngine.Time.unscaledTime >= nextInfo)
                {
                    nextInfo += 20f;
                    int alive = 0; foreach (var go in Spawned) if (go != null) alive++;
                    CrowdPlugin.Log.LogInfo("Fahrzeuge: " + alive + " da, " + pushes + " mal angeschoben");
                }
                yield return null;
            }
        }
    }

    // Seeschlacht (Discord Poppy): eigene Schiffe in der Menge, Sturm, Schiffe werden nach und nach zerstoert (Wrackteile/Beute),
    // dazu kreisen Bot-Schiffe mit Besatzung (Server-Bots) und Geschosse fliegen (CrowdMagic)
    internal static class CrowdNaval
    {
        public static string Info = "";
        public static readonly System.Collections.Generic.List<UnityEngine.GameObject> Spawned = new System.Collections.Generic.List<UnityEngine.GameObject>();
        public static System.Collections.IEnumerator Run(UnityEngine.Vector3 center, int ships, float breakEvery, float seconds)
        {
            Spawned.Clear();
            var s = ZNetScene.instance;
            var kinds = new System.Collections.Generic.List<UnityEngine.GameObject>();
            foreach (var nm in new[] { "Karve", "VikingShip", "Raft" })
            { var g = s != null ? s.GetPrefab(nm) : null; if (g != null && g.GetComponent<Ship>() != null) kinds.Add(g); }
            Info = "Schiffe: " + string.Join(", ", kinds.ConvertAll(g => g.name).ToArray());
            CrowdPlugin.Log.LogInfo("Seeschlacht: " + Info);
            if (kinds.Count == 0) yield break;
            try { EnvMan.instance.SetForceEnvironment("ThunderStorm"); } catch { }
            int made = 0;
            for (int k = 0; k < ships; k++)
            {
                float a = k * 2.39996323f, r = 14f + 40f * UnityEngine.Mathf.Sqrt((k + 0.5f) / ships);
                var p = center + new UnityEngine.Vector3(UnityEngine.Mathf.Cos(a) * r, 0f, UnityEngine.Mathf.Sin(a) * r);
                p.y = UnityEngine.Mathf.Max(WorldGenerator.instance.GetHeight(p.x, p.z), ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f) + 1f;
                try { Spawned.Add(UnityEngine.Object.Instantiate(kinds[k % kinds.Count], p, UnityEngine.Quaternion.Euler(0f, k * 47 % 360, 0f))); made++; }
                catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Seeschlacht: " + e.Message); }
                if (k % 5 == 4) yield return null;
            }
            CrowdPlugin.Log.LogInfo("Seeschlacht: " + made + " Schiffe liegen");
            int gen = CrowdPlay.TestGen, broken = 0;
            long pushes = 0;
            float t0 = UnityEngine.Time.unscaledTime, next = 0f, nextBreak = t0 + 10f, nextInfo = t0 + 20f;
            var rng = new System.Random(9);
            while (UnityEngine.Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                float now = UnityEngine.Time.unscaledTime;
                if (now >= next)
                {
                    next = now + 0.5f;
                    foreach (var go in Spawned)
                    {
                        if (go == null || rng.NextDouble() > 0.3) continue;
                        var rb = go.GetComponent<UnityEngine.Rigidbody>(); var nv = go.GetComponent<ZNetView>();
                        if (rb == null || nv == null || !nv.IsOwner()) continue;
                        var dir = UnityEngine.Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f) * UnityEngine.Vector3.forward;
                        rb.WakeUp(); rb.AddForce(dir * rb.mass * 3f, UnityEngine.ForceMode.Impulse); pushes++;
                    }
                }
                if (now >= nextBreak)
                {
                    nextBreak = now + breakEvery;
                    for (int tries = 0; tries < 10; tries++)
                    {
                        var go = Spawned[rng.Next(Spawned.Count)];
                        if (go == null) continue;
                        var w = go.GetComponent<WearNTear>();
                        if (w == null) continue;
                        try { w.Remove(false); broken++; } catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Seeschlacht: " + e.Message); }
                        break;
                    }
                }
                if (now >= nextInfo)
                {
                    nextInfo += 20f;
                    int alive = 0; foreach (var go in Spawned) if (go != null) alive++;
                    CrowdPlugin.Log.LogInfo("Seeschlacht: " + alive + " Schiffe schwimmen, " + broken + " zerbrochen, " + pushes + " mal angeschoben");
                }
                yield return null;
            }
            try { EnvMan.instance.SetForceEnvironment(""); } catch { }
        }
    }
}
