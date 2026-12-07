using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Client-Seite von CrowdNet: kompakte Bewegungsdaten aller Spieler vom Server (10x/s nah, seltener fern)
    // werden direkt in die lokalen Spieler-Objekte geschrieben, OHNE deren Versionszaehler zu erhoehen.
    // So laufen Valheims eigene Systeme (Bewegung, Animation, Lebensbalken) einfach mit den frischen Daten weiter.
    public static class CrowdNetClient
    {
        public static bool Active;
        private static ZRpc s_rpc;
        public static ZRpc Rpc => s_rpc;
        private static readonly Dictionary<int, ZDOID> s_ids = new Dictionary<int, ZDOID>();
        private static readonly List<string> s_trig = new List<string> { "" };

        public class CState
        {
            public Vector3 Pos, Vel;
            public float Time;
            public byte TrigSeq;
            public bool HasTrig;
            public float Yaw, Fwd, Side, Hp;
            public int Flags;

            public float G0 = float.NaN;            // Bodenhoehe am letzten Netzpunkt
            public bool Mounted;                     // sitzt auf einem Lox (Hoehe = Boden + Sattel)
            public bool Gone;                        // Server hat "ist weg" gemeldet (Teleport/Logout): nicht mehr zeichnen, bis wieder Daten kommen
            public bool MountZdo; public uint MountRev = uint.MaxValue;
            private float m_gx = float.NaN, m_gz, m_gy; private bool m_gc;
            public void ResetGround() { m_gx = float.NaN; }

            private bool Ground(Vector3 p, out float gy)
            {
                gy = m_gy;
                if (float.IsNaN(m_gx) || Mathf.Abs(p.x - m_gx) + Mathf.Abs(p.z - m_gz) > (m_gc ? 1f : 0.15f))
                {
                    if (!CrowdGround.Height(p.x, p.z, out gy, out bool coarse)) return false;
                    m_gz = p.z; m_gy = gy; m_gx = p.x; m_gc = coarse;
                }
                return true;
            }

            // ---- Weiche Darstellung (seit 3.12. nachmittags) --------------------------------------------------------
            // Vorher: "wo ist er JETZT" hochgerechnet (Position + Tempo * Zeit). Aendert jemand die Richtung oder bleibt
            // stehen, erfaehrt man das erst 0,15-0,6 s spaeter (Server-Takt, fern seltener) - so lange lief die Figur
            // falsch weiter und wurde dann schnell zurechtgezogen: das sah man als "rennt ploetzlich sehr schnell",
            // "haengt und springt nach vorne", Rutschen beim Anhalten.
            // Jetzt: jede Figur wird um "Delay" verzoegert gezeichnet (nah ~0,2 s, fern mehr) und laeuft von dort, wo sie
            // gerade gezeichnet ist, in genau dieser Zeit zum neuesten bekannten Punkt; danach weiter mit dessen Tempo.
            // Weil die Verzoegerung so lang ist wie die Zeit, bis eine Aenderung hier ankommt, ist die gezeichnete Bahn
            // die echte Bahn (Ecken leicht abgerundet) - es gibt nichts mehr zurechtzuziehen. Nur wenn ein Update
            // deutlich zu spaet kommt, holt die Figur mit begrenztem Tempo auf (hoechstens ~30 % schneller als sie laeuft).
            public float Delay = 0.25f;
            public Vector3 A, PA;                       // Strecke: von A (Zeichenzeit B) nach PA (Zeichenzeit TA)
            public float B, TA = float.NegativeInfinity;
            public float OffA = float.NaN, OffP = float.NaN;   // Hoehe ueber dem Gelaende an A / am Netzpunkt (NaN: nicht auf Gelaende)
            public float ChordSpeed;
            public bool PoseDue; public float PoseAt;   // Haltung (stehen/laufen) erst anwenden, wenn die Figur dort ankommt

            // ---- auf einem Traeger (Schiff, Floss, Karren): Platz relativ zum Traeger. Ohne das haengt die Figur um die
            // Zeichen-Verzoegerung (0,2 s+) hinter dem fahrenden Schiff her - bei 6 m/s schwebt sie 1-2 m hinter ihrem Platz.
            public ZDOID Parent = ZDOID.None; public Vector3 RelPos; public float RelYaw;
            public bool RelOk; public Vector3 RelBasePos; public Quaternion RelBaseRot = Quaternion.identity; public float RelBaseYaw;
            public float DrawYaw => RelOk ? RelBaseYaw + RelYaw : Yaw;
            public Vector3 RelShow; public bool RelShowSet;     // weich nachgefuehrt (wer an Deck laeuft, soll nicht in 10-Hz-Schritten ruecken)

            public Vector3 Predict(float now)
            {
                if (Gone) return Pos;                // "ist weg": nichts mehr hochrechnen (sonst macht die Figur vor dem Verschwinden noch einen Satz)
                if (RelOk) return RelBasePos + RelBaseRot * RelShow;
                if (!Interp) return PredictOld(now);
                float r = now - Delay;
                Vector3 p; float off;
                if (r >= TA)
                {
                    float dt = Mathf.Clamp(r - Time, -2f, 6.5f);
                    p = Pos + Vel * dt;
                    off = OffP;
                    if (float.IsNaN(off) || (Vel.x == 0f && Vel.z == 0f)) return p;
                }
                else
                {
                    float s = (r - B) / (TA - B);
                    if (s < 0f) s = 0f;
                    p = A + (PA - A) * s;
                    if (float.IsNaN(OffA) || float.IsNaN(OffP)) return p;
                    off = OffA + (OffP - OffA) * s;
                }
                if (!Ground(p, out float gy)) return p;
                p.y = gy + off;
                return p;
            }

            // Tempo, mit dem die Figur gerade gezeichnet wird (fuer die Lauf-Animation: Fuesse passen zur Bewegung)
            public float DrawSpeed(float now)
            {
                if (!Interp || now - Delay >= TA) return Mathf.Sqrt(Vel.x * Vel.x + Vel.z * Vel.z);
                return ChordSpeed;
            }

            // Neuer Netzpunkt ist da (Pos/Vel/Time/Flags/G0/Mounted sind schon gesetzt). cur = wo die Figur gerade gezeichnet wird.
            public void Arrive(float now, Vector3 cur, bool fresh, Vector3 oldVel, float distToMe)
            {
                float want = TargetDelay(distToMe);
                Delay = fresh ? Mathf.MoveTowards(Delay, want, 0.05f) : want;
                float r = now - Delay;
                bool terrain = CrowdGround.Enabled && (Flags & 1) != 0 && !float.IsNaN(G0)
                    && Mathf.Abs(Pos.y - G0 - (Mounted ? CrowdMounts.SeatHeight : 0f)) <= 1.2f;
                OffP = terrain ? Pos.y - G0 : float.NaN;
                float dx = Pos.x - cur.x, dz = Pos.z - cur.z;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                if (!fresh || dist > 30f || Mathf.Abs(Pos.y - cur.y) > 12f)
                {
                    // neu oder Teleport: direkt auf die neue Bahn
                    B = TA = r; A = PA = Pos; OffA = OffP; ChordSpeed = 0f;
                    return;
                }
                A = cur; B = r;
                OffA = float.NaN;
                if (terrain && CrowdGround.Height(cur.x, cur.z, out float ga))
                {
                    float oa = cur.y - ga;
                    if (Mathf.Abs(oa - OffP) <= 1.5f) OffA = oa;
                }
                float seg = Delay;
                float v2 = Vel.x * Vel.x + Vel.z * Vel.z;
                float vmax = Mathf.Sqrt(Mathf.Max(v2, oldVel.x * oldVel.x + oldVel.z * oldVel.z));
                float cap = Mathf.Max(vmax * 1.3f + 0.5f, dist / 1.2f);
                if (dist <= cap * seg) { TA = now; PA = Pos; }
                else
                {
                    // Update kam zu spaet, um in "Delay" Sekunden natuerlich hinzukommen: mit begrenztem Tempo einholen
                    // (bewegtes Ziel abfangen: wo ist er, wenn ich mit "cap" hinlaufe?)
                    float wx = Pos.x - Vel.x * seg - cur.x, wz = Pos.z - Vel.z * seg - cur.z;
                    float a = cap * cap - v2;
                    float bq = wx * Vel.x + wz * Vel.z;
                    float T = (bq + Mathf.Sqrt(bq * bq + a * (wx * wx + wz * wz))) / a;
                    T = Mathf.Clamp(T, seg, 3f);
                    TA = r + T;
                    PA = Pos + Vel * (TA - now);
                    PA.y = Pos.y;
                    if (terrain && CrowdGround.Height(PA.x, PA.z, out float gp)) PA.y = gp + OffP;
                    StLate++;
                }
                float cx = PA.x - A.x, cz = PA.z - A.z;
                ChordSpeed = Mathf.Sqrt(cx * cx + cz * cz) / Mathf.Max(0.02f, TA - B);
                StChords++;
                if (ChordSpeed > Mathf.Max(vmax, 2f) * 1.25f + 0.3f) StFast++;
            }

            // alte Darstellung (-crowd_interp 0): wo der Spieler jetzt ungefaehr ist, hochgerechnet
            public Vector3 PredictOld(float now)
            {
                float dt = Mathf.Min(now - Time, 5f);
                Vector3 p = Pos + Vel * dt;
                // nur wer wirklich auf dem Gelaende laeuft (nicht auf Boden eines Hauses, nicht im Dungeon hoch oben)
                if (!CrowdGround.Enabled || (Flags & 1) == 0 || float.IsNaN(G0) || dt < 0.02f || (Vel.x == 0f && Vel.z == 0f)) return p;
                float above = Pos.y - G0 - (Mounted ? CrowdMounts.SeatHeight : 0f);
                if (Mathf.Abs(above) > 1.2f) return p;
                if (!Ground(p, out float gy)) return p;
                p.y = Pos.y + (gy - G0);
                return p;
            }
        }

        // ---- Einstellungen der weichen Darstellung
        public static bool Interp = CrowdBench.Arg("-crowd_interp", "1") != "0";
        public static float DelayBase = float.Parse(CrowdBench.Arg("-crowd_delay_base", "0.07"), System.Globalization.CultureInfo.InvariantCulture);
        public static float DelayScale = float.Parse(CrowdBench.Arg("-crowd_delay_scale", "1"), System.Globalization.CultureInfo.InvariantCulture);
        public static float TickEst = 0.133f;        // gemessener Abstand der Server-Pakete
        private static float s_lastPkt = -1f;
        // Der Server prueft Nahe jeden Takt, Fernere nur jeden 2./4./8. -> so lange dauert es, bis eine Aenderung hier ist.
        public static float TargetDelay(float d)
        {
            float div = d < 20f ? 1f : d < 30f ? 1f + (d - 20f) / 10f : d < 60f ? 2f : d < 80f ? 2f + (d - 60f) / 10f
                : d < 130f ? 4f : d < 160f ? 4f + (d - 130f) / 7.5f : 8f;
            return (DelayBase + TickEst * div) * DelayScale;
        }

        // Angriffe usw. erst zeigen, wenn die Figur an der Stelle angekommen ist
        private struct PendTrig { public float At; public ZDOID Id; public string Name; }
        private static readonly List<PendTrig> s_pendTrig = new List<PendTrig>();
        private static void FirePending(float now)
        {
            if (s_pendTrig.Count == 0) return;
            int w = 0;
            for (int i = 0; i < s_pendTrig.Count; i++)
            {
                var t = s_pendTrig[i];
                if (t.At <= now) { try { CrowdLod.I?.OnTrigger(t.Id, t.Name); } catch { } }
                else s_pendTrig[w++] = t;
            }
            s_pendTrig.RemoveRange(w, s_pendTrig.Count - w);
        }

        // ---- Messung beim Eintreffen (pro Entfernungsstufe: nah < 30 m, mittel < 80 m, fern < 200 m)
        public static int StChords, StFast, StLate;
        private static readonly int[] s_stN = new int[3]; private static readonly double[] s_stE = new double[3];
        private static readonly int[][] s_stD = { new int[24], new int[24], new int[24] }; private static readonly int[] s_stDn = new int[3];
        private static void NetStat(float e, float dv, float dist)
        {
            int t = dist < 30f ? 0 : dist < 80f ? 1 : 2;
            s_stN[t]++; s_stE[t] += e;
            if (dv > 2f) { int b = Mathf.Clamp((int)(e / dv / 0.05f), 0, 23); s_stD[t][b]++; s_stDn[t]++; }   // e/dv = so spaet haben wir von der Aenderung erfahren
        }
        private static string Pct(int[] h, int n, float q)
        {
            if (n == 0) return "-";
            int need = Mathf.CeilToInt(n * q), acc = 0;
            for (int i = 0; i < h.Length; i++) { acc += h[i]; if (acc >= need) return ((i + 1) * 0.05f).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture); }
            return ">1.2";
        }
        public static string NetText()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string[] nm = { "nah", "mittel", "fern" };
            var sb = new System.Text.StringBuilder("Netz (Takt " + TickEst.ToString("0.000", ci) + "):");
            for (int t = 0; t < 3; t++)
            {
                sb.Append(' ').Append(nm[t]).Append(" n=").Append(s_stN[t]).Append(" daneben Ø ").Append(s_stN[t] > 0 ? (s_stE[t] / s_stN[t]).ToString("0.00", ci) : "-")
                  .Append(" m, Aenderung bekannt nach 50%/90% ").Append(Pct(s_stD[t], s_stDn[t], 0.5f)).Append('/').Append(Pct(s_stD[t], s_stDn[t], 0.9f)).Append(" s (").Append(s_stDn[t]).Append(");");
                s_stN[t] = 0; s_stE[t] = 0; s_stDn[t] = 0; Array.Clear(s_stD[t], 0, 24);
            }
            sb.Append(" Strecken ").Append(StChords).Append(", davon schneller ").Append(StFast).Append(", verspaetet ").Append(StLate);
            StChords = StFast = StLate = 0;
            return sb.ToString();
        }

        public static long SkippedApply;
        // Messung: Vorhersagefehler beim Eintreffen eines Updates (nah < 50 m / fern), seitlich und in der Hoehe
        private static double s_cN, s_cSum, s_cFarN, s_cFarSum, s_yMax; private static int s_cBig, s_cFarBig; private static float s_cMax;
        private static void CorrStat(float e, float ey, float dist)
        {
            if (dist < 50f) { s_cN++; s_cSum += e; if (e > 2f) s_cBig++; }
            else { s_cFarN++; s_cFarSum += e; if (e > 4f) s_cFarBig++; }
            if (e > s_cMax) s_cMax = e;
            if (ey > s_yMax) s_yMax = ey;
        }
        public static string CorrText()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string t = "Vorhersage daneben: nah Ø " + (s_cN > 0 ? (s_cSum / s_cN).ToString("0.00", ci) : "-") + " m (" + s_cBig + "/" + s_cN + " > 2 m), fern Ø "
                + (s_cFarN > 0 ? (s_cFarSum / s_cFarN).ToString("0.00", ci) : "-") + " m (" + s_cFarBig + "/" + s_cFarN + " > 4 m), max " + s_cMax.ToString("0.0", ci) + " m, Hoehe max " + s_yMax.ToString("0.0", ci) + " m";
            s_cN = s_cSum = s_cFarN = s_cFarSum = s_yMax = 0; s_cBig = s_cFarBig = 0; s_cMax = 0f;
            return t;
        }
        public static readonly Dictionary<ZDOID, CState> States = new Dictionary<ZDOID, CState>();
        public static long Records, Packets, Bytes;

        private static readonly AccessTools.FieldRef<ZDO, Vector3> s_rot = AccessTools.FieldRefAccess<ZDO, Vector3>("m_rotation");
        private static readonly int s_fwd = 438569 + Animator.StringToHash("forward_speed");
        private static readonly int s_side = 438569 + Animator.StringToHash("sideway_speed");
        private static readonly int s_onGround = 438569 + Animator.StringToHash("onGround");
        private static readonly int s_blocking = 438569 + Animator.StringToHash("blocking");
        private static readonly int s_crouch = 438569 + Animator.StringToHash("crouching");
        private static readonly int s_inWater = 438569 + Animator.StringToHash("inWater");
        private static readonly int s_attachLox = 438569 + Animator.StringToHash("attach_lox");
        private static readonly int s_encumbered = 438569 + Animator.StringToHash("encumbered");

        // ---- eigene Bewegung kompakt hochschicken (Server v3+), volles Spieler-Objekt nur noch 2x/s
        public static bool UpOk;
        public static long UpSent, FullHeld, UpSkipped;
        private static Vector3 s_upPos, s_upVel; private static float s_upTime = -99f, s_upYaw, s_upFwd, s_upSide, s_upHp; private static int s_upFlags = -1;
        private static float s_nextUp, s_nextFull;
        private static int s_lastEquip;
        private static bool s_lastDead;
        private static readonly ZPackage s_up = new ZPackage();

        public static bool RelOn = CrowdBench.Arg("-crowd_rel", "1") != "0";
        private static ZDOID s_upPar = ZDOID.None, s_stickPar = ZDOID.None; private static Vector3 s_upRel; private static float s_upRelYaw, s_stickUntil;

        // ---- Figuren auf Traegern: einmal pro Frame (Hauptthread) nachsehen, wo der Traeger gerade ist
        private static readonly List<KeyValuePair<ZDOID, CState>> s_rel = new List<KeyValuePair<ZDOID, CState>>();
        private struct Base { public bool Ok; public Vector3 Pos; public Quaternion Rot; }
        private static readonly Dictionary<ZDOID, Base> s_bases = new Dictionary<ZDOID, Base>();
        private static int s_relFrame = -1;
        public static int RelCount => s_rel.Count;
        public static long RelEntries;
        public static void RefreshRel()
        {
            if (s_rel.Count == 0 || s_relFrame == UnityEngine.Time.frameCount) return;
            s_relFrame = UnityEngine.Time.frameCount;
            s_bases.Clear();
            var scene = ZNetScene.instance; var man = ZDOMan.instance;
            for (int i = s_rel.Count - 1; i >= 0; i--)
            {
                var id = s_rel[i].Key; var st = s_rel[i].Value;
                if (st.Parent.IsNone() || st.Gone || !States.TryGetValue(id, out var cur) || cur != st) { st.RelOk = false; st.Parent = ZDOID.None; s_rel.RemoveAt(i); continue; }
                if (!s_bases.TryGetValue(st.Parent, out var b))
                {
                    b = default;
                    GameObject go = scene != null ? scene.FindInstance(st.Parent) : null;
                    if (go != null) { b.Ok = true; b.Pos = go.transform.position; b.Rot = go.transform.rotation; }
                    else
                    {
                        ZDO pz = man != null ? man.GetZDO(st.Parent) : null;
                        if (pz != null) { b.Ok = true; b.Pos = pz.GetPosition(); b.Rot = pz.GetRotation(); }
                    }
                    s_bases[st.Parent] = b;
                }
                st.RelOk = b.Ok;
                if (!b.Ok) continue;
                st.RelBasePos = b.Pos; st.RelBaseRot = b.Rot; st.RelBaseYaw = b.Rot.eulerAngles.y;
                if (!st.RelShowSet || (st.RelShow - st.RelPos).sqrMagnitude > 9f) { st.RelShow = st.RelPos; st.RelShowSet = true; }
                else st.RelShow = Vector3.Lerp(st.RelShow, st.RelPos, 1f - Mathf.Exp(-UnityEngine.Time.unscaledDeltaTime * 12f));
                // echte Figur: Valheim setzt sie selbst relativ zum Traeger - dafuer muss ihr Objekt Traeger + Platz kennen
                // (direkt in die Daten, ohne die Versionsnummer zu erhoehen; Eigenbewegung 0, sonst rechnet Valheim sie bis zu 2 s weiter)
                ZDO zdo = man != null ? man.GetZDO(id) : null;
                if (zdo != null && !zdo.IsOwner())
                {
                    ZDOExtraData.SetConnection(id, ZDOExtraData.ConnectionType.SyncTransform, st.Parent);
                    ZDOExtraData.Set(id, ZDOVars.s_relPosHash, st.RelPos);
                    ZDOExtraData.Set(id, ZDOVars.s_relRotHash, Quaternion.Euler(0f, st.RelYaw, 0f));
                    ZDOExtraData.Set(id, ZDOVars.s_velHash, Vector3.zero);
                }
            }
        }
        private static void SetRel(ZDOID id, CState st, ZDOID par, Vector3 rel, float yaw)
        {
            bool was = !st.Parent.IsNone();
            st.Parent = par; st.RelPos = rel; st.RelYaw = yaw;
            RelEntries++;
            if (par.IsNone())
            {
                st.RelOk = false;
                if (was)
                {
                    ZDO zdo = ZDOMan.instance != null ? ZDOMan.instance.GetZDO(id) : null;
                    if (zdo != null && !zdo.IsOwner()) ZDOExtraData.SetConnection(id, ZDOExtraData.ConnectionType.SyncTransform, ZDOID.None);
                }
                return;
            }
            if (!was) { s_rel.Add(new KeyValuePair<ZDOID, CState>(id, st)); st.RelShowSet = false; }
            s_relFrame = -1;
        }

        // Echte Bildrate aus Bildzaehler und Echtzeit (Time.smoothDeltaTime taugt nicht: bei Ueberlast begrenzen wir
        // Time.maximumDeltaTime auf 0,06 s, dann zeigt smoothDeltaTime nie weniger als ~17 FPS - ein schwacher PC sah gut aus).
        private static int s_fpsFrame; private static float s_fpsReal; private static byte s_fpsVal;
        private static byte RealFps()
        {
            float rt = Time.realtimeSinceStartup; int fc = Time.frameCount;
            if (s_fpsReal <= 0f) { s_fpsReal = rt; s_fpsFrame = fc; }
            else if (rt - s_fpsReal >= 0.75f)
            {
                s_fpsVal = (byte)Mathf.Clamp(Mathf.RoundToInt((fc - s_fpsFrame) / (rt - s_fpsReal)), 1, 255);
                s_fpsReal = rt; s_fpsFrame = fc;
            }
            return s_fpsVal != 0 ? s_fpsVal : (byte)Mathf.Clamp(Mathf.RoundToInt(1f / Mathf.Max(0.004f, Time.unscaledDeltaTime)), 1, 255);
        }

        private static void SendUp()
        {
            var p = Player.m_localPlayer;
            if (p == null || s_rpc == null) return;
            var nv = p.GetComponent<ZNetView>();
            var z = nv != null ? nv.GetZDO() : null;
            if (z == null || !z.IsOwner()) return;
            var rb = p.GetComponent<Rigidbody>();
            Vector3 v = rb != null ? rb.linearVelocity : Vector3.zero;
            v.y = 0f;
            float now = Time.time;
            Vector3 pos = p.transform.position;
            float yaw = p.transform.rotation.eulerAngles.y;
            float fwd = z.GetFloat(s_fwd, 0f), side = z.GetFloat(s_side, 0f), hp = z.GetFloat(ZDOVars.s_health, -1f);
            int flags = 0;
            if (z.GetInt(s_onGround, 1) != 0) flags |= 1;
            if (z.GetInt(s_blocking, 0) != 0) flags |= 2;
            if (z.GetInt(s_crouch, 0) != 0) flags |= 4;
            if (z.GetInt(s_inWater, 0) != 0) flags |= 8;
            if (z.GetInt(s_encumbered, 0) != 0) flags |= 16;
            // Auf einem Schiff/Floss/Karren: Platz relativ zum Traeger mitschicken. Im Sprung meldet Valheim keinen Traeger ->
            // 1,5 s lang den letzten weiterverwenden (sonst spraenge die Figur bei jedem Huepfer an Deck 1-2 m zurueck).
            ZDOID par = ZDOID.None; Vector3 rel = Vector3.zero; float relYaw = 0f;
            if (RelOn)
            {
                try
                {
                    if (p.GetRelativePosition(out ZDOID pid, out string joint, out Vector3 rp, out Quaternion rr, out Vector3 rv) && !pid.IsNone() && string.IsNullOrEmpty(joint))
                    { par = pid; rel = rp; relYaw = rr.eulerAngles.y; s_stickPar = pid; s_stickUntil = now + 1.5f; }
                    else if (!s_stickPar.IsNone() && now < s_stickUntil && ZNetScene.instance != null)
                    {
                        var go = ZNetScene.instance.FindInstance(s_stickPar);
                        if (go != null)
                        {
                            Vector3 lp = go.transform.InverseTransformPoint(pos);
                            if (lp.sqrMagnitude < 30f * 30f) { par = s_stickPar; rel = lp; relYaw = (Quaternion.Inverse(go.transform.rotation) * p.transform.rotation).eulerAngles.y; }
                        }
                    }
                }
                catch { }
            }
            if (!par.IsNone()) flags |= 32;
            // Nur schicken, wenn der Server mit der letzten Geschwindigkeit falsch laege (oder 1x pro Sekunde)
            float el = now - s_upTime;
            Vector3 pe = pos - (s_upPos + s_upVel * el); pe.y = 0f;
            bool need = el >= 1f || flags != s_upFlags || Mathf.Abs(hp - s_upHp) > 0.01f
                || (v - s_upVel).sqrMagnitude > 0.09f || Mathf.Abs(Mathf.DeltaAngle(yaw, s_upYaw)) > 3f
                || Mathf.Abs(fwd - s_upFwd) > 0.3f || Mathf.Abs(side - s_upSide) > 0.3f
                || pe.sqrMagnitude > 0.01f || Mathf.Abs(pos.y - s_upPos.y) > 0.35f    // Server sagt die Hoehe nicht vorher
                || par != s_upPar || (!par.IsNone() && ((rel - s_upRel).sqrMagnitude > 0.0025f || Mathf.Abs(Mathf.DeltaAngle(relYaw, s_upRelYaw)) > 5f));
            if (!need) { UpSkipped++; return; }
            s_upPar = par; s_upRel = rel; s_upRelYaw = relYaw;
            s_upTime = now; s_upPos = pos; s_upVel = v; s_upYaw = yaw; s_upFwd = fwd; s_upSide = side; s_upFlags = flags; s_upHp = hp;
            s_up.Clear();
            s_up.Write(z.m_uid);
            s_up.Write(pos);
            s_up.Write(yaw);
            s_up.Write(fwd);
            s_up.Write(side);
            s_up.Write(flags);
            s_up.Write(v.x); s_up.Write(v.z);
            s_up.Write(hp);
            s_up.Write(RealFps());    // eigene FPS: der Server gibt Tiere lieber an fluessige Clients
            if (!par.IsNone()) { s_up.Write(par); s_up.Write(rel); s_up.Write(relYaw); }
            s_rpc.Invoke("RustyCrowdUp", s_up);
            UpSent++;
        }

        // Von ZDOMan.CreateSyncList (Client): das eigene Spieler-Objekt nur alle 0,5 s mitschicken,
        // sofort aber, wenn sich Ausruestung/Aussehen aendert oder man stirbt
        public static void FilterSync(List<ZDO> toSync)
        {
            if (!Active || !UpOk || toSync.Count == 0) return;
            var p = Player.m_localPlayer;
            if (p == null) return;
            var nv = p.GetComponent<ZNetView>();
            var z = nv != null ? nv.GetZDO() : null;
            if (z == null) return;
            int i = toSync.IndexOf(z);
            if (i < 0) return;
            float now = Time.time;
            int eq = CrowdLod.EquipHashOf(z);
            bool dead = z.GetBool(ZDOVars.s_dead, false);
            if (now >= s_nextFull || eq != s_lastEquip || dead != s_lastDead)
            {
                s_nextFull = now + 0.5f;
                s_lastEquip = eq; s_lastDead = dead;
                return;
            }
            toSync.RemoveAt(i);
            FullHeld++;
        }

        // Man selbst teleportiert sich weit weg (Portal, Dungeon rein/raus): alle, die jetzt ausser Reichweite sind, sofort als "weg"
        // behandeln. Der Server schickt fuer sie nichts mehr - vorher blieben ihre Figuren am alten Ort noch ~10 s stehen.
        private static Vector3 s_ownLast; private static bool s_ownHas; public static long OwnJumps;
        private static readonly List<ZDOID> s_goneTmp = new List<ZDOID>();
        private static void OwnJumpCheck()
        {
            var me = Player.m_localPlayer;
            if (me == null) { s_ownHas = false; return; }
            Vector3 p = me.transform.position;
            if (s_ownHas && (p - s_ownLast).sqrMagnitude > 80f * 80f)
            {
                OwnJumps++;
                s_goneTmp.Clear();
                foreach (var kv in States)
                {
                    var st = kv.Value;
                    if (st.Gone) continue;
                    float dx = st.Pos.x - p.x, dy = st.Pos.y - p.y, dz = st.Pos.z - p.z;
                    if (dy > 400f || dy < -400f || dx * dx + dz * dz > 320f * 320f) s_goneTmp.Add(kv.Key);
                }
                foreach (var id in s_goneTmp) MarkGone(id);
            }
            s_ownLast = p; s_ownHas = true;
        }

        public const int ProtoVersion = 5;       // muss zur Server-Version passen (Server trennt aeltere mit "falsche Version")
        // ---- Pflege im Dauerbetrieb ----
        // (1) Valheim merkt sich JEDES geloeschte Objekt bis zum Spielende (auch auf dem Client). In einer Menge von 1000 hoert
        //     ein Client pro Sekunde von 50-200 geloeschten Objekten (Effekte, Beute, Pfeile): nach Stunden Millionen Eintraege.
        //     Gebraucht wird ein Eintrag nur ein paar Sekunden -> alles, was aelter als 2 Minuten ist, fliegt raus.
        // (2) Alle 2 Minuten eine Zeile zum Speicher ins Log (nur zum Nachsehen bei Problemen).
        private static readonly AccessTools.FieldRef<ZDOMan, Dictionary<ZDOID, long>> f_dead = AccessTools.FieldRefAccess<ZDOMan, Dictionary<ZDOID, long>>("m_deadZDOs");
        private static readonly List<ZDOID> s_deadOld = new List<ZDOID>();
        private static float s_nextCare, s_nextMemLog;
        public static long DeadPruned; public static int DeadCount;
        public static long StatesPruned; private static readonly List<ZDOID> s_statesOld = new List<ZDOID>();
        private static void Care(ZNet zn)
        {
            float now = Time.realtimeSinceStartup;
            if (now < s_nextCare) return;
            s_nextCare = now + 60f;
            try
            {
                var man = ZDOMan.instance;
                if (man != null)
                {
                    var d = f_dead(man);
                    DeadCount = d.Count;
                    if (d.Count >= 20000)
                    {
                        long cutoff = zn.GetTime().Ticks - 120L * 10000000L;
                        s_deadOld.Clear();
                        foreach (var kv in d) if (kv.Value < cutoff) s_deadOld.Add(kv.Key);
                        foreach (var k in s_deadOld) d.Remove(k);
                        DeadPruned += s_deadOld.Count; DeadCount = d.Count;
                        s_deadOld.Clear();
                    }
                }
                // Spieler, die laengst weg sind (ausgeloggt/teleportiert und seit 5 min keine Daten): Zustand vergessen.
                // Vorher blieben sie fuer immer (+70 pro Login-Welle im Dauerlauf).
                {
                    float tn = Time.time;
                    s_statesOld.Clear();
                    foreach (var kv in States) if (kv.Value.Gone && tn - kv.Value.Time > 300f) s_statesOld.Add(kv.Key);
                    foreach (var k in s_statesOld) States.Remove(k);
                    StatesPruned += s_statesOld.Count;
                    s_statesOld.Clear();
                }
                if (now >= s_nextMemLog)
                {
                    s_nextMemLog = now + (CrowdBench.Arg("-crowd_memgc", "0") != "0" ? 60f : 120f);
                    long mono = GC.GetTotalMemory(false) >> 20;
                    // Diagnose (-crowd_memgc 1): echte lebende Skript-Daten nach vollem Aufraeumen (kostet einen Ruckler, nur fuer Tests)
                    string live = "";
                    if (CrowdBench.Arg("-crowd_memgc", "0") != "0")
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        long l = GC.GetTotalMemory(true) >> 20;
                        live = ", davon lebend " + l + " MB (GC " + sw.ElapsedMilliseconds + " ms)";
                    }
                    long unity = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() >> 20, reserved = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() >> 20;
                    long proc = 0; try { proc = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20; } catch { }
                    CrowdPlugin.Log.LogInfo("CrowdNet: Speicher: Prozess " + proc + " MB, Unity " + unity + " (reserviert " + reserved + ") MB, Skripte " + mono + " MB" + live + ", Objekte " + (ZDOMan.instance != null ? ZDOMan.instance.NrOfObjects() : 0)
                        + ", geloeschte gemerkt " + DeadCount + " (aufgeraeumt " + DeadPruned + "), Spieler bekannt " + States.Count + " (vergessen " + StatesPruned + ")");
                }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("CrowdNet Pflege: " + e.Message); s_nextCare = now + 600f; }
        }

        public static void Tick()
        {
            var zn = ZNet.instance;
            if (zn == null || zn.IsServer()) { if (s_rpc != null) Reset(); return; }
            Care(zn);
            var peer = zn.GetServerPeer();
            if (peer == null || !peer.IsReady()) return;
            if (peer.m_rpc == s_rpc)
            {
                FirePending(Time.time);
                OwnJumpCheck();
                if (Active && UpOk && Time.time >= s_nextUp)
                {
                    s_nextUp = Time.time + 0.05f;
                    try { SendUp(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("CrowdUp: " + e.Message); UpOk = false; }
                }
                return;
            }
            Reset();
            s_rpc = peer.m_rpc;
            s_rpc.Register<ZPackage>("RustyCrowd", OnCrowd);
            ServerCfg.Reset();
            s_rpc.Register<ZPackage>("RustyCrowdCfg", ServerCfg.OnCfg);   // Server-Einstellungen (Boss-Beute/-Staerke), aeltere Server schicken nichts
            EventNet.OnConnect(s_rpc);
            s_rpc.Invoke("RustyCrowdHello", ProtoVersion);
            Active = true;
            CrowdPlugin.Log.LogInfo("CrowdNet: beim Server angemeldet");
        }

        private static void Reset()
        {
            if (s_rpc != null) EventNet.OnDisconnect();
            s_rpc = null;
            Active = false;
            UpOk = false;
            s_ids.Clear();
            s_pendTrig.Clear();
            States.Clear();
            s_rel.Clear(); s_upPar = ZDOID.None; s_stickPar = ZDOID.None;
            s_trig.Clear();
            s_trig.Add("");
        }

        private static int I24(byte[] b, int o)
        {
            int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
            if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
            return v;
        }

        public static void ApplyFull(ZDO zdo, ZDOID id, CState st)
        {
            s_rot(zdo) = new Vector3(0f, st.Yaw, 0f);
            ZDOExtraData.Set(id, s_fwd, st.Fwd);
            ZDOExtraData.Set(id, s_side, st.Side);
            int flags = st.Flags;
            ZDOExtraData.Set(id, s_onGround, (flags & 1) != 0 ? 1 : 0);
            ZDOExtraData.Set(id, s_blocking, (flags & 2) != 0 ? 1 : 0);
            ZDOExtraData.Set(id, s_crouch, (flags & 4) != 0 ? 1 : 0);
            ZDOExtraData.Set(id, s_inWater, (flags & 8) != 0 ? 1 : 0);
            ZDOExtraData.Set(id, s_encumbered, (flags & 16) != 0 ? 1 : 0);
            // Position wird pro Frame selbst vorausberechnet -> Valheim soll nicht zusaetzlich mit "vel" hochrechnen
            ZDOExtraData.Set(id, ZDOVars.s_velHash, Vector3.zero);
            float max = zdo.GetFloat(ZDOVars.s_maxHealth, 25f);
            ZDOExtraData.Set(id, ZDOVars.s_health, st.Hp * max);
        }

        public static long GoneSeen;
        private static void MarkGone(ZDOID id)
        {
            GoneSeen++;
            if (!States.TryGetValue(id, out var st)) return;
            st.Gone = true; st.Time = -1000f; st.PoseDue = false;
            // echtes Objekt (nahe Figur): aus dem geladenen Bereich nehmen, dann raeumt Valheim es selbst ab.
            // Kommt der Spieler wieder, setzt der naechste Datensatz die Position und es wird neu aufgebaut.
            try
            {
                var z = ZDOMan.instance != null ? ZDOMan.instance.GetZDO(id) : null;
                if (z != null && !z.IsOwner()) z.InvalidateSector();
            }
            catch { }
        }
        private static void OnCrowd(ZRpc rpc, ZPackage pkg)
        {
            Prof.B(Prof.Net);
            try
            {
                Packets++;
                Bytes += pkg.Size();
                int ver = pkg.ReadInt();
                if (ver >= 3 && !UpOk) { UpOk = true; CrowdPlugin.Log.LogInfo("CrowdNet: Server nimmt kompakte Bewegung an (v" + ver + ")"); }
                int rec = ver >= 2 ? 19 : 17;
                int n = pkg.ReadInt();
                for (int i = 0; i < n; i++)
                {
                    int cid = pkg.ReadInt(); ZDOID zid = pkg.ReadZDOID();
                    if (!zid.IsNone()) { s_ids[cid] = zid; continue; }
                    // "ist weg" (wegteleportiert, ausgeloggt): Figur sofort entfernen statt sie noch sekundenlang weiterlaufen zu lassen
                    if (s_ids.TryGetValue(cid, out var old)) { MarkGone(old); s_ids.Remove(cid); }
                }
                int t = pkg.ReadInt();
                for (int i = 0; i < t; i++)
                {
                    int idx = pkg.ReadInt();
                    string name = pkg.ReadString();
                    while (s_trig.Count <= idx) s_trig.Add("");
                    s_trig[idx] = name;
                }
                byte[] b = pkg.ReadByteArray();
                float now = Time.time;
                if (s_lastPkt > 0f) { float gap = now - s_lastPkt; if (gap > 0.05f && gap < 0.3f) TickEst = Mathf.Clamp(Mathf.Lerp(TickEst, gap, 0.03f), 0.1f, 0.2f); }
                if (now - s_lastPkt > 0.05f) s_lastPkt = now;
                CrowdGround.Refresh(now);
                Vector3 meP = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : new Vector3(0f, -9999f, 0f);
                var man = ZDOMan.instance;
                if (man == null) return;
                var lod = CrowdLod.I;
                for (int o = 0; o + rec <= b.Length; o += rec)
                {
                    int cid = b[o] | (b[o + 1] << 8);
                    if (!s_ids.TryGetValue(cid, out var id)) continue;
                    Records++;
                    Vector3 pos = new Vector3(I24(b, o + 2) / 100f, (short)(b[o + 8] | (b[o + 9] << 8)) / 50f, I24(b, o + 5) / 100f);
                    float yaw = b[o + 10] / 256f * 360f;
                    float fwd = (sbyte)b[o + 11] / 10f, side = (sbyte)b[o + 12] / 10f;
                    int flags = b[o + 13];
                    if ((flags & 64) != 0) pos.y += 5000f;      // Dungeon/Hoehle: Hoehe mit Bezug auf 5000 m
                    float hp = b[o + 14] / 255f;
                    int trig = b[o + 15];
                    byte seq = b[o + 16];

                    // nie unter dem Boden, wenn "am Boden" (Bots kennen nur das rohe Gelaende, Rundung der Hoehe auf 2 cm)
                    float g0 = float.NaN;
                    if (CrowdGround.Height(pos.x, pos.z, out float gh))
                    {
                        if ((flags & 1) != 0) CrowdGround.Err(pos.y - gh);
                        if (CrowdGround.Enabled && (flags & 1) != 0 && pos.y < gh - 0.15f) { pos.y = gh; CrowdGround.Clamped++; }
                        g0 = gh;
                    }
                    bool have = States.TryGetValue(id, out var st);
                    if (!have) { st = new CState { Pos = pos, Time = now }; States[id] = st; }
                    bool fresh = have && now - st.Time < 9f;
                    Vector3 cur = fresh ? st.Predict(now) : pos;        // wo die Figur gerade gezeichnet wird (alter Stand)
                    Vector3 oldVel = st.Vel;
                    float distMe = Mathf.Sqrt((pos - meP).sqrMagnitude);
                    float exErr = 0f, ezErr = 0f;
                    if (fresh)
                    {
                        // wie weit laege die reine Hochrechnung daneben (das musste frueher sichtbar zurechtgezogen werden)
                        float edt = Mathf.Min(now - st.Time, 5f);
                        exErr = st.Pos.x + st.Vel.x * edt - pos.x; ezErr = st.Pos.z + st.Vel.z * edt - pos.z;
                        if (distMe < 200f) CorrStat(Mathf.Sqrt(exErr * exErr + ezErr * ezErr), Mathf.Abs(cur.y - pos.y), distMe);
                    }
                    st.G0 = g0; st.ResetGround();
                    // Reiter? (Sitzhaltung + Hoehe ueber Boden): aus dem Spieler-Objekt, sonst an der Hoehe erkennen
                    {
                        ZDO rz = man.GetZDO(id);
                        if (rz != null && rz.DataRevision != st.MountRev) { st.MountRev = rz.DataRevision; st.MountZdo = rz.GetInt(s_attachLox, 0) == 1; }
                        st.Mounted = rz != null ? st.MountZdo : (!float.IsNaN(g0) && Mathf.Abs(pos.y - g0 - CrowdMounts.SeatHeight) < 0.6f);
                        if (st.Mounted && ImpostorSystem.I != null && ImpostorSystem.I.RideClip < 0) ImpostorSystem.I.EnsureRideClip();
                    }
                    if (rec >= 19)
                    {
                        st.Vel = new Vector3((sbyte)b[o + 17] / 10f, 0f, (sbyte)b[o + 18] / 10f);
                    }
                    else
                    {
                        float dt = now - st.Time;
                        if (dt > 0.03f && dt < 1.5f)
                        {
                            Vector3 v = (pos - st.Pos) / dt;
                            v.y = 0f;
                            if (v.sqrMagnitude > 400f) v = Vector3.zero; // Teleport
                            st.Vel = Vector3.Lerp(st.Vel, v, 0.6f);
                        }
                        else if (dt >= 1.5f) st.Vel = Vector3.zero;
                    }
                    st.Pos = pos;
                    st.Time = now; st.Gone = false;
                    st.Yaw = yaw; st.Fwd = fwd; st.Side = side; st.Flags = flags; st.Hp = hp;
                    bool slower = false;
                    if (Interp)
                    {
                        if (fresh && distMe < 200f)
                        {
                            float dvx = st.Vel.x - oldVel.x, dvz = st.Vel.z - oldVel.z;
                            NetStat(Mathf.Sqrt(exErr * exErr + ezErr * ezErr), Mathf.Sqrt(dvx * dvx + dvz * dvz), distMe);
                        }
                        st.Arrive(now, cur, fresh, oldVel, distMe);
                        slower = fresh && st.Vel.sqrMagnitude + 1f < oldVel.sqrMagnitude && st.TA > st.B;
                    }

                    ZDO zdo = man.GetZDO(id);
                    if (zdo != null && !zdo.IsOwner())
                    {
                        zdo.SetPosition(Interp ? st.Predict(now) : pos);   // erhoeht bei fremden Objekten keine Version
                        // schlafende Impostor lesen direkt aus st -> Animationswerte nicht ins Objekt schreiben
                        if (lod != null && lod.IsDormant(id)) { SkippedApply++; st.PoseDue = false; }
                        else if (slower) { st.PoseDue = true; st.PoseAt = st.TA + st.Delay; }   // bleibt stehen/wird langsamer: erst dort ankommen
                        else { ApplyFull(zdo, id, st); st.PoseDue = false; }
                    }

                    if (st.HasTrig && seq != st.TrigSeq && trig > 0 && trig < s_trig.Count)
                    {
                        float wait = Interp ? Mathf.Min(st.TA - st.B, 1.5f) : 0f;
                        if (wait < 0.03f) CrowdLod.I?.OnTrigger(id, s_trig[trig]);
                        else s_pendTrig.Add(new PendTrig { At = now + wait, Id = id, Name = s_trig[trig] });
                    }
                    st.TrigSeq = seq;
                    st.HasTrig = true;
                }
                // v5: wer steht relativ zu einem Traeger (Schiff ...)? Nur bei Aenderung.
                if (pkg.GetPos() < pkg.Size())
                {
                    int rn = pkg.ReadInt();
                    for (int i = 0; i < rn; i++)
                    {
                        int cid = pkg.ReadUShort(); ZDOID par = pkg.ReadZDOID();
                        float rx = pkg.ReadShort() / 100f, ry = pkg.ReadShort() / 100f, rz = pkg.ReadShort() / 100f;
                        float ryaw = pkg.ReadByte() / 256f * 360f;
                        if (!RelOn || !s_ids.TryGetValue(cid, out var rid) || !States.TryGetValue(rid, out var rst)) continue;
                        SetRel(rid, rst, par, new Vector3(rx, ry, rz), ryaw);
                    }
                }
            }
            catch (Exception e)
            {
                CrowdPlugin.Log.LogWarning("CrowdNet: Paket kaputt: " + e.Message);
            }
            Prof.E(Prof.Net);
        }
    }
}
