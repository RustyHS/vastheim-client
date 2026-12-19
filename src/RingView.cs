using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // 11.12.: Die drei Ringe sichtbar machen (Konzept 2.4) - der Server schickt die Radien ("ringin", "ringmid") und Namen ("ringnames").
    //  - Karte und Minimap: zwei Kreise (innen golden, Mitte rot) direkt in die Kartentextur gemalt
    //  - Grenzuebertritt: grosser Text in der Mitte (wie ein neues Biom)
    //  - HUD: eine dezente Zeile oben (Ring + Regel)
    //  - Grenze in der Welt: in der Naehe der Linie (35 m) stehen die Leuchtpunkte des Vanilla-Wards entlang des Kreises
    public class RingView : MonoBehaviour
    {
        public static float InnerR, MiddleR;
        public static string[] Names = { "Innangard", "The Mark", "Utangard" };
        public static int Version;
        public static bool HudLine = true, Border = true;
        private static readonly string[] Rule = { "no pvp", "pvp · plots are safe · raids", "pvp · nothing is safe" };
        private static readonly string[] Enter = { "no one can attack you here", "pvp is on - only your own plot is safe", "lawless land - pvp everywhere, no protection" };

        public static void SetFromServer(string k, string v)
        {
            var ci = CultureInfo.InvariantCulture;
            if (k == "ringin") InnerR = float.Parse(v, ci);
            else if (k == "ringmid") MiddleR = float.Parse(v, ci);
            else if (k == "ringnames") { var p = (v ?? "").Split('|'); if (p.Length == 3) Names = p; }
            Version++;
        }
        public static void ClearFromServer() { InnerR = 0f; MiddleR = 0f; Version++; }
        public static bool On => InnerR > 0f;
        public static int RingAt(Vector3 p)
        {
            float d2 = p.x * p.x + p.z * p.z;
            if (d2 < InnerR * InnerR) return 0;
            if (MiddleR > 0f && d2 < MiddleR * MiddleR) return 1;
            return 2;
        }

        private float m_next; private int m_ring = -1; private float m_ringSince; private int m_mapVersion = -1;
        private GUIStyle m_style, m_shadow;

        private void Update()
        {
            if (Time.unscaledTime < m_next) return;
            m_next = Time.unscaledTime + 0.25f;
            try { MapCircles(); } catch (Exception e) { if (s_mapErr++ < 3) CrowdPlugin.Log.LogWarning("Ringe auf der Karte: " + e.Message); }
            var me = Player.m_localPlayer;
            if (!On || me == null || me.IsDead()) { HidePosts(); return; }
            Vector3 pos = me.transform.position;
            // Grenzuebertritt (5 m Luft, damit es an der Linie nicht flackert)
            int r = RingAt(pos);
            if (r != m_ring)
            {
                bool clear = m_ring < 0 || Mathf.Abs(Mathf.Sqrt(pos.x * pos.x + pos.z * pos.z) - NearestR(pos)) > 5f;
                if (clear)
                {
                    int was = m_ring; m_ring = r; m_ringSince = Time.unscaledTime;
                    if (was >= 0)
                    {
                        CrowdPlugin.Log.LogInfo("Ring gewechselt: " + Names[was] + " -> " + Names[r]);
                        try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, Names[r].ToUpperInvariant() + "\n" + Enter[r]); } catch { }
                    }
                }
            }
            try { if (Border) Posts(pos); else HidePosts(); } catch (Exception e) { if (s_postErr++ < 3) CrowdPlugin.Log.LogWarning("Ring-Grenze: " + e.Message); }
        }
        private static int s_mapErr, s_postErr;
        private static float NearestR(Vector3 p)
        {
            float d = Mathf.Sqrt(p.x * p.x + p.z * p.z);
            float a = Mathf.Abs(d - InnerR), b = MiddleR > 0f ? Mathf.Abs(d - MiddleR) : float.MaxValue;
            return a < b ? InnerR : MiddleR;
        }

        // ------------------------------------------------------------------------------------------ Karte
        private static readonly FieldInfo f_hasGen = AccessTools.Field(typeof(Minimap), "m_hasGenerated");
        private readonly List<KeyValuePair<int, Color32>> m_painted = new List<KeyValuePair<int, Color32>>();
        private Texture2D m_paintedTex;
        // Nebel (unerforschte Karte) entlang der Linie wegnehmen, damit die Kreise auch dort zu sehen sind - nur in der Textur, nicht als
        // "erkundet" gespeichert. Laedt das Spiel den Nebel neu (Karte neu geladen), kommt die Linie beim naechsten Pruefen wieder.
        private static readonly FieldInfo f_fog = AccessTools.Field(typeof(Minimap), "m_fogTexture");
        private static readonly FieldInfo f_explored = AccessTools.Field(typeof(Minimap), "m_explored"), f_exploredOthers = AccessTools.Field(typeof(Minimap), "m_exploredOthers");
        private readonly List<int> m_ringIdx = new List<int>();
        private float m_nextFog;
        private readonly Dictionary<int, Color32> m_fogOrig = new Dictionary<int, Color32>();
        private void ClearFog(Minimap mm)
        {
            var fog = f_fog != null ? f_fog.GetValue(mm) as Texture2D : null; if (fog == null || m_ringIdx.Count == 0) return;
            var fp = fog.GetPixels32();
            foreach (int i in m_ringIdx) if (i < fp.Length) { if (!m_fogOrig.ContainsKey(i)) m_fogOrig[i] = fp[i]; fp[i].r = 0; fp[i].g = 0; }
            fog.SetPixels32(fp); fog.Apply();
        }
        private void RestoreFog(Minimap mm)
        {
            if (m_fogOrig.Count == 0) return;
            var fog = f_fog != null ? f_fog.GetValue(mm) as Texture2D : null;
            if (fog != null)
            {
                var fp = fog.GetPixels32();
                var ex = f_explored != null ? f_explored.GetValue(mm) as System.Collections.BitArray : null;
                var exo = f_exploredOthers != null ? f_exploredOthers.GetValue(mm) as System.Collections.BitArray : null;
                foreach (var kv in m_fogOrig)
                {
                    int i = kv.Key; if (i >= fp.Length) continue;
                    var c = fp[i];
                    c.r = ex != null && i < ex.Length && ex[i] ? (byte)0 : kv.Value.r;          // inzwischen selbst erkundet: bleibt offen
                    c.g = exo != null && i < exo.Length && exo[i] ? (byte)0 : kv.Value.g;
                    fp[i] = c;
                }
                fog.SetPixels32(fp); fog.Apply();
            }
            m_fogOrig.Clear();
        }
        private void FogCheck(Minimap mm)
        {
            if (m_ringIdx.Count == 0 || Time.unscaledTime < m_nextFog) return;
            m_nextFog = Time.unscaledTime + 5f;
            var fog = f_fog != null ? f_fog.GetValue(mm) as Texture2D : null; if (fog == null) return;
            int size = mm.m_textureSize, step = Mathf.Max(1, m_ringIdx.Count / 12);
            for (int k = 0; k < m_ringIdx.Count; k += step)
            {
                int i = m_ringIdx[k];
                if (fog.GetPixel(i % size, i / size).r > 0.5f) { ClearFog(mm); return; }
            }
        }
        private void MapCircles()
        {
            var mm = Minimap.instance;
            if (mm == null || mm.m_mapTexture == null || f_hasGen == null || !(bool)f_hasGen.GetValue(mm)) return;
            if (m_mapVersion == Version && m_paintedTex == mm.m_mapTexture) { FogCheck(mm); return; }
            var tex = mm.m_mapTexture; int size = mm.m_textureSize; float ps = mm.m_pixelSize;
            RestoreFog(mm); m_ringIdx.Clear();
            var px = tex.GetPixels32();
            if (m_paintedTex == tex) foreach (var kv in m_painted) if (kv.Key < px.Length) px[kv.Key] = kv.Value;
            m_painted.Clear();
            var done = new HashSet<int>();
            for (int ring = 0; ring < 2; ring++)
            {
                float R = ring == 0 ? InnerR : MiddleR; if (R <= 0f) continue;
                var col = ring == 0 ? new Color32(235, 200, 110, 255) : new Color32(190, 55, 40, 255);
                int n = Mathf.CeilToInt(2f * Mathf.PI * R / (ps * 0.4f));
                for (int k = 0; k < n; k++)
                {
                    float ang = k * 2f * Mathf.PI / n;
                    for (int t = 0; t < 2; t++)       // 2 Pixel breit
                    {
                        float rr = R + (t - 0.5f) * ps;
                        int x = Mathf.RoundToInt(Mathf.Cos(ang) * rr / ps + size / 2), y = Mathf.RoundToInt(Mathf.Sin(ang) * rr / ps + size / 2);
                        if (x < 0 || y < 0 || x >= size || y >= size) continue;
                        int idx = y * size + x;
                        if (!done.Add(idx)) continue;
                        m_painted.Add(new KeyValuePair<int, Color32>(idx, px[idx]));
                        px[idx] = col;
                    }
                }
            }
            tex.SetPixels32(px); tex.Apply();
            m_paintedTex = tex; m_mapVersion = Version;
            m_ringIdx.Clear(); foreach (var kv in m_painted) m_ringIdx.Add(kv.Key);
            ClearFog(mm);
            CrowdPlugin.Log.LogInfo("Ringe auf der Karte: " + m_painted.Count + " Pixel (innen " + InnerR.ToString("0") + " m, Mitte " + MiddleR.ToString("0") + " m)");
        }

        // ------------------------------------------------------------------------------------------ Grenze in der Welt
        private static GameObject s_seg; private static bool s_segTried;
        private readonly List<GameObject> m_posts = new List<GameObject>();
        private Vector3 m_postsAt = new Vector3(1e9f, 0f, 0f); private int m_postsVersion = -1;
        public static int PostsShown;
        private const float ShowDist = 35f, HalfArc = 45f, Step = 2.2f;
        private static GameObject Seg()
        {
            if (s_segTried) return s_seg;
            if (ZNetScene.instance == null) return null;
            s_segTried = true;
            var g = ZNetScene.instance.GetPrefab("guard_stone");
            var cp = g != null ? g.GetComponentInChildren<CircleProjector>(true) : null;
            s_seg = cp != null ? cp.m_prefab : null;
            CrowdPlugin.Log.LogInfo("Ring-Grenze: Leuchtpunkt " + (s_seg != null ? s_seg.name : "NICHT gefunden"));
            return s_seg;
        }
        private void HidePosts() { if (PostsShown == 0) return; foreach (var p in m_posts) if (p != null) p.SetActive(false); PostsShown = 0; m_postsAt = new Vector3(1e9f, 0f, 0f); }
        private void Posts(Vector3 pos)
        {
            float d = Mathf.Sqrt(pos.x * pos.x + pos.z * pos.z);
            float R = NearestR(pos);
            if (R <= 0f || Mathf.Abs(d - R) > ShowDist) { HidePosts(); return; }
            if (m_postsVersion == Version && (pos - m_postsAt).sqrMagnitude < 3f * 3f) return;
            var seg = Seg(); if (seg == null) return;
            m_postsAt = pos; m_postsVersion = Version;
            float a0 = Mathf.Atan2(pos.z, pos.x), span = HalfArc / R;
            int n = Mathf.CeilToInt(2f * HalfArc / Step) + 1, used = 0;
            for (int i = 0; i < n; i++)
            {
                float a = a0 - span + i * (2f * span / (n - 1));
                var p = new Vector3(Mathf.Cos(a) * R, 0f, Mathf.Sin(a) * R);
                float h; if (ZoneSystem.instance == null || !ZoneSystem.instance.GetGroundHeight(p, out h)) continue;
                p.y = h + 0.05f;
                if (used >= m_posts.Count) { var go = Instantiate(seg, transform); m_posts.Add(go); }
                var post = m_posts[used++];
                post.transform.position = p;
                post.transform.rotation = Quaternion.LookRotation(new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a)));
                if (!post.activeSelf) post.SetActive(true);
            }
            for (int i = used; i < m_posts.Count; i++) if (m_posts[i].activeSelf) m_posts[i].SetActive(false);
            if (PostsShown == 0) CrowdPlugin.Log.LogInfo("Ring-Grenze: " + used + " Leuchtpunkte bei " + R.ToString("0") + " m");
            PostsShown = used;
        }

        // ------------------------------------------------------------------------------------------ Ward: Plot-Status beim Draufschauen
        // Ring und Regel, Clan (vom Server in den Ward geschrieben: "vh_clan" = TAG|Name), Schild ("vh_shield" = Unix-Zeit)
        public static string PlotInfo(PrivateArea pa)
        {
            if (pa == null) return "";
            var nv = pa.GetComponent<ZNetView>(); var z = nv != null && nv.IsValid() ? nv.GetZDO() : null; if (z == null) return "";
            var sb = new System.Text.StringBuilder();
            if (On)
            {
                int r = RingAt(pa.transform.position);
                string rule = r == 0 ? "plot is safe - no pvp here" : r == 1 ? "plot is safe - can be raided when a clan declares it" : "no protection out here";
                sb.Append("\n<color=#e8c070>").Append(Names[r].ToUpperInvariant()).Append("</color> · ").Append(rule);
            }
            string clan = z.GetString("vh_clan", "");
            if (clan.Length > 0) { var p = clan.Split('|'); sb.Append("\n<color=#9ad09a>[").Append(p[0]).Append("] ").Append(p.Length > 1 ? p[1] : "").Append("</color> clan plot"); }
            long sh = z.GetLong("vh_shield", 0L), now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (sh > now) { long left = sh - now; sb.Append("\n<color=#8ab8ff>shield</color> ").Append(left >= 3600 ? (left / 3600) + " h " + (left % 3600 / 60) + " min" : (left / 60) + " min"); }
            return sb.ToString();
        }

        // ------------------------------------------------------------------------------------------ HUD-Zeile
        private void OnGUI()
        {
            if (!HudLine || !On || m_ring < 0 || Event.current.type != EventType.Repaint) return;
            var me = Player.m_localPlayer; if (me == null || me.IsDead()) return;
            try { if (Hud.IsUserHidden() || Minimap.IsOpen() || InventoryGui.IsVisible() || Menu.IsVisible()) return; } catch { }
            if (m_style == null)
            {
                m_style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, fontSize = Mathf.Max(13, Screen.height / 70), fontStyle = FontStyle.Bold };
                m_shadow = new GUIStyle(m_style); m_shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            }
            m_style.normal.textColor = m_ring == 0 ? new Color(0.95f, 0.85f, 0.55f, 0.9f) : m_ring == 1 ? new Color(0.95f, 0.55f, 0.4f, 0.9f) : new Color(0.9f, 0.3f, 0.25f, 0.95f);
            string t = Names[m_ring].ToUpperInvariant() + "  ·  " + Rule[m_ring];
            var rect = new Rect(0f, Screen.height * 0.012f, Screen.width, 40f);
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), t, m_shadow);
            GUI.Label(rect, t, m_style);
        }
    }
}
