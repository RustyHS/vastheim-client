using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Grosse Basen (Reddit-Hinweis: "ab ~10.000 Bauteilen wurde unser 60er-Server unspielbar").
    // Valheims WearNTearUpdater:
    //  - einmal pro Runde laeuft er in EINEM Frame ueber ALLE geladenen Bauteile (UpdateCover + Ashlands-Material);
    //    bei Regen macht UpdateCover fuer jedes Teil ohne Dach einen Raycast -> Spitzen, die mit der Bauteil-Zahl wachsen
    //  - dazu bis zu 100 UpdateWear pro Frame (Stuetz-Berechnung mit Physik-Abfragen) fuer den Besitzer der Gegend
    // Hier: Messung + Test-Basis bauen/abreissen + (optional, -crowd_wntslice 1) Entlastung:
    //  - der "alle auf einmal"-Durchgang wird auf mehrere Frames verteilt (Zeitbudget)
    //  - UpdateWear bekommt ein Zeitbudget statt fester Stueckzahl
    internal static class CrowdBase
    {
        public static bool Slice;
        public static float CoverBudgetMs = 0.5f, WearBudgetMs = 1.5f;

        // ---- Einsturz/Raid: Effekte und Truemmer begrenzen (-crowd_destroycap 1) ----
        // Gemessen: jedes zerstoerte Bauteil kostet ~4,5 ms (Effekt-Objekte, Truemmer mit Physik fuer ALLE in der Naehe, Beute).
        // Beute bleibt (Spielmechanik), aber Effekte nur fuer die ersten paar pro Frame und Truemmer nur nah und begrenzt.
        public static bool DestroyCap;
        public static int FxPerFrame = 3; public static float FxPerSec = 40f;
        private static float s_fxTokens = 40f, s_fxLast;
        public static float FragPerSec = 15f, FragNear = 35f;
        private static int s_fxFrame = -1, s_fxCount;
        private static float s_fragTokens = 15f, s_fragLast;
        public static long FxSkipped, FragSkipped, FragDone, Destroys;

        // ---- Messung ----
        private static readonly Stopwatch s_sw = new Stopwatch();
        private static readonly Stopwatch s_sub = new Stopwatch();
        public static double MsSum, MsMax, CycleMsMax; public static int Frames, Over5, Over16, Cycles;
        public static long WearDone; public static double WearMs;
        private static double s_wearAvgMs = 0.02;
        private static bool s_cycleFrame;
        private static int s_upfBefore, s_idxBefore;

        private static AccessTools.FieldRef<WearNTearUpdater, float> f_sleepUntil, f_sleepUntilNext;
        private static AccessTools.FieldRef<WearNTearUpdater, int> f_index, f_upf;
        private static int s_texId;

        // verteilter Durchgang
        private static int s_cursor, s_passCount; private static float s_passDt;
        public static int PassesDone; public static float PassStart, PassLenMax;

        public static void Init(Harmony h)
        {
            Slice = CrowdBench.Arg("-crowd_wntslice", "1") != "0";
            CoverBudgetMs = float.Parse(CrowdBench.Arg("-crowd_wntcover", "0.5"), CultureInfo.InvariantCulture);
            WearBudgetMs = float.Parse(CrowdBench.Arg("-crowd_wntbudget", "1.5"), CultureInfo.InvariantCulture);
            try
            {
                f_sleepUntil = AccessTools.FieldRefAccess<WearNTearUpdater, float>("m_sleepUntil");
                f_sleepUntilNext = AccessTools.FieldRefAccess<WearNTearUpdater, float>("m_sleepUntilNext");
                f_index = AccessTools.FieldRefAccess<WearNTearUpdater, int>("m_index");
                f_upf = AccessTools.FieldRefAccess<WearNTearUpdater, int>("m_updatesPerFrame");
                s_texId = (int)AccessTools.Field(typeof(WearNTearUpdater), "s_ashlandsWearTexture").GetValue(null);
                var m = AccessTools.Method(typeof(WearNTearUpdater), "UpdateWearNTear");
                h.Patch(m, prefix: new HarmonyMethod(typeof(CrowdBase), nameof(Pre)) { priority = Priority.First },
                           postfix: new HarmonyMethod(typeof(CrowdBase), nameof(Post)) { priority = Priority.Last });
                DestroyCap = CrowdBench.Arg("-crowd_destroycap", "1") != "0";
                FxPerFrame = int.Parse(CrowdBench.Arg("-crowd_fxframe", "3"));
                FxPerSec = float.Parse(CrowdBench.Arg("-crowd_fxsec", "40"), CultureInfo.InvariantCulture);
                FragPerSec = float.Parse(CrowdBench.Arg("-crowd_fragsec", "15"), CultureInfo.InvariantCulture);
                var md = AccessTools.Method(typeof(WearNTear), "Destroy");
                h.Patch(md, prefix: new HarmonyMethod(typeof(CrowdBase), nameof(DPre)), postfix: new HarmonyMethod(typeof(CrowdBase), nameof(DPost)));
                h.Patch(AccessTools.Method(typeof(WearNTear), "RPC_Damage"), prefix: new HarmonyMethod(typeof(CrowdBase), nameof(HPre)), postfix: new HarmonyMethod(typeof(CrowdBase), nameof(DPost)));
                h.Patch(AccessTools.Method(typeof(EffectList), "Create"), prefix: new HarmonyMethod(typeof(CrowdBase), nameof(FxPre)));
                h.Patch(AccessTools.Method(typeof(WearNTear), "RPC_CreateFragments"), prefix: new HarmonyMethod(typeof(CrowdBase), nameof(FragPre)));
                CrowdPlugin.Log.LogInfo("Bauteile: Einsturz-Begrenzung " + (DestroyCap ? "AN (" + FxPerFrame + " Effekte/Frame, Truemmer " + FragPerSec + "/s bis " + FragNear + " m)" : "aus"));
                AutoShadowDist = float.Parse(CrowdBench.Arg("-crowd_pieceshadow", CrowdPlugin.LowEnd ? "25" : "40"), CultureInfo.InvariantCulture);
                AutoShadowMinPieces = int.Parse(CrowdBench.Arg("-crowd_pieceshadowmin", CrowdPlugin.LowEnd ? "5000" : "12000"));
                ZnsThrottle = CrowdBench.Arg("-crowd_znsthrottle", "1") != "0";
                ZnsRemoveEvery = int.Parse(CrowdBench.Arg("-crowd_znsremove", "4"));
                CrowdLod.MatFix = CrowdBench.Arg("-crowd_matfix", "1") != "0";
                f_near = AccessTools.FieldRefAccess<ZNetScene, List<ZDO>>("m_tempCurrentObjects");
                f_distant = AccessTools.FieldRefAccess<ZNetScene, List<ZDO>>("m_tempCurrentDistantObjects");
                d_create = AccessTools.MethodDelegate<Action<ZNetScene, List<ZDO>, List<ZDO>>>(AccessTools.Method(typeof(ZNetScene), "CreateObjects"));
                d_sorted = AccessTools.MethodDelegate<CreateDel>(AccessTools.Method(typeof(ZNetScene), "CreateObjectsSorted"));
                d_distant = AccessTools.MethodDelegate<CreateDel>(AccessTools.Method(typeof(ZNetScene), "CreateDistantObjects"));
                d_inLoading = AccessTools.MethodDelegate<Func<ZNetScene, bool>>(AccessTools.Method(typeof(ZNetScene), "InLoadingScreen"));
                d_remove = AccessTools.MethodDelegate<Action<ZNetScene, List<ZDO>, List<ZDO>>>(AccessTools.Method(typeof(ZNetScene), "RemoveObjects"));
                h.Patch(AccessTools.Method(typeof(ZNetScene), "CreateDestroyObjects"), prefix: new HarmonyMethod(typeof(CrowdBase), nameof(ZnsPre)));
                CrowdPlugin.Log.LogInfo("Bauteile: ferne Bauteile ohne Schatten " + (AutoShadowDist > 0 ? "ab " + AutoShadowDist + " m, wenn mehr als " + AutoShadowMinPieces + " Teile geladen" : "aus"));
                CrowdPlugin.Log.LogInfo("Bauteile: Objekt-Abgleich " + (ZnsThrottle ? "gedrosselt (Aufraeumen jeder " + ZnsRemoveEvery + ". Durchgang)" : "wie Vanilla (nur gemessen)"));
                CrowdPlugin.Log.LogInfo("Bauteile: Messung an, Entlastung " + (Slice ? "AN (Durchgang " + CoverBudgetMs + " ms, Stuetz-Rechnung " + WearBudgetMs + " ms pro Frame)" : "aus"));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Bauteile: Patch fehlgeschlagen: " + e.Message); Slice = false; }
        }

        // Zaehler statt Schalter: RPC_Damage ruft (ueber ApplyDamage) selbst Destroy auf. Dessen Postfix setzte den Schalter
        // auf "aus", obwohl RPC_Damage noch lief -> alle Effekte danach (Zerstoerungs-Effekte!) liefen ungebremst.
        // Gemessen im Raid: EffectList.Create 60-100 ms in jedem Ruckel-Bild.
        private static int s_destroyDepth;
        private static void DPre() { s_destroyDepth++; Destroys++; }
        private static void HPre() { s_destroyDepth++; }
        private static void DPost() { if (s_destroyDepth > 0) s_destroyDepth--; }
        private static bool FxPre(ref GameObject[] __result)
        {
            if (!DestroyCap || s_destroyDepth <= 0) return true;
            int f = Time.frameCount;
            if (f != s_fxFrame) { s_fxFrame = f; s_fxCount = 0; }
            float now = Time.time;
            s_fxTokens = Mathf.Min(FxPerSec, s_fxTokens + (now - s_fxLast) * FxPerSec); s_fxLast = now;
            if (++s_fxCount <= FxPerFrame && s_fxTokens >= 1f) { s_fxTokens -= 1f; return true; }
            FxSkipped++; __result = Array.Empty<GameObject>(); return false;
        }
        private static bool FragPre(WearNTear __instance)
        {
            if (!DestroyCap) return true;
            float now = Time.time;
            s_fragTokens = Mathf.Min(FragPerSec, s_fragTokens + (now - s_fragLast) * FragPerSec); s_fragLast = now;
            var cam = Utils.GetMainCamera();
            if (cam != null && (cam.transform.position - __instance.transform.position).sqrMagnitude > FragNear * FragNear) { FragSkipped++; return false; }
            if (s_fragTokens < 1f) { FragSkipped++; return false; }
            s_fragTokens -= 1f; FragDone++; return true;
        }

        // ---- Objekt-Verwaltung (ZNetScene): Valheim gleicht 30x pro Sekunde ALLE Objekte im Umkreis ab ----
        // Gemessen: 5,1 ms pro Frame bei ~24.000 Bauteilen. Das Erzeugen neuer Objekte bleibt bei 30/s (kein spaeteres Auftauchen),
        // das Aufraeumen (Schleife ueber alle vorhandenen Objekte) laeuft nur noch alle 4 Durchgaenge oder sofort beim Gebietswechsel.
        public static bool ZnsThrottle; public static int ZnsRemoveEvery = 4;
        private static AccessTools.FieldRef<ZNetScene, List<ZDO>> f_near, f_distant;
        private static Action<ZNetScene, List<ZDO>, List<ZDO>> d_create, d_remove;
        private delegate void CreateDel(ZNetScene s, List<ZDO> objs, int max, ref int created);
        private static CreateDel d_sorted, d_distant;
        private static Func<ZNetScene, bool> d_inLoading;
        public static readonly Stopwatch SwDistant = new Stopwatch();
        public static int DiagDistantUncreated;
        private static Vector2s s_lastZone = new Vector2s(int.MinValue, int.MinValue);
        private static int s_cdCount;
        public static long ZnsSkippedRemoves;
        private static readonly List<ZDO> s_createList = new List<ZDO>(32768);
        public static long ZnsSkippedCreates, ZnsSkippedPasses; private static int s_passIdx;
        public static int DiagNear, DiagDistant, DiagUncreated, DiagGhosts;
        public static readonly Stopwatch SwFind = new Stopwatch(), SwCreate = new Stopwatch(), SwRemove = new Stopwatch();
        public static int ZnsCalls;
        private static bool ZnsPre(ZNetScene __instance)
        {
            int every = ZnsThrottle ? ZnsRemoveEvery : 1;     // aus = genau wie Vanilla, nur gemessen
            var near = f_near(__instance); var distant = f_distant(__instance);
            Vector2s zone = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            // gedrosselt: nur jeder 2. Abgleich (15/s statt 30/s), beim Gebietswechsel sofort
            if (ZnsThrottle && (s_passIdx++ & 1) == 1 && zone.Equals(s_lastZone)) { ZnsSkippedPasses++; return false; }
            near.Clear(); distant.Clear();
            SwFind.Start(); ZDOMan.instance.FindSectorObjects(zone, ZNet.instance.GetSyncedSimulationDistance(), near, distant); SwFind.Stop();
            ZnsCalls++;
            // Geister (fremde Spieler, die bewusst KEIN Spielobjekt bekommen) nicht jedes Mal neu sortieren und anfragen:
            // Vanilla sortiert alle Nicht-Erzeugten 30x/s und ruft fuer jeden CreateObject auf (bei 1000 Spielern ~850 Aufrufe pro Durchgang).
            List<ZDO> forCreate = near;
            var lod = CrowdLod.I;
            bool diag = (ZnsCalls % 60) == 1;
            int unc = 0, gh = 0;
            if (ZnsThrottle && lod != null)
            {
                s_createList.Clear();
                for (int i = 0; i < near.Count; i++)
                {
                    var z = near[i];
                    if (z.Created) continue;
                    unc++;
                    if (lod.IsGhostOnly(z)) { gh++; continue; }
                    s_createList.Add(z);                 // nur Nicht-Erzeugte: Valheim muss nicht nochmal alles durchgehen
                }
                forCreate = s_createList;
            }
            else if (diag && lod != null)
                for (int i = 0; i < near.Count; i++) { var z = near[i]; if (!z.Created) { unc++; if (lod.IsGhostOnly(z)) gh++; } }
            if (diag) { DiagNear = near.Count; DiagDistant = distant.Count; DiagUncreated = unc; DiagGhosts = gh; }
            // Erzeugen: sofort, wenn etwas Neues (kein Geist) wartet; sonst nur jeden 2. Durchgang (fuer ferne Objekte)
            bool doCreate = true;
            if (doCreate)
            {
                // = Vanilla CreateObjects, nur getrennt gemessen
                int max = d_inLoading(__instance) ? 100 : 10, created = 0;
                SwCreate.Start(); d_sorted(__instance, forCreate, max, ref created); SwCreate.Stop();
                SwDistant.Start(); d_distant(__instance, distant, max, ref created); SwDistant.Stop();
                if (diag) { int du = 0; for (int i = 0; i < distant.Count; i++) if (!distant[i].Created) du++; DiagDistantUncreated = du; }
            }
            else ZnsSkippedCreates++;
            if (!zone.Equals(s_lastZone) || ++s_cdCount >= every) { s_cdCount = 0; SwRemove.Start(); d_remove(__instance, near, distant); SwRemove.Stop(); }
            else ZnsSkippedRemoves++;
            s_lastZone = zone;
            return false;
        }

        // ---- Rendern: Schatten ferner Bauteile / GPU-Instancing (Versuch, umschaltbar waehrend des Tests) ----
        public static float PieceShadowDist;           // 0 = aus
        private static readonly List<Renderer> s_shadowOff = new List<Renderer>();
        public static int ShadowOffCount;
        public static void ApplyPieceShadows(float dist)
        {
            PieceShadowDist = dist;
            foreach (var r in s_shadowOff) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            s_shadowOff.Clear(); ShadowOffCount = 0;
            if (dist <= 0f) return;
            var cam = Utils.GetMainCamera(); if (cam == null) return;
            Vector3 c = cam.transform.position; float d2 = dist * dist;
            foreach (var w in WearNTear.GetAllInstances())
            {
                if ((UnityEngine.Object)w == (UnityEngine.Object)null || (w.transform.position - c).sqrMagnitude < d2) continue;
                foreach (var r in w.GetComponentsInChildren<MeshRenderer>())
                    if (r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.On) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; s_shadowOff.Add(r); }
            }
            ShadowOffCount = s_shadowOff.Count;
        }
        // Dauerhaft (Spielbetrieb): wenn sehr viele Bauteile geladen sind, werfen ferne Bauteile keinen Schatten mehr.
        // Gemessen bei 23.700 Teilen: ab 40 m ohne Schatten 25 statt 21 FPS. Laeuft verteilt (Teil-Durchgang pro Frame).
        public static float AutoShadowDist = 0f;       // -crowd_pieceshadow <m>, 0 = aus
        public static int AutoShadowMinPieces = 6000;  // -crowd_pieceshadowmin
        private static int s_asCursor; private static bool s_asActive;
        private static readonly List<MeshRenderer> s_rl = new List<MeshRenderer>(8);
        private static readonly HashSet<MeshRenderer> s_asOff = new HashSet<MeshRenderer>();
        public static void AutoShadowTick()
        {
            if (AutoShadowDist <= 0f) return;
            var all = WearNTear.GetAllInstances();
            bool want = all.Count >= AutoShadowMinPieces;
            if (!want)
            {
                if (s_asActive) { foreach (var r in s_asOff) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On; s_asOff.Clear(); s_asActive = false; }
                return;
            }
            s_asActive = true;
            var cam = Utils.GetMainCamera(); if (cam == null) return;
            Vector3 c = cam.transform.position;
            float off2 = AutoShadowDist * AutoShadowDist, on2 = (AutoShadowDist - 5f) * (AutoShadowDist - 5f);   // 5 m Puffer gegen Flackern
            int n = Mathf.Min(all.Count, 1500);
            for (int k = 0; k < n; k++)
            {
                if (s_asCursor >= all.Count) s_asCursor = 0;
                var w = all[s_asCursor++];
                if ((UnityEngine.Object)w == (UnityEngine.Object)null) continue;
                float d2 = (w.transform.position - c).sqrMagnitude;
                w.GetComponentsInChildren(s_rl);
                for (int i = 0; i < s_rl.Count; i++)
                {
                    var r = s_rl[i];
                    if (d2 > off2) { if (r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.On) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; s_asOff.Add(r); } }
                    else if (d2 < on2 && s_asOff.Remove(r)) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                }
            }
            if (s_asOff.Count > 200000) s_asOff.RemoveWhere(r => r == null);
        }
        public static int AutoShadowOff => s_asOff.Count;

        public static int InstancingOn;
        public static void EnableInstancing()
        {
            var seen = new HashSet<Material>();
            foreach (var w in WearNTear.GetAllInstances())
            {
                if ((UnityEngine.Object)w == (UnityEngine.Object)null) continue;
                foreach (var r in w.GetComponentsInChildren<MeshRenderer>())
                    foreach (var m in r.sharedMaterials)
                        if (m != null && seen.Add(m) && !m.enableInstancing) { m.enableInstancing = true; InstancingOn++; }
            }
        }
        // 07.12.: Sicht-Kontrolle - auf den Selbsttest-Bildern fehlen die Waende der Test-Haeuser (Boden + Dach sichtbar).
        // Zustand der naechsten Waende ins Log: welche Variante (neu/abgenutzt/kaputt) aktiv, Renderer an/sichtbar, LOD, Lebenspunkte.
        public static string WallDiag(Vector3 near, int n = 4)
        {
            var sb = new System.Text.StringBuilder();
            var list = new List<WearNTear>();
            foreach (var w in WearNTear.GetAllInstances()) if ((UnityEngine.Object)w != (UnityEngine.Object)null && w.gameObject.name.StartsWith("woodwall")) list.Add(w);
            list.Sort((a, b) => (a.transform.position - near).sqrMagnitude.CompareTo((b.transform.position - near).sqrMagnitude));
            sb.Append("Waende gesamt ").Append(list.Count);
            for (int i = 0; i < list.Count && i < n; i++)
            {
                var w = list[i];
                sb.Append(" | #").Append(i).Append(" ").Append((w.transform.position - near).magnitude.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m, aktiv ").Append(w.gameObject.activeInHierarchy)
                  .Append(", HP ").Append(w.GetHealthPercentage().ToString("0.00", CultureInfo.InvariantCulture))
                  .Append(", neu ").Append(w.m_new != null ? w.m_new.activeSelf.ToString() : "-").Append(" abg ").Append(w.m_worn != null ? w.m_worn.activeSelf.ToString() : "-").Append(" kap ").Append(w.m_broken != null ? w.m_broken.activeSelf.ToString() : "-");
                var lg = w.GetComponentInChildren<LODGroup>(true);
                if (lg != null) sb.Append(", LOD an ").Append(lg.enabled).Append(" Stufen ").Append(lg.lodCount);
                int rn = 0, ron = 0, vis = 0;
                foreach (var r in w.GetComponentsInChildren<Renderer>(true)) { rn++; if (r.enabled && r.gameObject.activeInHierarchy) ron++; if (r.isVisible) vis++; }
                sb.Append(", Renderer ").Append(rn).Append(" an ").Append(ron).Append(" sichtbar ").Append(vis);
                var mr = w.GetComponentInChildren<MeshRenderer>(false);
                if (mr != null) sb.Append(", Material ").Append(mr.sharedMaterial != null ? mr.sharedMaterial.name + "/" + (mr.sharedMaterial.shader != null ? mr.sharedMaterial.shader.name : "?") + " inst " + mr.sharedMaterial.enableInstancing : "null").Append(", Mitte ").Append(mr.bounds.center.ToString("F1"));
            }
            return sb.ToString();
        }

        public static string RenderInfo()
        {
            int rend = 0, shadow = 0, lod = 0;
            foreach (var w in WearNTear.GetAllInstances())
            {
                if ((UnityEngine.Object)w == (UnityEngine.Object)null) continue;
                foreach (var r in w.GetComponentsInChildren<MeshRenderer>()) { rend++; if (r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off) shadow++; }
                if (w.GetComponentInChildren<LODGroup>() != null) lod++;
            }
            return "Bauteil-Renderer " + rend + " (Schatten " + shadow + "), Teile mit LOD " + lod + ", Schattendistanz " + QualitySettings.shadowDistance.ToString("0", CultureInfo.InvariantCulture) + " m, Kaskaden " + QualitySettings.shadowCascades;
        }

        // Versuch waehrend des Tests: Phasen nacheinander, je 12 s gemessen ("base", "s40" = Schatten ab 40 m aus, "inst" = Instancing an)
        public static IEnumerator PhaseExperiment(string list)
        {
            var ft = new List<float>(2000);
            foreach (var raw in list.Split(','))
            {
                string ph = raw.Trim();
                if (ph.StartsWith("s")) ApplyPieceShadows(float.Parse(ph.Substring(1), CultureInfo.InvariantCulture));
                else if (ph == "inst") EnableInstancing();
                else if (ph == "base") ApplyPieceShadows(0f);
                yield return new WaitForSecondsRealtime(2f);
                ft.Clear();
                float end = Time.unscaledTime + 12f;
                while (Time.unscaledTime < end) { ft.Add(Time.unscaledDeltaTime * 1000f); yield return null; }
                if (ft.Count == 0) continue;
                float sum = 0f; foreach (var f in ft) sum += f;
                ft.Sort();
                float p99 = ft[Mathf.Clamp((int)(ft.Count * 0.99f), 0, ft.Count - 1)];
                CrowdPlugin.Log.LogInfo("Spieltest: Basis Phase " + ph + ": Ø " + (1000f * ft.Count / sum).ToString("0.0", CultureInfo.InvariantCulture) + " FPS, 1 % " + (1000f / p99).ToString("0.0", CultureInfo.InvariantCulture)
                    + " FPS, Schatten aus bei " + ShadowOffCount + " Renderern, Instancing an fuer " + InstancingOn + " Materialien | " + RenderInfo());
            }
        }

        public static string ZnsText()
        {
            return "Objekt-Abgleich " + ZnsCalls + "x: Suche " + Per(SwFind) + ", Erzeugen nah " + Per(SwCreate) + " / fern " + Per(SwDistant) + ", Aufraeumen " + Per(SwRemove) + " ms je Durchgang, Aufraeumen gespart " + ZnsSkippedRemoves + " (nah " + DiagNear + ", fern " + DiagDistant + ", nicht erzeugt " + DiagUncreated + ", davon Geister " + DiagGhosts + ", fern nicht erzeugt " + DiagDistantUncreated + ")";
        }
        private static string Per(Stopwatch sw) => (ZnsCalls > 0 ? sw.Elapsed.TotalMilliseconds / ZnsCalls : 0).ToString("0.00", CultureInfo.InvariantCulture);

        public static void ResetStats()
        {
            SwFind.Reset(); SwCreate.Reset(); SwDistant.Reset(); SwRemove.Reset(); ZnsCalls = 0; ZnsSkippedRemoves = 0; ZnsSkippedCreates = 0; ZnsSkippedPasses = 0;
            MsSum = MsMax = CycleMsMax = 0; Frames = Over5 = Over16 = Cycles = 0; WearDone = 0; WearMs = 0; PassesDone = 0; PassLenMax = 0;
        }

        private static bool Pre(WearNTearUpdater __instance, float deltaTime, float time)
        {
            s_sw.Restart();
            ref float su = ref f_sleepUntil(__instance);
            ref float sun = ref f_sleepUntilNext(__instance);
            s_cycleFrame = sun.Equals(su);
            s_upfBefore = f_upf(__instance); s_idxBefore = f_index(__instance);
            if (!Slice) return true;
            var all = WearNTear.GetAllInstances();
            if (s_cycleFrame)
            {
                // wie Vanilla: neue Runde, Textur setzen - aber KEIN Durchgang ueber alle Teile in diesem Frame
                sun = time + 1f;
                Shader.SetGlobalTexture(s_texId, __instance.m_ashlandsWearTexture);
                if (s_cursor >= s_passCount) { s_cursor = 0; s_passCount = all.Count; s_passDt = deltaTime; PassStart = Time.unscaledTime; }
                CoverChunk(all, CoverBudgetMs);
                return false;
            }
            CoverChunk(all, CoverBudgetMs);
            // Stuetz-Rechnung: so viele Teile, wie ins Zeitbudget passen (Vanilla: bis 100, egal wie teuer)
            int cap = Mathf.Clamp((int)(WearBudgetMs / Math.Max(0.002, s_wearAvgMs)), 5, 100);
            if (f_upf(__instance) > cap) f_upf(__instance) = cap;
            s_upfBefore = f_upf(__instance);
            s_sub.Restart();
            return true;
        }

        private static void CoverChunk(List<WearNTear> all, float budgetMs)
        {
            if (s_cursor >= s_passCount) return;
            var sw = Stopwatch.StartNew();
            int n = 0; float now = Time.time;
            while (s_cursor < s_passCount)
            {
                if (s_cursor >= all.Count) { s_cursor = s_passCount; break; }
                var w = all[s_cursor++];
                if ((UnityEngine.Object)w != (UnityEngine.Object)null)
                {
                    if (w.enabled) w.UpdateCover(s_passDt);
                    w.UpdateAshlandsMaterialValues(now);
                }
                if ((++n & 63) == 0 && sw.Elapsed.TotalMilliseconds > budgetMs) break;
            }
            if (s_cursor >= s_passCount) { PassesDone++; PassLenMax = Mathf.Max(PassLenMax, Time.unscaledTime - PassStart); }
        }

        private static void Post(WearNTearUpdater __instance)
        {
            s_sw.Stop();
            double ms = s_sw.Elapsed.TotalMilliseconds;
            MsSum += ms; Frames++;
            if (ms > MsMax) MsMax = ms;
            if (ms > 5) Over5++;
            if (ms > 16) Over16++;
            if (s_cycleFrame) { Cycles++; if (ms > CycleMsMax) CycleMsMax = ms; return; }
            // wie viele UpdateWear liefen in diesem Frame? (Index-Fortschritt, Umbruch = Rundenende)
            int idx = f_index(__instance);
            int done = idx >= s_idxBefore ? idx - s_idxBefore : WearNTear.GetAllInstances().Count - s_idxBefore;
            if (done > 0)
            {
                double wms = Slice && s_sub.IsRunning ? s_sub.Elapsed.TotalMilliseconds : ms;
                WearDone += done; WearMs += wms;
                s_wearAvgMs = s_wearAvgMs * 0.9 + (wms / done) * 0.1;
            }
            s_sub.Reset();
        }

        public static string StatText()
        {
            int all = WearNTear.GetAllInstances().Count;
            return "Bauteile geladen " + all + ", Updater Ø " + (Frames > 0 ? MsSum / Frames : 0).ToString("0.00", CultureInfo.InvariantCulture)
                + " ms/Frame, max " + MsMax.ToString("0.0", CultureInfo.InvariantCulture) + " ms, Runden-Start max " + CycleMsMax.ToString("0.0", CultureInfo.InvariantCulture)
                + " ms (" + Cycles + " Runden), Frames >5 ms " + Over5 + ", >16 ms " + Over16 + ", Stuetz-Rechnung " + WearDone + "x Ø "
                + (WearDone > 0 ? WearMs * 1000.0 / WearDone : 0).ToString("0", CultureInfo.InvariantCulture) + " us"
                + (Slice ? ", Durchgaenge " + PassesDone + " (laengster " + PassLenMax.ToString("0.0", CultureInfo.InvariantCulture) + " s)" : "")
                + ", eigene Teile lebend " + AliveCount() + "/" + Spawned.Count + ", abgerissen " + RaidHits
                + ", zerstoert " + Destroys + (DestroyCap ? " (Effekte gespart " + FxSkipped + ", Truemmer " + FragDone + " ja / " + FragSkipped + " nein)" : "");
        }

        // Worst Case wie in Valheim: Regen + alle Dach-Timer laufen gleichzeitig ab (Teile wurden zusammen geladen)
        public static string RoofBench()
        {
            var all = WearNTear.GetAllInstances();
            var sw = Stopwatch.StartNew();
            int n = 0;
            for (int i = 0; i < all.Count; i++) { var w = all[i]; if ((UnityEngine.Object)w != (UnityEngine.Object)null && w.enabled) { w.UpdateCover(5f); n++; } }
            return "Dach-Pruefung aller " + n + " Teile in einem Frame: " + sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms (Regen " + EnvMan.IsWet() + ")";
        }

        // ---- Test-Basis ----
        public static readonly List<GameObject> Spawned = new List<GameObject>();
        public static readonly List<GameObject> RaidTargets = new List<GameObject>();
        public static int RaidHits;
        public static string BuildInfo = "";

        public static int AliveCount() { int n = 0; foreach (var g in Spawned) if ((UnityEngine.Object)g != (UnityEngine.Object)null) n++; return n; }

        private static bool Dim(GameObject prefab, out float bottom, out Vector3 size)
        {
            bottom = 0f; size = new Vector3(2f, 2f, 2f);
            GameObject g = null;
            ZNetView.m_forceDisableInit = true;
            try { g = UnityEngine.Object.Instantiate(prefab, new Vector3(0f, 5000f, 0f), Quaternion.identity); }
            finally { ZNetView.m_forceDisableInit = false; }
            if (g == null) return false;
            Physics.SyncTransforms();
            Bounds b = default; bool has = false;
            foreach (var c in g.GetComponentsInChildren<Collider>())
            {
                if (c.isTrigger || !c.enabled) continue;
                if (!has) { b = c.bounds; has = true; } else b.Encapsulate(c.bounds);
            }
            if (!has) foreach (var r in g.GetComponentsInChildren<Renderer>()) { if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds); }
            UnityEngine.Object.Destroy(g);
            if (!has) return false;
            bottom = 5000f - b.min.y; size = b.size;
            return true;
        }

        private static float Ground(Vector3 p)
        {
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(p, out float h)) return h;
            return WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(p.x, p.z) : p.y;
        }

        private struct Job { public GameObject Prefab; public Vector3 Pos; public Quaternion Rot; public bool RaidTarget; }

        // Haeuser 8x8 m: 16 Bodenplatten, 2 Lagen Waende (32), Decke (16), Truhe + Fackel = 66 Teile; Gassen 2 m.
        public static IEnumerator Build(Vector3 center, int count, float msPerFrame, Action<string> status)
        {
            var scene = ZNetScene.instance;
            GameObject floor = scene != null ? scene.GetPrefab("wood_floor") : null;
            GameObject wall = scene != null ? scene.GetPrefab("woodwall") : null;
            GameObject chest = scene != null ? scene.GetPrefab("piece_chest_wood") : null;
            GameObject torch = scene != null ? scene.GetPrefab("piece_groundtorch_wood") : null;
            if (floor == null || wall == null) { BuildInfo = "Prefabs fehlen (wood_floor " + (floor != null) + ", woodwall " + (wall != null) + ")"; CrowdPlugin.Log.LogWarning("Basis: " + BuildInfo); yield break; }
            Dim(floor, out float fBot, out Vector3 fSize);
            Dim(wall, out float wBot, out Vector3 wSize);
            float fH = Mathf.Clamp(fSize.y, 0.05f, 1f), wH = Mathf.Clamp(wSize.y, 1f, 4f);
            float cBot = 0f, tBot = 0f; Vector3 cs, ts;
            if (chest != null) Dim(chest, out cBot, out cs);
            if (torch != null) Dim(torch, out tBot, out ts);
            CrowdPlugin.Log.LogInfo("Basis: Masse Boden " + fSize + " (Fuss " + fBot.ToString("0.00", CultureInfo.InvariantCulture) + "), Wand " + wSize + " (Fuss " + wBot.ToString("0.00", CultureInfo.InvariantCulture) + ")");

            int perHouse = 64 + (chest != null ? 1 : 0) + (torch != null ? 1 : 0);
            int houses = Mathf.Max(1, count / perHouse);
            int side = Mathf.CeilToInt(Mathf.Sqrt(houses));
            const float pitch = 10f;
            var jobs = new List<Job>(houses * perHouse);
            float[] c4 = { -3f, -1f, 1f, 3f };
            int made = 0;
            for (int hx = 0; hx < side && made < houses; hx++)
                for (int hz = 0; hz < side && made < houses; hz++, made++)
                {
                    Vector3 o = center + new Vector3((hx - side / 2f) * pitch + pitch / 2f, 0f, (hz - side / 2f) * pitch + pitch / 2f);
                    float top0 = float.MinValue;
                    var tileTop = new float[4, 4];
                    for (int tx = 0; tx < 4; tx++)
                        for (int tz = 0; tz < 4; tz++)
                        {
                            Vector3 p = o + new Vector3(c4[tx], 0f, c4[tz]);
                            float g = Ground(p) - 0.05f;           // ein paar cm in den Boden: Bodenkontakt = volle Stuetze
                            tileTop[tx, tz] = g + fH;
                            top0 = Mathf.Max(top0, g + fH);
                            bool edge = tx == 0 || tx == 3 || tz == 0 || tz == 3;
                            jobs.Add(new Job { Prefab = floor, Pos = new Vector3(p.x, g + fBot, p.z), Rot = Quaternion.identity, RaidTarget = edge });
                        }
                    float wallTop = float.MinValue;
                    for (int lvl = 0; lvl < 2; lvl++)
                        for (int k = 0; k < 4; k++)
                            for (int s = 0; s < 4; s++)
                            {
                                // s 0/1: Kanten z=-4/+4 (Wand laeuft entlang x), s 2/3: x=-4/+4 (gedreht)
                                float along = c4[k];
                                Vector3 p; Quaternion r; float baseY;
                                if (s < 2) { p = o + new Vector3(along, 0f, s == 0 ? -4f : 4f); r = Quaternion.identity; baseY = tileTop[k, s == 0 ? 0 : 3]; }
                                else { p = o + new Vector3(s == 2 ? -4f : 4f, 0f, along); r = Quaternion.Euler(0f, 90f, 0f); baseY = tileTop[s == 2 ? 0 : 3, k]; }
                                float bottomY = baseY + lvl * wH;
                                wallTop = Mathf.Max(wallTop, bottomY + wH);
                                jobs.Add(new Job { Prefab = wall, Pos = new Vector3(p.x, bottomY + wBot, p.z), Rot = r });
                            }
                    for (int tx = 0; tx < 4; tx++)
                        for (int tz = 0; tz < 4; tz++)
                        {
                            Vector3 p = o + new Vector3(c4[tx], 0f, c4[tz]);
                            jobs.Add(new Job { Prefab = floor, Pos = new Vector3(p.x, wallTop - fH + fBot + 0.02f, p.z), Rot = Quaternion.identity });
                        }
                    if (chest != null) jobs.Add(new Job { Prefab = chest, Pos = new Vector3(o.x + 1f, top0 + cBot + 0.02f, o.z + 1f), Rot = Quaternion.identity });
                    if (torch != null) { Vector3 tp = o + new Vector3(4.6f, 0f, 4.6f); jobs.Add(new Job { Prefab = torch, Pos = new Vector3(tp.x, Ground(tp) + tBot, tp.z), Rot = Quaternion.identity }); }
                }
            // von innen nach aussen bauen (das Naechste ist zuerst da)
            jobs.Sort((a, b) => ((a.Pos - center).sqrMagnitude).CompareTo((b.Pos - center).sqrMagnitude));
            int startCount = Spawned.Count, failed = 0;
            var total = Stopwatch.StartNew();
            var frame = new Stopwatch();
            float nextStatus = 0f;
            int i = 0;
            while (i < jobs.Count)
            {
                frame.Restart();
                while (i < jobs.Count && frame.Elapsed.TotalMilliseconds < msPerFrame)
                {
                    var j = jobs[i++];
                    try
                    {
                        var go = UnityEngine.Object.Instantiate(j.Prefab, j.Pos, j.Rot);
                        Spawned.Add(go);
                        if (j.RaidTarget) RaidTargets.Add(go);
                    }
                    catch (Exception e) { if (failed++ < 3) CrowdPlugin.Log.LogWarning("Basis: " + e.Message); }
                }
                if (Time.unscaledTime > nextStatus) { nextStatus = Time.unscaledTime + 3f; status?.Invoke("Basis wird gebaut: " + i + " / " + jobs.Count + " Teile"); }
                yield return null;
            }
            BuildInfo = (Spawned.Count - startCount) + " Teile (" + houses + " Haeuser, " + side + "x" + side + " Raster, " + (side * pitch).ToString("0", CultureInfo.InvariantCulture) + " m) in "
                + total.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s, Fehler " + failed;
            CrowdPlugin.Log.LogInfo("Basis: gebaut " + BuildInfo);
        }

        // Raid: Bodenplatten unter den Waenden zerschlagen (wie viele Angreifer gleichzeitig) -> Einsturz-Kettenreaktion
        public static IEnumerator Raid(float fraction, float perSec)
        {
            var targets = new List<GameObject>();
            foreach (var g in RaidTargets) if ((UnityEngine.Object)g != (UnityEngine.Object)null) targets.Add(g);
            int want = Mathf.RoundToInt(targets.Count * fraction);
            var rnd = new System.Random(7);
            for (int k = targets.Count - 1; k > 0; k--) { int r = rnd.Next(k + 1); var t = targets[k]; targets[k] = targets[r]; targets[r] = t; }
            CrowdPlugin.Log.LogInfo("Basis: Raid startet, " + want + " von " + targets.Count + " tragenden Bodenplatten, " + perSec + "/s");
            float acc = 0f; int idx = 0;
            while (idx < want)
            {
                acc += Time.unscaledDeltaTime * perSec;
                while (acc >= 1f && idx < want)
                {
                    acc -= 1f;
                    var g = targets[idx++];
                    if ((UnityEngine.Object)g == (UnityEngine.Object)null) continue;
                    var w = g.GetComponent<WearNTear>();
                    if (w == null) continue;
                    var hd = new HitData();
                    hd.m_damage.m_blunt = 1000000f; hd.m_damage.m_pickaxe = 1000000f; hd.m_toolTier = 100; hd.m_point = g.transform.position;
                    try { w.Damage(hd); RaidHits++; } catch { }
                }
                yield return null;
            }
            CrowdPlugin.Log.LogInfo("Basis: Raid fertig, " + RaidHits + " Treffer");
        }

        private static float s_nextLog;
        public static void Frame()
        {
            try { AutoShadowTick(); } catch { }
        }

        public static void Tick()
        {
            if (Spawned.Count == 0 || Time.unscaledTime < s_nextLog) return;
            s_nextLog = Time.unscaledTime + 5f;
            CrowdPlugin.Log.LogInfo("Spieltest: Basis " + StatText() + " | " + ZnsText());
        }
    }

    // laeuft immer (auch im normalen Spiel, nicht nur im Test)
    public class CrowdBaseRunner : MonoBehaviour
    {
        private void Update() { CrowdBase.Frame(); try { CrowdTombs.Tick(); } catch { } }
    }
}
