using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // "Geister": ferne Spieler ganz OHNE Spielobjekt. Valheim erzeugt fuer jeden Spieler in Reichweite ein komplettes
    // Player-Objekt (Hunderte Bauteile, Skripte, Physik, Stoff). Kommt eine Armee von 1000 Mann ueber den Huegel,
    // sind das 1000 Erzeugungen in wenigen Sekunden -> 10-15 s Ruckeln (gemessen: 14-50 FPS, Frames bis 180 ms).
    // Hier: nur die naechsten InstMax (in InstDist) bekommen ein echtes Objekt (Treffer/Pfeile brauchen Collider),
    // alle anderen werden direkt aus den CrowdNet-Daten als Impostor gezeichnet. Das Aussehen baut ein einziges
    // unsichtbares "Anprobe"-Objekt aus der Ausruestung im Spieler-Objekt (ZDO) und merkt es sich pro Ausruestung.
    public partial class CrowdLod
    {
        private readonly Dictionary<ZDOID, PState> m_ghosts = new Dictionary<ZDOID, PState>();
        private readonly HashSet<ZDOID> m_instSet = new HashSet<ZDOID>();
        private readonly Dictionary<int, List<ImpostorSystem.PartInst>> m_lookCache = new Dictionary<int, List<ImpostorSystem.PartInst>>();
        private readonly Dictionary<int, float> m_lookFailedAt = new Dictionary<int, float>();
        private readonly Queue<PState> m_release = new Queue<PState>();
        private readonly List<ZDOID> m_ghostRemove = new List<ZDOID>();
        private static readonly int s_playerPrefab = "Player".GetStableHashCode();
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> s_sceneInst =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");

        // mehrere Anprobe-Figuren parallel: eine Armee mit 1000 verschiedenen Ausruestungen ist sonst erst nach ~30 s komplett
        private class Probe { public PState St; public int Hash; public float Since; public int DressFrame; }
        private readonly List<Probe> m_probes = new List<Probe>();
        private Player m_probe;            // erste Figur (nur als "bereit"-Merker)
        private bool m_probeFailed;
        private Matrix4x4 m_ghostVisLocal = Matrix4x4.identity;
        private const int ProbeCount = 3;
        // Ersatz-Aussehen pro Koerper (Mann/Frau), bis das echte fertig ist -> kein Geist bleibt unsichtbar
        private readonly Dictionary<int, List<ImpostorSystem.PartInst>> m_fallback = new Dictionary<int, List<ImpostorSystem.PartInst>>();
        public int LookAttempts, LookTimeouts, LookBuildFalse, GhostsDrawable, GhostHashes;
        private int m_createdFrame = -1, m_createdCount;
        public int GhostCount, InstCount, LooksBuilt, Released, CreatesBlocked, NoZdoGhosts;

        public bool GhostsOn => S.Any && S.Impostor && S.Dormant && S.Ghosts && ImpostorSystem.I.Ready && CrowdNetClient.Active && m_probe != null;

        // ---------------------------------------------------------------- Erzeugen erlauben / verhindern
        // Von ZNetScene.CreateObject: true = dieses Spieler-Objekt (noch) nicht erzeugen, bleibt ein Geist
        // Wo der Reiter gerade gezeichnet wird (Geist, echte Figur oder Netz-Vorhersage)
        public bool TryRiderPose(ZDOID id, out Vector3 pos, out Quaternion rot)
        {
            if (m_ghosts.TryGetValue(id, out var g) && g.Ghost) { pos = g.DrawPos; rot = g.DrawRot; return true; }
            foreach (var st in m_states.Values)
            {
                if (st.Zdo == null || st.Zdo.m_uid != id || st.P == null) continue;
                pos = st.P.transform.position; rot = st.P.transform.rotation; return true;
            }
            if (CrowdNetClient.States.TryGetValue(id, out var c))
            {
                pos = c.Predict(Time.time); rot = Quaternion.Euler(0f, c.DrawYaw, 0f); return true;
            }
            pos = Vector3.zero; rot = Quaternion.identity; return false;
        }

        // Ohne Seiteneffekte: wird dieser Spieler gerade NUR als Geist gezeigt (kein Spielobjekt gewollt)?
        public bool IsGhostOnly(ZDO zdo)
        {
            if (!GhostsOn || zdo == null || zdo.GetPrefab() != s_playerPrefab || zdo.IsOwner()) return false;
            return CrowdNetClient.States.ContainsKey(zdo.m_uid) && !m_instSet.Contains(zdo.m_uid);
        }

        public bool BlockCreate(ZDO zdo)
        {
            if (!GhostsOn || zdo == null || zdo.GetPrefab() != s_playerPrefab || zdo.IsOwner()) return false;
            if (!CrowdNetClient.States.ContainsKey(zdo.m_uid)) return false;
            if (!m_instSet.Contains(zdo.m_uid)) { CreatesBlocked++; return true; }
            if (Time.frameCount != m_createdFrame) { m_createdFrame = Time.frameCount; m_createdCount = 0; }
            if (m_createdCount >= 3) return true;           // hoechstens 3 neue Spieler pro Frame
            m_createdCount++;
            return false;
        }

        // Direkt nach dem Erzeugen: sofort einordnen und (falls fern) vom Geist uebernehmen, damit nichts aufblitzt
        public void OnCreated(ZDO zdo, GameObject go)
        {
            if (go == null || zdo == null || !S.Any || zdo.GetPrefab() != s_playerPrefab) return;
            var p = go.GetComponent<Player>();
            if (p == null || p == Player.m_localPlayer || m_states.ContainsKey(p)) return;
            if (!m_ghosts.TryGetValue(zdo.m_uid, out var g)) return;
            var st = Create(p);
            if (st == null) return;
            m_states[p] = st;
            if (st.Vis != null) ByVis[st.Vis] = st;
            if (st.Cae != null) ByCae[st.Cae] = st;
            if (st.Zsa != null) ByZsa[st.Zsa] = st;
            st.Crowd = g.Crowd;
            st.Seen = true;
            float now = Time.time;
            st.Inited = true;
            st.EquipHash = g.EquipHash; st.EquipRev = zdo.DataRevision;
            RefreshParts(st);
            st.NextRefresh = now + 20f;
            st.PendLeft = 2; st.PendAt = now + 0.4f;    // Ausruestung haengt VisEquipment erst im naechsten Frame an
            bool real = m_realSet.Contains(zdo.m_uid);
            if (!real && g.Imp.Count > 0 && st.Anim != null)
            {
                st.Imp.Clear(); st.Imp.AddRange(g.Imp);
                EnterImpostor(st, now);
                st.DrawPos = g.DrawPos; st.DrawRot = g.DrawRot;
                st.ImpPhase = g.ImpPhase; st.ImpSpeed = g.ImpSpeed;
                st.ActionClip = g.ActionClip; st.ActionT = g.ActionT; st.ActionStart = g.ActionStart;
            }
            m_ghosts.Remove(zdo.m_uid);
            g.ImpOn = false;                 // steht noch in der Liste bis zur naechsten Einordnung -> nicht doppelt zeichnen
            m_byZdo[zdo.m_uid] = st;
            st.Zdo = zdo;
            m_list.Add(st);
        }

        private readonly HashSet<ZDOID> m_realSet = new HashSet<ZDOID>();
        private static readonly HashSet<int> s_hs = new HashSet<int>();

        // ---------------------------------------------------------------- Geister pflegen (aus UpdateTiers)
        private void SyncGhosts(float now)
        {
            if (!GhostsOn) { if (m_ghosts.Count > 0) ClearGhosts(); return; }
            var man = ZDOMan.instance;
            if (man == null) return;
            foreach (var g in m_ghosts.Values) g.Seen = false;
            NoZdoGhosts = 0;
            foreach (var kv in CrowdNetClient.States)
            {
                var id = kv.Key; var c = kv.Value;
                if (now - c.Time > 10f) continue;                      // laenger nichts gehoert: weg/ausser Reichweite (Server meldet sich spaetestens alle 5 s)
                if (m_byZdo.TryGetValue(id, out var have) && !have.Ghost && have.P != null) continue;   // hat ein echtes Objekt
                if (!m_ghosts.TryGetValue(id, out var g))
                {
                    // Volles Spieler-Objekt fehlt evtl. noch: der Server schickt es an Fernere gedrosselt (beim Beitritt
                    // von 900 Leuten dauerte das ~60 s, so lange waren die Neuen unsichtbar). Jetzt: sofort als Geist mit
                    // Standard-Aussehen zeichnen, das echte Aussehen kommt nach, sobald das Objekt da ist.
                    var zdo = man.GetZDO(id);
                    if (zdo != null && (zdo.IsOwner() || zdo.GetPrefab() != s_playerPrefab)) continue;
                    var sc = ZNetScene.instance;
                    if (zdo != null && sc != null && sc.HaveInstance(zdo)) continue;  // Objekt existiert schon (wird gleich eingeordnet)
                    g = new PState { Ghost = true, Id = id, ImpOn = true, Dormant = true, Zdo = zdo, Crowd = c, VisLocal = m_ghostVisLocal };
                    g.DrawPos = c.Predict(now);
                    g.DrawRot = Quaternion.Euler(0f, c.DrawYaw, 0f);
                    g.ImpRoot = Matrix4x4.TRS(g.DrawPos, g.DrawRot, Vector3.one) * g.VisLocal;
                    m_ghosts[id] = g;
                }
                g.Seen = true;
                g.Crowd = c;
                if (g.Zdo == null || !g.Zdo.IsValid())
                {
                    g.Zdo = man.GetZDO(id);
                    if (g.Zdo == null)
                    {
                        if (g.Inited) { g.Seen = false; continue; }      // hatte schon ein Objekt, das jetzt geloescht ist: Spieler ist weg
                        if (g.Imp.Count == 0)
                        {
                            List<ImpostorSystem.PartInst> fb0;
                            if (m_fallback.TryGetValue((int)(id.ID & 1u), out fb0) || m_fallback.TryGetValue(0, out fb0)) { g.Imp.AddRange(fb0); g.LookFallback = true; }
                            else foreach (var fbv in m_fallback.Values) { g.Imp.AddRange(fbv); g.LookFallback = true; break; }
                        }
                        NoZdoGhosts++;
                        continue;
                    }
                    if (g.Zdo.IsOwner() || g.Zdo.GetPrefab() != s_playerPrefab) { g.Zdo = null; g.Seen = false; continue; }
                }
                if (!g.Inited || g.Zdo.DataRevision != g.EquipRev)
                {
                    g.EquipRev = g.Zdo.DataRevision;
                    int eh = EquipHashOf(g.Zdo);
                    if (!g.Inited || eh != g.EquipHash) { g.EquipHash = eh; g.Imp.Clear(); }
                    g.Inited = true;
                }
                if ((g.Imp.Count == 0 || g.LookFallback) && m_lookCache.TryGetValue(g.EquipHash, out var parts)) { g.Imp.Clear(); g.Imp.AddRange(parts); g.LookFallback = false; }
                else if (g.Imp.Count == 0 && g.Zdo != null && m_fallback.TryGetValue(g.Zdo.GetInt(ZDOVars.s_modelIndex, 0), out var fb)) { g.Imp.AddRange(fb); g.LookFallback = true; }
            }
            m_ghostRemove.Clear();
            foreach (var kv in m_ghosts) if (!kv.Value.Seen) m_ghostRemove.Add(kv.Key);
            GhostsDrawable = 0; s_hs.Clear();
            foreach (var g in m_ghosts.Values) { if (g.Imp.Count > 0 && !g.LookFallback) GhostsDrawable++; s_hs.Add(g.EquipHash); }
            GhostHashes = s_hs.Count;
            foreach (var id in m_ghostRemove) m_ghosts.Remove(id);
        }

        private void ClearGhosts()
        {
            m_ghosts.Clear();
            m_instSet.Clear();
            m_realSet.Clear();
            m_release.Clear();
        }

        // ---------------------------------------------------------------- pro Frame: Objekte abbauen, Aussehen bauen
        private void GhostFrame(float now)
        {
            if (!S.Any || !S.Impostor) return;
            if (m_probes.Count < ProbeCount && !m_probeFailed && ImpostorSystem.I.Ready && ZNetScene.instance != null) MakeProbe();
            if (!GhostsOn) return;
            // ferne echte Objekte abbauen (Geist uebernimmt) - verteilt, nicht alle auf einmal
            for (int n = 0; n < 3 && m_release.Count > 0; n++) Release(m_release.Dequeue());
            // Aussehen bauen kostet pro Stueck einige ms (Ausruestung anziehen + backen). Wenn 1000 Neue auftauchen,
            // lief das vorher mit 3 Figuren gleichzeitig und drueckte 10+ s lang auf 40-60 FPS. Jetzt: hoechstens eine
            // Figur pro Frame anziehen, und nur wenn der letzte Frame schnell war (sonst mindestens 5 pro Sekunde).
            bool canDress = (Time.unscaledDeltaTime < 0.018f && now - m_lastDressAt > 0.008f) || now - m_lastDressAt > 0.2f;
            for (int i = 0; i < m_probes.Count; i++) BuildOneLook(m_probes[i], now, ref canDress);
        }
        private float m_lastDressAt = -1f;

        private void Release(PState st)
        {
            if (st == null || st.P == null) return;
            var nv = st.Nview != null ? st.Nview : st.P.GetComponent<ZNetView>();
            var zdo = nv != null ? nv.GetZDO() : null;
            if (zdo == null || zdo.IsOwner() || st.Crowd == null) return;
            if (m_instSet.Contains(zdo.m_uid)) { st.NotInstSince = -1f; return; }   // wird doch wieder gebraucht
            var g = new PState { Ghost = true, Id = zdo.m_uid, ImpOn = true, Dormant = true, Zdo = zdo, Crowd = st.Crowd, VisLocal = m_ghostVisLocal, Inited = true, EquipHash = st.EquipHash, EquipRev = zdo.DataRevision };
            g.DrawPos = st.ImpOn ? st.DrawPos : st.P.transform.position;
            g.DrawRot = st.ImpOn ? st.DrawRot : st.P.transform.rotation;
            g.ImpPhase = st.ImpPhase; g.ImpSpeed = st.ImpSpeed; g.ActionClip = st.ActionClip; g.ActionT = st.ActionT; g.ActionStart = st.ActionStart;
            g.ImpRoot = Matrix4x4.TRS(g.DrawPos, g.DrawRot, Vector3.one) * g.VisLocal;
            if (st.ImpOn && st.Imp.Count > 0)
            {
                g.Imp.AddRange(st.Imp);
                if (!m_lookCache.ContainsKey(st.EquipHash)) m_lookCache[st.EquipHash] = new List<ImpostorSystem.PartInst>(st.Imp);
                int mi = zdo.GetInt(ZDOVars.s_modelIndex, 0);
                if (!m_fallback.ContainsKey(mi)) m_fallback[mi] = new List<ImpostorSystem.PartInst>(st.Imp);
            }
            else if (m_lookCache.TryGetValue(st.EquipHash, out var parts)) g.Imp.AddRange(parts);
            m_ghosts[zdo.m_uid] = g;
            m_byZdo[zdo.m_uid] = g;
            m_list.Add(g);                   // sofort zeichnen, nicht erst bei der naechsten Einordnung
            // aus unserer Verwaltung nehmen und Objekt so abbauen, wie Valheim es beim Verlassen des Gebiets tut
            if ((object)st.Vis != null) ByVis.Remove(st.Vis);
            if ((object)st.Cae != null) ByCae.Remove(st.Cae);
            if ((object)st.Zsa != null) ByZsa.Remove(st.Zsa);
            m_states.Remove(st.P);
            var sc = ZNetScene.instance;
            nv.ResetZDO();
            if (sc != null) s_sceneInst(sc).Remove(zdo);
            // Valheim legt pro Spieler-Objekt eigene Material-Kopien an (Hautfarbe, Ruestungs-Texturen, Schild-/Umhang-Muster) und gibt sie
            // nie selbst frei - Unity raeumt sie erst beim grossen Aufraeumen weg (Valheim: alle 60 min). Im Original egal, hier werden
            // aber pro Sekunde mehrere Spieler-Objekte auf- und abgebaut -> der Speicher waechst stetig. Also die Kopien DIESES Objekts mitnehmen.
            int own = MatFix ? CollectOwnMats(st.P.gameObject) : 0;
            UnityEngine.Object.Destroy(st.P.gameObject);
            if (own > 0) { foreach (var m in s_relOwn) UnityEngine.Object.Destroy(m); MatsFreed += own; s_relOwn.Clear(); }
            st.P = null;
            Released++;
        }

        public static bool MatFix = true;          // -crowd_matfix 0 = aus (zum Vergleichen)

        public static int MatsFreed;
        private static readonly List<Renderer> s_relRend = new List<Renderer>();
        private static readonly List<Material> s_relMats = new List<Material>();
        private static readonly HashSet<Material> s_relOwn = new HashSet<Material>();
        // nur Kopien, die Unity beim Zugriff auf renderer.material(s) selbst angelegt hat: zur Laufzeit entstanden (negative Kennung)
        // und so benannt ("... (Instance)"). Gemeinsame Materialien aus den Spieldaten und unsere eigenen ("..._imp") bleiben unberuehrt.
        private static int CollectOwnMats(GameObject go)
        {
            s_relOwn.Clear();
            try
            {
                go.GetComponentsInChildren(true, s_relRend);
                for (int i = 0; i < s_relRend.Count; i++)
                {
                    var r = s_relRend[i];
                    if (r == null) continue;
                    r.GetSharedMaterials(s_relMats);
                    for (int k = 0; k < s_relMats.Count; k++)
                    {
                        var m = s_relMats[k];
                        if (m != null && m.GetInstanceID() < 0 && m.name.EndsWith(" (Instance)", StringComparison.Ordinal)) s_relOwn.Add(m);
                    }
                }
            }
            catch { s_relOwn.Clear(); }
            s_relRend.Clear(); s_relMats.Clear();
            return s_relOwn.Count;
        }


        // ---------------------------------------------------------------- Anprobe: Aussehen aus der Ausruestung bauen
        private void MakeProbe()
        {
            try
            {
                var prefab = ZNetScene.instance.GetPrefab("Player");
                if (prefab == null) { m_probeFailed = true; return; }
                GameObject go;
                ZNetView.m_forceDisableInit = true;
                try { go = UnityEngine.Object.Instantiate(prefab, new Vector3(0f, -6000f, 0f), Quaternion.identity); }
                finally { ZNetView.m_forceDisableInit = false; }
                go.name = "RustyCrowd_Anprobe";
                var p = go.GetComponent<Player>();
                // Nicht als Spieler zaehlen, keine Skripte ausser dem Aussehen
                Player.GetAllPlayers().Remove(p);
                Character.GetAllCharacters().Remove(p);
                foreach (var b in go.GetComponentsInChildren<MonoBehaviour>(true))
                    if (!(b is VisEquipment)) b.enabled = false;
                var anim = go.GetComponentInChildren<Animator>();
                if (anim != null) anim.enabled = false;
                var rb = go.GetComponent<Rigidbody>();
                if (rb != null) { rb.isKinematic = true; rb.useGravity = false; }
                foreach (var col in go.GetComponentsInChildren<Collider>(true)) col.enabled = false;
                go.transform.position = new Vector3(m_probes.Count * 10f, -6000f, 0f);
                var pst = new PState { P = p, Anim = anim, Vis = go.GetComponent<VisEquipment>() };
                pst.Body = pst.Vis != null ? pst.Vis.m_bodyModel : null;
                m_probes.Add(new Probe { St = pst });
                if (m_probe == null)
                {
                    m_probe = p;
                    if (anim != null) m_ghostVisLocal = go.transform.worldToLocalMatrix * anim.transform.localToWorldMatrix;
                    CrowdPlugin.Log.LogInfo("Crowd: Anprobe-Figur fuer ferne Spieler bereit");
                }
            }
            catch (Exception e)
            {
                m_probeFailed = true;
                CrowdPlugin.Log.LogWarning("Crowd: Anprobe-Figur geht nicht, ferne Spieler bleiben echte Objekte: " + e.Message);
            }
        }

        private bool Busy(int hash)
        {
            foreach (var pr in m_probes) if (pr.Hash == hash) return true;
            return false;
        }

        private void BuildOneLook(Probe pr, float now, ref bool canDress)
        {
            if (pr.Hash != 0)
            {
                bool still = false;
                foreach (var g in m_ghosts.Values) if (g.EquipHash == pr.Hash && (g.Imp.Count == 0 || g.LookFallback)) { still = true; break; }
                if (!still || m_lookCache.ContainsKey(pr.Hash)) { pr.Hash = 0; }
                else if (now - pr.Since > 4f) { m_lookFailedAt[pr.Hash] = now; LookTimeouts++; pr.Hash = 0; }
            }
            if (pr.Hash == 0)
            {
                // naechster Geist ohne eigenes Aussehen (Liste ist nach Entfernung sortiert)
                PState want = null;
                for (int i = 0; i < m_list.Count; i++)
                {
                    var g = m_list[i];
                    if (!g.Ghost || (g.Imp.Count > 0 && !g.LookFallback) || g.Zdo == null) continue;
                    if (m_lookCache.ContainsKey(g.EquipHash) || Busy(g.EquipHash)) continue;
                    if (m_lookFailedAt.TryGetValue(g.EquipHash, out float ft) && now - ft < 10f) continue;
                    want = g; break;
                }
                if (want == null) return;
                if (!canDress) return;
                canDress = false;
                m_lastDressAt = now;
                pr.Hash = want.EquipHash;
                pr.Since = now;
                Dress(pr.St, want.Zdo);
                pr.DressFrame = Time.frameCount;
                LookAttempts++;
                return;                       // alte Anbauteile verschwinden erst am Frame-Ende -> naechsten Frame einsammeln
            }
            if (Time.frameCount <= pr.DressFrame) return;
            try
            {
                RefreshParts(pr.St);
                var parts = new List<ImpostorSystem.PartInst>();
                if (!ImpostorSystem.I.Build(pr.St, parts)) { LookBuildFalse++; return; }       // Teile werden noch gebacken -> naechster Frame
                m_lookCache[pr.Hash] = parts;
                LooksBuilt++;
                int mi = pr.St.Vis != null ? pr.St.Vis.GetModelIndex() : 0;
                if (!m_fallback.ContainsKey(mi)) m_fallback[mi] = parts;
                foreach (var g in m_ghosts.Values)
                    if (g.EquipHash == pr.Hash && (g.Imp.Count == 0 || g.LookFallback)) { g.Imp.Clear(); g.Imp.AddRange(parts); g.LookFallback = false; }
                pr.Hash = 0;
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Crowd: Aussehen bauen: " + e.Message); m_lookFailedAt[pr.Hash] = now; pr.Hash = 0; }
        }

        // Anprobe-Figur genauso anziehen wie den fernen Spieler (Werte aus seinem Spieler-Objekt)
        private void Dress(PState probe, ZDO z)
        {
            var v = probe.Vis;
            if (v == null) return;
            v.SetModel(z.GetInt(ZDOVars.s_modelIndex, 0));
            v.SetSkinColor(z.GetVec3(ZDOVars.s_skinColor, Vector3.one));
            v.SetHairColor(z.GetVec3(ZDOVars.s_hairColor, Vector3.one));
            v.SetLeftItem(z.GetInt(ZDOVars.s_leftItem, 0), z.GetInt(ZDOVars.s_leftItemVariant, 0), z.GetInt(ZDOVars.s_leftItemQuality, 0));
            v.SetRightItem(z.GetInt(ZDOVars.s_rightItem, 0), z.GetInt(ZDOVars.s_rightItemQuality, 0));
            v.SetLeftBackItem(z.GetInt(ZDOVars.s_leftBackItem, 0), z.GetInt(ZDOVars.s_leftBackItemVariant, 0), z.GetInt(ZDOVars.s_leftBackItemQuality, 0));
            v.SetRightBackItem(z.GetInt(ZDOVars.s_rightBackItem, 0), z.GetInt(ZDOVars.s_rightBackItemQuality, 0));
            v.SetChestItem(z.GetInt(ZDOVars.s_chestItem, 0));
            v.SetLegItem(z.GetInt(ZDOVars.s_legItem, 0));
            v.SetHelmetItem(z.GetInt(ZDOVars.s_helmetItem, 0));
            v.SetShoulderItem(z.GetInt(ZDOVars.s_shoulderItem, 0), z.GetInt(ZDOVars.s_shoulderItemVariant, 0), z.GetInt(ZDOVars.s_shoulderItemQuality, 0));
            v.SetUtilityItem(z.GetInt(ZDOVars.s_utilityItem, 0));
            v.SetBeardItem(z.GetBool(ZDOVars.s_noBeard, false) ? 0 : z.GetInt(ZDOVars.s_beardItem, 0));
            v.SetHairItem(z.GetBool(ZDOVars.s_noHair, false) ? 0 : z.GetInt(ZDOVars.s_hairItem, 0));
            v.CustomUpdate(0f, Time.time);
        }

        // ---------------------------------------------------------------- fuer Messung/Kamera
        public int CountNear(Vector3 pos, float r)
        {
            int n = 0; float r2 = r * r;
            foreach (var st in m_states.Values) if (st.P != null && (st.P.transform.position - pos).sqrMagnitude < r2) n++;
            foreach (var g in m_ghosts.Values) if ((g.DrawPos - pos).sqrMagnitude < r2) n++;
            return n;
        }

        // Kennung + gezeichnete Position jeder Figur (echte Figuren und Impostor)
        public void ForEachDrawn(Action<ZDOID, Vector3> f)
        {
            foreach (var st in m_states.Values) if (st.P != null && st.Zdo != null) f(st.Zdo.m_uid, st.Dormant ? st.DrawPos : st.P.transform.position);
            foreach (var kv in m_ghosts) f(kv.Key, kv.Value.DrawPos);
        }
        public IEnumerable<Vector3> AllPositions()
        {
            foreach (var st in m_states.Values) if (st.P != null) yield return st.P.transform.position;
            foreach (var g in m_ghosts.Values) yield return g.DrawPos;
        }
    }

    // Treffer von Spielern, die hier nur als Geist existieren (kein Spielobjekt). Valheim rechnet Schaden beim Besitzer des
    // Getroffenen aus und VERWIRFT jeden Treffer, dessen Angreifer es dort nicht als Objekt findet (Character.RPC_Damage:
    // "HaveAttacker && attacker == null -> return"). In Vanilla trifft das nur Angreifer ausserhalb des geladenen Gebiets.
    // Mit Geistern sind aber nur die naechsten ~150 Spieler echte Objekte: in grossen Kaempfen zaehlten Treffer aller anderen
    // einfach nicht - ein Boss, um den 500 Leute stehen, bekam nur Schaden von denen, die beim Besitzer des Bosses gerade
    // "echt" waren, und vom Server zusammengefasste Treffer (Angreifer = wer am meisten Schaden machte) fielen ganz weg.
    // Hier: ist der Angreifer ein bekannter Spieler ohne Objekt, zaehlt der Treffer - als Schaden ohne Angreifer-Objekt
    // (das Monster dreht sich nicht zu ihm um, keine Kill-Statistik). Die PvP-Regeln, die Valheim sonst am Angreifer-Objekt
    // prueft, gelten weiter: PvP aus = kein Schaden von Spielern, dazu Spawn-Schutz und Schutzzone.
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    internal static class GhostHitPatch
    {
        public static long Counted, PvpBlocked;
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Character __instance, HitData hit, ZNetView ___m_nview)
        {
            try
            {
                if (hit == null || hit.m_attacker.IsNone() || !CrowdNetClient.Active) return true;
                if (___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return true;
                var scene = ZNetScene.instance;
                if (scene == null || scene.FindInstance(hit.m_attacker) != null) return true;              // Angreifer ist da: Vanilla
                if (!CrowdNetClient.States.TryGetValue(hit.m_attacker, out var who)) return true;           // kein bekannter Spieler: Vanilla (verwirft)
                if (__instance.IsPlayer())
                {
                    if (!__instance.IsPVPEnabled() && !hit.m_ignorePVP) { PvpBlocked++; return false; }
                    if ((object)__instance == Player.m_localPlayer && (SpawnGuard.IsProtected || SpawnGuard.InZone || (who != null && SpawnGuard.InSafeZone(who.Pos)))) { SpawnGuard.Blocked++; PvpBlocked++; return false; }
                }
                hit.m_attacker = ZDOID.None;
                Counted++;
            }
            catch (Exception e) { if (s_err++ < 3) CrowdPlugin.Log.LogWarning("Geister-Treffer: " + e.Message); }
            return true;
        }
        private static int s_err;
    }

    // Valheim fragt uns, bevor es ein Spieler-Objekt erzeugt
    [HarmonyPatch(typeof(ZNetScene), "CreateObject")]
    internal static class GhostCreatePatch
    {
        private static bool Prefix(ZDO zdo, ref GameObject __result)
        {
            if (BlockTest.On && BlockTest.Hit(zdo)) { __result = null; return false; }
            var lod = CrowdLod.I;
            if (lod != null && lod.BlockCreate(zdo)) { __result = null; return false; }
            return true;
        }

        private static void Postfix(ZDO zdo, GameObject __result)
        {
            if (__result == null) return;
            try { CrowdMounts.OnCreated(zdo, __result); } catch { }
            try { FigureVisPatch.OnCreated(zdo, __result); } catch { }
            try { CrowdLod.I?.OnCreated(zdo, __result); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Crowd: OnCreated: " + e.Message); }
        }
    }

    // 12.12. nur Test (Director "blockcreate"): bestimmte Objekte nie erzeugen, um den Ladebildschirm-Haenger nachzustellen
    internal static class BlockTest
    {
        public static bool On; public static float X, Z, R; public static string Part = ""; public static int Blocked;
        public static bool Hit(ZDO zdo)
        {
            if (zdo == null) return false;
            var p = zdo.GetPosition(); float dx = p.x - X, dz = p.z - Z;
            if (dx * dx + dz * dz > R * R) return false;
            if (Part.Length > 0)
            {
                var go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(zdo.GetPrefab()) : null;
                if (go == null || go.name.IndexOf(Part, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            if (zdo.GetPrefab() == "Player".GetStableHashCode()) return false;
            Blocked++; return true;
        }
    }
}
