using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RustyCrowd
{
    // Grosse Belagerung (07.12., im Update-Video versprochen): Festung, davor Rammboecke mit Brennstoff, die auf die Mauern zu
    // geschoben werden und zuschlagen, dahinter Katapulte, die echte Geschosse in die Festung feuern, dazu Karren.
    // Dieser PC ist Besitzer von allem (schlimmster Fall: im echten Event verteilt sich das auf viele Angreifer).
    internal static class CrowdSiege2
    {
        public static string Info = "";
        public static long Shots, Pushes, Fueled;
        private static GameObject Find(System.Func<GameObject, bool> ok)
        {
            var s = ZNetScene.instance; if (s == null) return null;
            GameObject best = null;
            foreach (var g in s.m_prefabs) if (g != null && g.GetComponent<ZNetView>() != null && ok(g) && (best == null || g.name.Length < best.name.Length)) best = g;
            return best;
        }

        public static IEnumerator Run(Vector3 center, float half, int rams, int catapults, int carts, float shotEvery, float seconds)
        {
            Shots = 0; Pushes = 0; Fueled = 0;
            var ramPf = Find(g => g.GetComponent<SiegeMachine>() != null);
            var catPf = Find(g => g.GetComponent<Catapult>() != null);
            var cartPf = Find(g => g.GetComponent<Vagon>() != null && g.GetComponent<SiegeMachine>() == null);
            Info = "Ramme " + (ramPf ? ramPf.name : "-") + ", Katapult " + (catPf ? catPf.name : "-") + ", Karren " + (cartPf ? cartPf.name : "-");
            var ramL = new List<GameObject>(); var catL = new List<GameObject>(); var all = new List<GameObject>();
            float rr = half + 8f, cr = half + 32f;
            for (int k = 0; k < rams && ramPf != null; k++)
            {
                float a = k * (Mathf.PI * 2f / rams);
                var p = center + new Vector3(Mathf.Cos(a) * rr, 0f, Mathf.Sin(a) * rr); p.y = WorldGenerator.instance.GetHeight(p.x, p.z) + 0.6f;
                var rot = Quaternion.LookRotation(new Vector3(center.x - p.x, 0f, center.z - p.z));
                try { var go = Object.Instantiate(ramPf, p, rot); ramL.Add(go); all.Add(go); } catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Belagerung: " + e.Message); }
                if (k % 8 == 7) yield return null;
            }
            for (int k = 0; k < catapults && catPf != null; k++)
            {
                float a = k * (Mathf.PI * 2f / catapults) + 0.08f;
                var p = center + new Vector3(Mathf.Cos(a) * cr, 0f, Mathf.Sin(a) * cr); p.y = WorldGenerator.instance.GetHeight(p.x, p.z) + 0.6f;
                var rot = Quaternion.LookRotation(new Vector3(center.x - p.x, 0f, center.z - p.z));
                try { var go = Object.Instantiate(catPf, p, rot); catL.Add(go); all.Add(go); } catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Belagerung: " + e.Message); }
                if (k % 8 == 7) yield return null;
            }
            for (int k = 0; k < carts && cartPf != null; k++)
            {
                float a = k * 2.39996323f, r = cr + 6f + (k % 5) * 3f;
                var p = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r); p.y = WorldGenerator.instance.GetHeight(p.x, p.z) + 0.6f;
                try { all.Add(Object.Instantiate(cartPf, p, Quaternion.Euler(0f, k * 47 % 360, 0f))); } catch { }
                if (k % 8 == 7) yield return null;
            }
            CrowdPlugin.Log.LogInfo("Belagerung: " + Info + " | " + ramL.Count + " Rammen, " + catL.Count + " Katapulte, " + (all.Count - ramL.Count - catL.Count) + " Karren");
            yield return new WaitForSecondsRealtime(2f);
            int gen = CrowdPlay.TestGen;
            var rng = new System.Random(11);
            float t0 = Time.unscaledTime, nextPush = 0f, nextFuel = 0f, nextInfo = t0 + 20f;
            var nextShot = new float[catL.Count];
            for (int i = 0; i < nextShot.Length; i++) nextShot[i] = t0 + (float)rng.NextDouble() * shotEvery;
            while (Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                float now = Time.unscaledTime;
                if (now >= nextFuel)
                {
                    nextFuel = now + 5f;
                    foreach (var go in ramL)
                    {
                        if (go == null) continue;
                        var nv = go.GetComponent<ZNetView>(); var sm = go.GetComponent<Smelter>();
                        if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                        int mx = sm != null ? Mathf.Max(1, sm.m_maxFuel) : 10;
                        if (nv.GetZDO().GetFloat(ZDOVars.s_fuel) < mx * 0.5f) { nv.GetZDO().Set(ZDOVars.s_fuel, (float)mx); Fueled++; }
                    }
                }
                if (now >= nextPush)
                {
                    nextPush = now + 1f;
                    foreach (var go in ramL)
                    {
                        if (go == null) continue;
                        var rb = go.GetComponent<Rigidbody>(); var nv = go.GetComponent<ZNetView>();
                        if (rb == null || nv == null || !nv.IsOwner()) continue;
                        var dir = center - go.transform.position; dir.y = 0f;
                        if (dir.sqrMagnitude < 4f) continue;
                        rb.WakeUp(); rb.AddForce(dir.normalized * rb.mass * 2.5f, ForceMode.Impulse); Pushes++;
                    }
                }
                for (int i = 0; i < catL.Count; i++)
                {
                    if (now < nextShot[i]) continue;
                    nextShot[i] = now + shotEvery * (0.7f + 0.6f * (float)rng.NextDouble());
                    var go = catL[i]; if (go == null) continue;
                    var cat = go.GetComponent<Catapult>(); var nv = go.GetComponent<ZNetView>();
                    if (cat == null || cat.m_projectile == null || nv == null || !nv.IsOwner()) continue;
                    try
                    {
                        Vector3 sp = cat.m_shootPoint != null ? cat.m_shootPoint.position : go.transform.position + Vector3.up * 4f;
                        Vector3 tgt = center + new Vector3(((float)rng.NextDouble() - 0.5f) * half * 1.4f, 0f, ((float)rng.NextDouble() - 0.5f) * half * 1.4f);
                        tgt.y = WorldGenerator.instance.GetHeight(tgt.x, tgt.z) + 3f;
                        var pr = Object.Instantiate(cat.m_projectile, sp, Quaternion.identity);
                        float g = pr.m_gravity > 0.1f ? pr.m_gravity : 9.81f;
                        Vector3 flat = tgt - sp; float dy = flat.y; flat.y = 0f; float d = flat.magnitude;
                        // 45 Grad: v^2 = g d^2 / (d - dy)
                        float v2 = g * d * d / Mathf.Max(1f, d - dy);
                        float v = Mathf.Sqrt(Mathf.Max(1f, v2));
                        Vector3 vel = (flat.normalized + Vector3.up) .normalized * v;
                        var hit = new HitData();
                        var ammo = cat.m_defaultAmmo != null ? cat.m_defaultAmmo.m_itemData : null;
                        if (ammo != null) { hit.m_damage.Add(ammo.GetDamage()); hit.m_toolTier = (short)ammo.m_shared.m_toolTier; hit.m_pushForce = ammo.m_shared.m_attackForce; }
                        else { hit.m_damage.m_blunt = 200f; hit.m_damage.m_chop = 200f; hit.m_toolTier = 4; }
                        hit.m_hitType = HitData.HitType.Catapult;
                        pr.m_ttl = Mathf.Max(pr.m_ttl, 12f);
                        pr.Setup(null, vel, cat.m_hitNoise, hit, null, ammo);
                        Shots++;
                    }
                    catch (System.Exception e) { if (Shots < 3) CrowdPlugin.Log.LogWarning("Belagerung: Schuss: " + e.Message); }
                }
                if (now >= nextInfo)
                {
                    nextInfo += 20f;
                    int alive = 0; foreach (var go in all) if (go != null) alive++;
                    CrowdPlugin.Log.LogInfo("Belagerung: " + alive + " Fahrzeuge, " + Shots + " Schuesse, " + Pushes + " Stoesse, Brennstoff " + Fueled + "x, Bauteile " + CrowdBase.AliveCount());
                }
                yield return null;
            }
        }
    }
}
