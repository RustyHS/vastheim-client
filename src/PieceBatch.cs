using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace RustyCrowd
{
    // Ferne Gebaeude zusammenbacken ("HLOD"), Stufe 1 - nur Zeichnen, Spielmechanik unveraendert.
    // Die Bauteile bleiben IMMER geladen (Kollision, Stuetzen, Netz) - es wird nur umgeschaltet, ob das Einzelteil oder ein
    // zusammengefuegtes Modell gezeichnet wird. Nichts wird nachgeladen.
    //  - Welt in 32-m-Felder, jedes Feld in Stuecke a hoechstens 64 Bauteile (raeumlich zusammenhaengend)
    //  - Stueck weiter als 55 m weg und 45 s ruhig -> pro Material ein Modell, Einzelteile unsichtbar
    //  - Schaden/Reparatur/Abriss an einem Teil -> nur SEIN Stueck wird wieder Einzelteile (Rest bleibt gebacken),
    //    neu gebaut wird es erst, wenn es dort 45 s ruhig war
    //  - neue Bauteile bleiben erst einzeln und kommen spaeter als neues Stueck dazu
    //  - naeher als 42 m: Modelle aus, Einzelteile an (wie Vanilla, fuer Tueren/Bau-Vorschau/Details); wieder weg -> das fertige
    //    Modell wird nur wieder eingeblendet, nicht neu gebacken
    //  - Speicher-Obergrenze (Punkte aller Modelle), auf schwachen PCs niedriger
    //  - Tueren, Truhen, Feuer, Schilder, Schiffe usw. bleiben immer einzeln (Erlaubt-Liste)
    // Schalter: nur der Startparameter -crowd_hlod 1 (Versuch, siehe Init). Standard: aus.
    public class PieceBatch : MonoBehaviour
    {
        public static bool On;
        public static float CellSize = 32f, BakeDist = 55f, UnbakeDist = 42f, QuietSecs = 45f, CullDist = 300f, ShadowDist = 120f;
        public static int ChunkMax = 64, MinChunk = 8;
        public static float BudgetMs = 2.5f;
        public static long MaxVerts = 8000000;

        // Zahlen fuer Log/Test
        public static int Cells, Chunks, BakedChunks, BakedPieces, LivePieces, SkippedPieces, Unreadable, Bakes, Punches, NearHides, Reshows, Models;
        public static long Verts;
        public static double BakeMsMax, BakeMsSum;
        public static bool VertCapHit;
        private static readonly Dictionary<string, int> s_blockers = new Dictionary<string, int>();

        private class Chunk
        {
            public Cell Cell;
            public readonly List<WearNTear> Pieces = new List<WearNTear>();
            public GameObject Go;                                       // Modelle (null = nicht gebacken)
            public readonly List<Renderer> Off = new List<Renderer>();  // ausgeschaltete Einzel-Renderer
            public readonly List<LODGroup> LodOff = new List<LODGroup>();
            public readonly List<MeshRenderer> Mine = new List<MeshRenderer>();
            public bool Shown;          // Modell sichtbar + Einzelteile aus
            public bool Dirty = true;   // Inhalt passt nicht mehr zum Modell -> neu backen, wenn ruhig
            public float LastChange;
            public bool Queued;
            public long VertCount;
        }
        private class Cell
        {
            public long Key; public Vector3 Origin;
            public readonly List<Chunk> Chunks = new List<Chunk>();
            public readonly List<WearNTear> Pending = new List<WearNTear>();   // neu, noch in keinem Stueck
            public float PendingChange;
            public Bounds B; public bool HasB;
            public bool Near, Visible = true, Shadows = true;
        }
        private static readonly Dictionary<long, Cell> s_cells = new Dictionary<long, Cell>();
        private static readonly Dictionary<WearNTear, Chunk> s_chunkOf = new Dictionary<WearNTear, Chunk>();
        private static readonly HashSet<WearNTear> s_known = new HashSet<WearNTear>();
        private static readonly Dictionary<WearNTear, bool> s_ok = new Dictionary<WearNTear, bool>();
        private static readonly Queue<Chunk> s_queue = new Queue<Chunk>();
        private static int s_scanIdx;
        private static float s_nextCare, s_nextLog, s_nextPrune;

        public static void Init(Harmony h)
        {
            string a = CrowdBench.Arg("-crowd_hlod", "");
            // Nur per Startparameter (Versuch): gemessen 07.12. halbiert das Backen zwar die Zeichen-Zeit in der 80.000-Teile-Stadt
            // (13,7 -> 6,5 ms), die Bildrate bleibt aber gleich (16 FPS) - dort bremsen die Skripte, nicht das Zeichnen. Deshalb keine Einstellung fuer Spieler.
            On = a == "1";
            if (!On) return;
            var ci = System.Globalization.CultureInfo.InvariantCulture; var ns = System.Globalization.NumberStyles.Float;
            if (float.TryParse(CrowdBench.Arg("-crowd_hlodbake", ""), ns, ci, out float v)) { BakeDist = v; UnbakeDist = v * 0.75f; }
            if (float.TryParse(CrowdBench.Arg("-crowd_hlodquiet", ""), ns, ci, out v)) QuietSecs = v;
            if (CrowdPlugin.LowEnd) MaxVerts = 3000000;
            if (long.TryParse(CrowdBench.Arg("-crowd_hlodverts", ""), out long mv)) MaxVerts = mv;
            try { h.PatchAll(typeof(PieceBatchPatches)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Gebaeude backen: " + e.Message); On = false; return; }
            var go = new GameObject("RustyPieceBatch"); DontDestroyOnLoad(go); go.AddComponent<PieceBatch>();
            CrowdPlugin.Log.LogInfo("Gebaeude backen: an (Felder " + CellSize + " m, Stuecke bis " + ChunkMax + " Teile, ab " + BakeDist + " m, ruhig " + QuietSecs + " s, max " + (MaxVerts / 1000000f).ToString("0.0") + " Mio Punkte)");
        }

        private static long KeyOf(Vector3 p) => ((long)Mathf.FloorToInt(p.x / CellSize) << 32) ^ (uint)Mathf.FloorToInt(p.z / CellSize);

        // Ein Bauteil hat sich geaendert (Schaden, Reparatur, Abriss): nur sein Stueck wird wieder Einzelteile
        public static void Touch(WearNTear w)
        {
            if (!On || w == null || !s_chunkOf.TryGetValue(w, out var ch)) return;
            ch.LastChange = Time.time;
            if (ch.Shown) { Hide(ch); Punches++; }
            ch.Dirty = true;
        }

        private static Vector3 CamPos()
        {
            var gc = GameCamera.instance;
            if (gc != null) return gc.transform.position;
            var p = Player.m_localPlayer;
            return p != null ? ((Component)p).transform.position : Vector3.zero;
        }

        private void Update()
        {
            if (!On) return;
            if (ZNetScene.instance == null) { if (s_cells.Count > 0) ResetAll(); return; }
            var sw = Stopwatch.StartNew();
            float now = Time.time;
            // 1. neue Bauteile einsammeln (in Stuecken ueber die Liste)
            var all = WearNTear.GetAllInstances();
            int n = all.Count;
            if (s_scanIdx >= n) s_scanIdx = 0;
            int step = Mathf.Min(n, 3000);
            for (int k = 0; k < step; k++)
            {
                var w = all[(s_scanIdx + k) % n];
                if (w == null || s_known.Contains(w)) continue;
                s_known.Add(w);
                Vector3 p = ((Component)w).transform.position;
                long key = KeyOf(p);
                if (!s_cells.TryGetValue(key, out var c))
                {
                    c = new Cell { Key = key, Origin = new Vector3((Mathf.FloorToInt(p.x / CellSize) + 0.5f) * CellSize, p.y, (Mathf.FloorToInt(p.z / CellSize) + 0.5f) * CellSize) };
                    c.B = new Bounds(p, Vector3.one); c.HasB = true;
                    s_cells[key] = c;
                }
                c.Pending.Add(w); c.PendingChange = now;
                c.B.Encapsulate(p);
            }
            s_scanIdx = n > 0 ? (s_scanIdx + step) % n : 0;

            // 2. Felder pflegen (2x pro Sekunde)
            if (now >= s_nextCare) { s_nextCare = now + 0.5f; Care(now); }

            // 3. Backen in kleinen Portionen mit Zeitbudget
            while (s_queue.Count > 0 && sw.Elapsed.TotalMilliseconds < BudgetMs)
            {
                var ch = s_queue.Dequeue(); ch.Queued = false;
                if (ch.Cell != null && s_cells.ContainsKey(ch.Cell.Key) && ch.Pieces.Count > 0) Bake(ch);
            }

            if (now >= s_nextLog)
            {
                s_nextLog = now + (CrowdPlugin.Bench || CrowdBench.Arg("-crowd_play", "") != "" ? 20f : 120f);
                LogStats();
            }
        }

        private static readonly List<long> s_deadCells = new List<long>();
        private static readonly List<WearNTear> s_tmp = new List<WearNTear>();
        private static bool Gone(WearNTear w) => w == null || !((Component)w).gameObject.activeInHierarchy;
        private static void Forget(WearNTear w) { s_chunkOf.Remove(w); s_known.Remove(w); s_ok.Remove(w); }

        private static void Care(float now)
        {
            Vector3 cam = CamPos();
            s_deadCells.Clear();
            int chunks = 0, baked = 0, bakedPieces = 0, live = 0;
            foreach (var c in s_cells.Values)
            {
                // weg/entladen: rausnehmen (das Stueck wird wieder Einzelteile und neu gebacken, wenn ruhig)
                for (int i = c.Pending.Count - 1; i >= 0; i--) if (Gone(c.Pending[i])) { Forget(c.Pending[i]); c.Pending.RemoveAt(i); }
                for (int ci = c.Chunks.Count - 1; ci >= 0; ci--)
                {
                    var ch = c.Chunks[ci];
                    int before = ch.Pieces.Count;
                    for (int i = ch.Pieces.Count - 1; i >= 0; i--) if (Gone(ch.Pieces[i])) { Forget(ch.Pieces[i]); ch.Pieces.RemoveAt(i); }
                    if (ch.Pieces.Count != before) { ch.LastChange = now; if (ch.Shown) { Hide(ch); Punches++; } ch.Dirty = true; }
                    if (ch.Pieces.Count == 0) { DropModel(ch); c.Chunks.RemoveAt(ci); }
                }
                if (c.Chunks.Count == 0 && c.Pending.Count == 0) { s_deadCells.Add(c.Key); continue; }

                float d = Mathf.Sqrt(c.B.SqrDistance(cam));
                bool near = d < UnbakeDist, far = d > BakeDist;
                // nah: alles einzeln (Modelle bleiben im Speicher, werden nur ausgeblendet)
                if (near && !c.Near) { c.Near = true; foreach (var ch in c.Chunks) if (ch.Shown) { Hide(ch); NearHides++; } }
                if (far && c.Near) c.Near = false;

                if (far)
                {
                    // fertige, unveraenderte Modelle sofort wieder einblenden; veraenderte neu backen, wenn ruhig
                    foreach (var ch in c.Chunks)
                    {
                        if (ch.Shown || ch.Queued) continue;
                        if (ch.Go != null && !ch.Dirty) { Show(ch); Reshows++; continue; }
                        if (ch.Dirty && now - ch.LastChange > QuietSecs && ch.Pieces.Count >= MinChunk) { ch.Queued = true; s_queue.Enqueue(ch); }
                    }
                    // neue Teile zu neuen Stuecken formen, wenn das Feld 45 s keine neuen bekommen hat
                    if (c.Pending.Count > 0 && now - c.PendingChange > QuietSecs) FormChunks(c, now);
                    bool vis = d < CullDist, sh = d < ShadowDist;
                    if (vis != c.Visible || sh != c.Shadows)
                    {
                        c.Visible = vis; c.Shadows = sh;
                        foreach (var ch in c.Chunks)
                        {
                            if (ch.Go != null && ch.Shown) ch.Go.SetActive(vis);
                            foreach (var r in ch.Mine) if (r != null) r.shadowCastingMode = sh ? ShadowCastingMode.On : ShadowCastingMode.Off;
                        }
                    }
                }
                foreach (var ch in c.Chunks) { chunks++; if (ch.Shown) { baked++; bakedPieces += ch.Pieces.Count; } else live += ch.Pieces.Count; }
                live += c.Pending.Count;
            }
            foreach (var k in s_deadCells) s_cells.Remove(k);
            if (now > s_nextPrune) { s_nextPrune = now + 30f; s_known.RemoveWhere(w => w == null); }
            Cells = s_cells.Count; Chunks = chunks; BakedChunks = baked; BakedPieces = bakedPieces; LivePieces = live;
        }

        // Neue Teile eines Feldes in raeumlich zusammenhaengende Stuecke teilen (nach Hoehe, dann x, dann z sortiert)
        private static void FormChunks(Cell c, float now)
        {
            s_tmp.Clear();
            foreach (var w in c.Pending)
            {
                if (w == null) continue;
                if (Eligible(w)) s_tmp.Add(w); else SkippedPieces++;
            }
            c.Pending.Clear();
            if (s_tmp.Count == 0) return;
            s_tmp.Sort((a, b) =>
            {
                Vector3 pa = ((Component)a).transform.position, pb = ((Component)b).transform.position;
                int ya = Mathf.FloorToInt(pa.y / 8f), yb = Mathf.FloorToInt(pb.y / 8f);
                if (ya != yb) return ya.CompareTo(yb);
                int xa = Mathf.FloorToInt(pa.x / 8f), xb = Mathf.FloorToInt(pb.x / 8f);
                if (xa != xb) return xa.CompareTo(xb);
                return pa.z.CompareTo(pb.z);
            });
            for (int i = 0; i < s_tmp.Count; i += ChunkMax)
            {
                int cnt = Mathf.Min(ChunkMax, s_tmp.Count - i);
                var ch = new Chunk { Cell = c, LastChange = now - QuietSecs - 1f, Dirty = true };
                for (int k = 0; k < cnt; k++) { var w = s_tmp[i + k]; ch.Pieces.Add(w); s_chunkOf[w] = ch; }
                c.Chunks.Add(ch);
                if (cnt >= MinChunk) { ch.Queued = true; s_queue.Enqueue(ch); }
            }
        }

        // ------------------------------------------------------------------------------------------------ Backen
        private static readonly Type[] s_allowed =
        {
            typeof(ZNetView), typeof(Piece), typeof(WearNTear), typeof(LODGroup), typeof(Transform), typeof(MeshFilter), typeof(MeshRenderer),
            typeof(Collider), typeof(Rigidbody)
        };
        // Bausteine aus fremden Bibliotheken, die zur Laufzeit nichts tun (Name reicht, Typ ist hier nicht bekannt):
        // SimpleMeshCombine = Valheims Bauteile sind schon je Teil zu einem Modell zusammengefasst
        // Partikel (z. B. Tropfen bei nassem Holz) laufen einfach weiter - gebacken/ausgeblendet werden nur die Modelle
        private static readonly HashSet<string> s_allowedNames = new HashSet<string> { "SimpleMeshCombine", "ParticleSystem", "ParticleSystemRenderer" };
        private static readonly List<Component> s_comp = new List<Component>();

        // Nur ruhige Teile ohne eigene Logik/Animation (Wand, Boden, Dach, Balken, Stein ...)
        private static bool Eligible(WearNTear w)
        {
            if (s_ok.TryGetValue(w, out bool ok)) return ok;
            ok = true;
            s_comp.Clear();
            ((Component)w).GetComponentsInChildren(true, s_comp);
            foreach (var c in s_comp)
            {
                if (c == null) continue;
                var t = c.GetType();
                bool allowed = false;
                foreach (var a in s_allowed) if (a.IsAssignableFrom(t)) { allowed = true; break; }
                if (!allowed && s_allowedNames.Contains(t.Name)) allowed = true;
                if (c is Rigidbody rb && !rb.isKinematic) allowed = false;
                if (!allowed) { ok = false; s_blockers.TryGetValue(t.Name, out int cnt); s_blockers[t.Name] = cnt + 1; break; }
            }
            s_ok[w] = ok;
            return ok;
        }

        private static readonly List<Renderer> s_rends = new List<Renderer>();
        private static void Bake(Chunk ch)
        {
            if (ch.Cell.Near) return;    // gerade nah: spaeter
            if (Verts > MaxVerts) { VertCapHit = true; return; }
            var sw = Stopwatch.StartNew();
            DropModel(ch);
            var c = ch.Cell;
            var groups = new Dictionary<Material, List<CombineInstance>>();
            var layerOf = new Dictionary<Material, int>();
            foreach (var w in ch.Pieces)
            {
                if (w == null) continue;
                s_rends.Clear();
                var lg = ((Component)w).GetComponentInChildren<LODGroup>();
                if (lg != null)
                {
                    var lods = lg.GetLODs();
                    int li = lods.Length > 1 ? 1 : 0;      // zweite Stufe: das, was man aus der Entfernung sowieso sieht
                    if (lods.Length > 0) foreach (var r in lods[li].renderers) if (r != null && r.gameObject.activeInHierarchy) s_rends.Add(r);
                }
                else ((Component)w).GetComponentsInChildren(false, s_rends);
                foreach (var r in s_rends)
                {
                    if (!(r is MeshRenderer) || !r.enabled) continue;     // ausgeschaltete Modelle (z. B. Originale hinter einem zusammengefassten) nicht mitbacken
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = mf != null ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    if (!mesh.isReadable) { Unreadable++; continue; }
                    var mats = r.sharedMaterials;
                    for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                    {
                        var mat = mats[s]; if (mat == null) continue;
                        if (!groups.TryGetValue(mat, out var list)) { list = new List<CombineInstance>(); groups[mat] = list; layerOf[mat] = r.gameObject.layer; }
                        list.Add(new CombineInstance { mesh = mesh, subMeshIndex = s, transform = r.localToWorldMatrix });
                    }
                }
            }
            if (groups.Count == 0) { ch.Dirty = false; ch.LastChange = Time.time + 600f; return; }   // nichts Backbares (Modelle nicht lesbar)
            var root = new GameObject("RustyChunk");
            root.transform.position = c.Origin;
            Matrix4x4 toLocal = root.transform.worldToLocalMatrix;
            long vc = 0;
            foreach (var kv in groups)
            {
                var arr = kv.Value.ToArray();
                for (int i = 0; i < arr.Length; i++) arr[i].transform = toLocal * arr[i].transform;
                var mesh = new Mesh { indexFormat = IndexFormat.UInt32, name = "rusty_chunk" };
                try { mesh.CombineMeshes(arr, true, true); }
                catch (Exception e) { CrowdPlugin.Log.LogWarning("Gebaeude backen: " + e.Message); UnityEngine.Object.Destroy(mesh); continue; }
                var go = new GameObject("m"); go.layer = layerOf[kv.Key];
                go.transform.SetParent(root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = kv.Key;
                mr.shadowCastingMode = c.Shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                mr.receiveShadows = true;
                ch.Mine.Add(mr); vc += mesh.vertexCount; Models++;
            }
            if (ch.Mine.Count == 0) { UnityEngine.Object.Destroy(root); ch.Dirty = false; ch.LastChange = Time.time + 600f; return; }
            root.SetActive(false);
            ch.Go = root; ch.VertCount = vc; Verts += vc;
            ch.Dirty = false;
            Bakes++;
            Show(ch);
            double ms = sw.Elapsed.TotalMilliseconds; BakeMsSum += ms; if (ms > BakeMsMax) BakeMsMax = ms;
        }

        // Modell an, Einzelteile aus
        private static void Show(Chunk ch)
        {
            if (ch.Shown || ch.Go == null) return;
            ch.Off.Clear(); ch.LodOff.Clear();
            foreach (var w in ch.Pieces)
            {
                if (w == null) continue;
                var lg = ((Component)w).GetComponentInChildren<LODGroup>();
                if (lg != null && lg.enabled) { lg.enabled = false; ch.LodOff.Add(lg); }
                s_rends.Clear();
                ((Component)w).GetComponentsInChildren(false, s_rends);
                foreach (var r in s_rends) if (r is MeshRenderer && r.enabled) { r.enabled = false; ch.Off.Add(r); }   // nur Modelle, Partikel bleiben
            }
            ch.Go.SetActive(ch.Cell.Visible);
            ch.Shown = true;
        }

        // Modell aus, Einzelteile an (das Modell bleibt im Speicher, falls es noch passt)
        private static void Hide(Chunk ch)
        {
            if (!ch.Shown) return;
            foreach (var r in ch.Off) if (r != null) r.enabled = true;
            foreach (var g in ch.LodOff) if (g != null) g.enabled = true;
            ch.Off.Clear(); ch.LodOff.Clear();
            if (ch.Go != null) ch.Go.SetActive(false);
            ch.Shown = false;
        }

        private static void DropModel(Chunk ch)
        {
            Hide(ch);
            foreach (var r in ch.Mine) { if (r == null) continue; var mf = r.GetComponent<MeshFilter>(); if (mf != null && mf.sharedMesh != null) UnityEngine.Object.Destroy(mf.sharedMesh); Models--; }
            ch.Mine.Clear();
            Verts -= ch.VertCount; ch.VertCount = 0;
            if (ch.Go != null) UnityEngine.Object.Destroy(ch.Go);
            ch.Go = null;
        }

        private static void ResetAll()
        {
            foreach (var c in s_cells.Values) foreach (var ch in c.Chunks) DropModel(ch);
            s_cells.Clear(); s_chunkOf.Clear(); s_known.Clear(); s_ok.Clear(); s_queue.Clear();
            Verts = 0; Models = 0;
        }

        public static void LogStats()
        {
            var top = new List<KeyValuePair<string, int>>(s_blockers);
            top.Sort((a, b) => b.Value.CompareTo(a.Value));
            string bl = "";
            for (int i = 0; i < top.Count && i < 6; i++) bl += (i > 0 ? ", " : "") + top[i].Key + " " + top[i].Value;
            CrowdPlugin.Log.LogInfo("Gebaeude backen: Felder " + Cells + ", Stuecke " + Chunks + " (gebacken " + BakedChunks + " mit " + BakedPieces + " Teilen), einzeln " + LivePieces
                + ", Modelle " + Models + " (" + (Verts / 1000) + "k Punkte" + (VertCapHit ? ", OBERGRENZE erreicht" : "") + "), nicht lesbar " + Unreadable + ", nicht backbar " + SkippedPieces
                + ", gebacken " + Bakes + ", Stueck aufgeloest " + Punches + ", nah ausgeblendet/wieder an " + NearHides + "/" + Reshows
                + ", Backen max " + BakeMsMax.ToString("0.0") + " ms, Schnitt " + (Bakes > 0 ? (BakeMsSum / Bakes).ToString("0.00") : "-") + " ms" + (bl.Length > 0 ? " | bleiben einzeln wegen: " + bl : ""));
        }
    }

    public static class PieceBatchPatches
    {
        [HarmonyPatch(typeof(WearNTear), "RPC_Damage"), HarmonyPostfix] private static void D(WearNTear __instance) => PieceBatch.Touch(__instance);
        [HarmonyPatch(typeof(WearNTear), "RPC_HealthChanged"), HarmonyPostfix] private static void H(WearNTear __instance) => PieceBatch.Touch(__instance);
        [HarmonyPatch(typeof(WearNTear), "RPC_Repair"), HarmonyPostfix] private static void R(WearNTear __instance) => PieceBatch.Touch(__instance);
        [HarmonyPatch(typeof(WearNTear), "RPC_Remove"), HarmonyPrefix] private static void X(WearNTear __instance) => PieceBatch.Touch(__instance);
    }
}
