using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RustyCrowd
{
    public class LodSettings
    {
        public string Name = "vanilla";
        public bool Shadows, Cloth, Vis, IK, Cull, Hide, Lights, AnimNormal, OneFixed, HideFar, Particles, Trails, NetFix;
        public bool Impostor, Dormant, LimitNames, Ghosts;
        // In einer dichten Menge wechselten mit 150 + 30 Plaetzen Puffer + 2 s rund 6 Spieler PRO SEKUNDE zwischen echtem Objekt und Geist
        // (30 Rangplaetze sind dort nur ~2 m). Jeder Wechsel baut ein komplettes Spieler-Objekt auf und ab: der Speicher zerstueckelt
        // (+1 GB pro Stunde), die Stoff-Simulation wird stetig teurer (-5 FPS pro Stunde). 100 rein / 200 raus / 5 s: ~0,4 Wechsel pro Sekunde.
        public int InstMax = 100;      // hoechstens so viele echte Spieler-Objekte neu anlegen (Treffer, Pfeile), Rest sind Geister
        public int InstBand = 100;     // Puffer in Rangplaetzen, bevor ein echtes Objekt wieder zum Geist wird (-crowd_instband)
        public float InstHold = 5f;    // ... und so viele Sekunden muss es draussen sein (-crowd_insthold)
        public float InstDist = 80f;
        public float ImpDist = 30f;
        public int ImpFull = 24;       // so viele naechste Spieler nie als Impostor
        public int RealMax = 40;       // hoechstens so viele echte Spieler, egal wie nah
        public int NameTags = 5;
        public float NameTagDist = 15f;
        public bool AllTiers;          // AnimNormal/Cull/OneFixed auch fuer die naechsten Spieler
        public int Anim;               // 0 = normal, 1 = feste Rate, 2 = eingefroren (Messung), 3 = Budget (manuell), 4 = Budget (an/aus)
        public int Budget = 64;        // so viele ferne Animationen pro Frame
        public int FullCount = 16;     // so viele naechste Spieler immer voll
        public float FullDist = 22f;
        public float MidDist = 55f;
        public float FarDist = 120f;
        public float RateMid = 20f, RateFar = 10f, RateVeryFar = 5f;
        public int ShadowMinTier = 2;  // ab dieser Stufe keine Schatten
        public int ClothMinTier = 1;
        public int LightMinTier = 2;

        public bool Any => Shadows || Cloth || Vis || IK || Cull || Hide || Lights || AnimNormal || OneFixed || HideFar || Particles || Trails || NetFix || Impostor || LimitNames || Anim != 0;

        public static LodSettings Off() => new LodSettings { Name = "vanilla" };

        public static LodSettings Product()
        {
            var s = new LodSettings { Name = "lod", Shadows = true, Cloth = true, Vis = true, IK = true, Cull = true, Lights = true,
                AnimNormal = true, OneFixed = true, AllTiers = true, Anim = 3, ShadowMinTier = 1, NetFix = true,
                Impostor = true, Dormant = true, LimitNames = true, Ghosts = true,
                Trails = true };     // Waffen-Schweife nur bei den Naechsten (sonst lange weisse Striche, wenn Figuren springen)
            if (CrowdPlugin.CfgFullCount != null)
            {
                s.FullCount = CrowdPlugin.CfgFullCount.Value;
                s.FullDist = CrowdPlugin.CfgFullDist.Value;
                s.MidDist = CrowdPlugin.CfgMidDist.Value;
                s.FarDist = CrowdPlugin.CfgFarDist.Value;
                s.Budget = CrowdPlugin.CfgBudget.Value;
                s.Anim = CrowdPlugin.CfgAnimMode.Value == "toggle" ? 4 : 3;
                s.Impostor = CrowdPlugin.CfgImpostor.Value;
                s.ImpDist = CrowdPlugin.CfgImpDist.Value;
                s.NameTags = CrowdPlugin.CfgNameTags.Value;
                s.NameTagDist = CrowdPlugin.CfgNameTagDist.Value;
            }
            if (CrowdPlugin.LowEnd)
            {
                // Sparmodus: nur die Naechsten voll, frueher Impostor, weniger ferne Animationen pro Frame
                s.FullCount = Math.Min(s.FullCount, 8);
                s.FullDist = Math.Min(s.FullDist, 15f);
                s.MidDist = Math.Min(s.MidDist, 35f);
                s.FarDist = Math.Min(s.FarDist, 80f);
                s.Budget = Math.Min(s.Budget, 24);
                s.ImpDist = Math.Min(s.ImpDist, 20f);
                s.NameTags = Math.Min(s.NameTags, 3);
            }
            return s;
        }

        // Fuer die Messung: eine einzelne Massnahme auf ALLE anderen Spieler anwenden
        public static LodSettings Single(string name)
        {
            if (name.StartsWith("vanilla")) return new LodSettings { Name = name };
            if (name.StartsWith("lod"))
            {
                var p = Product(); p.Name = name;
                if (name == "lodb") p.Anim = 3;
                if (name == "lodt") p.Anim = 4;
                if (name == "lodold") { p.Anim = 1; p.AnimNormal = false; p.OneFixed = false; p.AllTiers = false; p.ShadowMinTier = 2; }
                if (name == "lodb_nopart") p.Particles = true;
                if (name == "lodb_notrail") p.Trails = true;
                if (name == "lodb_all") { p.Particles = true; p.Trails = true; }
                if (name == "lodb_freeze") p.Budget = 0;
                if (name == "lodb_hidefar") p.HideFar = true;
                if (name == "lodb") { p.Impostor = false; p.Dormant = false; }
                if (name == "lodi_live") p.Dormant = false;
                if (name == "lodng") p.Ghosts = false;
                return p;
            }
            var s = new LodSettings { Name = name, FullCount = 0, FullDist = 0f, MidDist = 0f, FarDist = 1e9f, RateFar = 10f, ShadowMinTier = 1, LightMinTier = 1 };
            switch (name)
            {
                case "noshadow": s.Shadows = true; break;
                case "nocloth": s.Cloth = true; break;
                case "anim10": s.Anim = 1; break;
                case "anim10cull": s.Anim = 1; s.Cull = true; break;
                case "animoff": s.Anim = 2; break;
                case "visthrottle": s.Vis = true; break;
                case "noik": s.IK = true; break;
                case "cull": s.Cull = true; break;
                case "hidden": s.Hide = true; break;
                case "nolights": s.Lights = true; break;
                case "animnormal": s.AnimNormal = true; break;
                case "onefixed": s.OneFixed = true; break;
                case "netfix": s.NetFix = true; break;
                case "base2": s.AnimNormal = s.OneFixed = s.Cull = true; break;
                case "budget": s.AnimNormal = s.OneFixed = s.Cull = true; s.Anim = 3; break;
                case "toggle": s.AnimNormal = s.OneFixed = s.Cull = true; s.Anim = 4; break;
                case "allcheap": s.Shadows = s.Cloth = s.Vis = s.IK = s.Cull = s.Lights = true; s.Anim = 1; break;
            }
            return s;
        }
    }

    // Laeuft als letztes LateUpdate: Reittiere unter ihre Reiter setzen (nach Valheims eigener Positions-Synchronisation)
    [DefaultExecutionOrder(32000)]
    public class CrowdMountLate : MonoBehaviour
    {
        private void LateUpdate() { CrowdMounts.Late(); }
    }

    // Lox der Test-Reiter (Objekt-ID 2 des Reiters): folgt am Client genau der gezeichneten Position des Reiters,
    // statt mit 5 Updates/s hinterherzuhinken
    public static class CrowdMounts
    {
        private static readonly int s_lox = "Lox".GetStableHashCode();
        private static readonly int s_mountMark = "rlt_mount".GetStableHashCode();
        public static int NoRider;
        private class M { public GameObject Go; public ZDOID Rider; public Rigidbody Rb; public ZNetView Nv; }
        private static readonly List<M> s_list = new List<M>();
        public const float SeatHeight = 3.44f;
        public static int Count => s_list.Count;
        public static int TrailsOff, SyncOff;

        public static void OnCreated(ZDO zdo, GameObject go)
        {
            if (zdo == null || go == null || zdo.GetPrefab() != s_lox) return;
            if (zdo.m_uid.UserID == ZDOMan.GetSessionID()) return;
            // Reittier eines Bots: Markierung im Objekt, oder (aeltere Bots) feste Kennung 2. Seit die Bots beim Absitzen
            // ihr Lox loeschen, bekommt jedes neue Lox eine neue Kennung -> vorher wurde es nicht mehr erkannt und hing
            // dem Reiter mit der (alle 3 s aktualisierten) Server-Position hinterher.
            if (zdo.m_uid.ID != 2u && zdo.GetInt(s_mountMark, 0) != 1 && !CrowdScenes.IsBotUid(zdo.m_uid.UserID)) return;
            var m = new M { Go = go, Rider = new ZDOID(zdo.m_uid.UserID, 1u), Rb = go.GetComponent<Rigidbody>(), Nv = go.GetComponent<ZNetView>() };
            // Vorher zog die eigene Netz-Synchronisation das Lox jeden Frame zur (bis zu 1 s alten) Server-Position
            // zurueck und wir setzten es danach wieder unter den Reiter -> das Lox sprang hin und her, und seine
            // Angriffs-Schweife zogen dabei lange weisse Striche durchs Bild. Jetzt bewegt nur noch CrowdMounts das Lox.
            var zs = go.GetComponent<ZSyncTransform>();
            if (zs != null && zs.enabled) { zs.enabled = false; SyncOff++; }
            foreach (var t in go.GetComponentsInChildren<MeleeWeaponTrail>(true)) if (t.enabled) { t.enabled = false; TrailsOff++; }
            foreach (var t in go.GetComponentsInChildren<TrailRenderer>(true)) { t.emitting = false; t.enabled = false; TrailsOff++; }
            if (m.Rb != null) { m.Rb.isKinematic = true; m.Rb.interpolation = RigidbodyInterpolation.None; }
            s_list.Add(m);
        }

        public static void Late()
        {
            var lod = CrowdLod.I;
            int noRider = 0;
            for (int i = s_list.Count - 1; i >= 0; i--)
            {
                var m = s_list[i];
                CrowdNetClient.States.TryGetValue(m.Rider, out var rc);
                if (m.Go == null) { s_list.RemoveAt(i); continue; }
                if (rc != null) rc.Mounted = true;          // Vorhersage des Reiters folgt dem Gelaende mit Sattelhoehe
                if (ImpostorSystem.I != null && ImpostorSystem.I.RideClip < 0) ImpostorSystem.I.EnsureRideClip();
                Vector3 target; Quaternion rot;
                if (lod != null && lod.TryRiderPose(m.Rider, out var pos, out rot)) target = pos - Vector3.up * SeatHeight;
                else
                {
                    noRider++;
                    // Reiter (noch) unbekannt: dann eben der Server-Position folgen, weich
                    var z = m.Nv != null && m.Nv.IsValid() ? m.Nv.GetZDO() : null;
                    if (z == null) continue;
                    float k = 1f - Mathf.Exp(-Time.deltaTime * 6f);
                    target = Vector3.Lerp(m.Go.transform.position, z.GetPosition(), k);
                    rot = Quaternion.Slerp(m.Go.transform.rotation, z.GetRotation(), k);
                }
                m.Go.transform.SetPositionAndRotation(target, rot);
                if (m.Rb != null) { m.Rb.position = target; m.Rb.rotation = rot; }
            }
            NoRider = noRider;
        }
    }

    // Laeuft als erstes LateUpdate, direkt nach Unitys Animations-Durchgang
    [DefaultExecutionOrder(-30000)]
    public class CrowdLodLate : MonoBehaviour
    {
        private void LateUpdate()
        {
            if (CrowdLod.I != null) CrowdLod.I.AfterAnimation();
        }
    }

    // Verwaltet alle fremden Spieler und stuft sie nach Entfernung ein.
    [DefaultExecutionOrder(30000)]
    public partial class CrowdLod : MonoBehaviour
    {
        public static Action AfterDraw;
        public static CrowdLod I;
        public LodSettings S = LodSettings.Off();

        public class PState
        {
            public Player P;
            public Animator Anim;
            public VisEquipment Vis;
            public CharacterAnimEvent Cae;
            public Renderer Body;
            public Renderer[] Rends = new Renderer[0];
            public ShadowCastingMode[] OrigShadow = new ShadowCastingMode[0];
            public bool[] OrigEnabled = new bool[0];
            public bool[] ShadowOff = new bool[0];
            public bool[] HiddenByUs = new bool[0];
            public Cloth[] Cloths = new Cloth[0];
            public bool[] ClothOff = new bool[0];
            public Behaviour[] Magica = new Behaviour[0];
            public bool[] MagicaOff = new bool[0];
            public Behaviour[] Lights = new Behaviour[0];
            public bool[] LightOff = new bool[0];
            public bool UpdByUs;
            public AnimatorUpdateMode OrigUpd;
            public ZSyncAnimation Zsa;
            public int FxChar = -1, FxZsa = -1, FxCae = -1, FxPlayer = -1;
            public float FxCharT, FxZsaT, FxCaeT;
            public float Prio, SavedSpeed;
            public bool ToggledOn;
            public bool ImpOn;
            public readonly List<ImpostorSystem.PartInst> Imp = new List<ImpostorSystem.PartInst>();
            public float ImpPhase, ImpSpeed, ActionUntil, ActionT, ActionStart;
            public int ActionClip = -1;
            public Matrix4x4 ImpRoot, VisLocal;
            public readonly List<Renderer> ForcedOff = new List<Renderer>();
            public readonly List<Behaviour> DormOff = new List<Behaviour>();
            public readonly List<Cloth> DormCloth = new List<Cloth>();
            public bool Dormant, OrigKinematic, VisualOff;
            public Rigidbody Rb;
            public ZNetView Nview;
            public Vector3 DrawPos, LastZPos;
            public bool ProbeLiveWas; public float ProbeNom;
            public Collider Col; public int ColFor, ColFrame; public bool ColIgn;
            public float CreatedAt;
            public Vector3 TrailPos; public bool TrailPosSet;
            public Quaternion DrawRot;
            public float LastZTime, NextColl, NextImpRefresh;
            public ZDO Zdo;
            public CrowdNetClient.CState Crowd;
            public bool ImpVisible;
            public readonly List<Matrix4x4> MatBuf = new List<Matrix4x4>();
            public readonly List<ImpostorSystem.Batch> BatchBuf = new List<ImpostorSystem.Batch>();
            public GameObject[] PsGos = new GameObject[0];
            public bool[] PsOff = new bool[0];
            public Behaviour[] Trails = new Behaviour[0];
            public bool[] TrailOff = new bool[0];
            public int Tier = -1;
            public float Dist;
            public bool AnimManual, AnimByUs, CullByUs;
            public AnimatorCullingMode OrigCull;
            public float LastAnimT, NextAnimT, NextVisT, NextRefresh;
            public int EquipHash; public float PendAt; public int PendLeft; public bool Inited; public uint EquipRev;
            public bool Seen;
            public bool Ghost;             // kein Spielobjekt, nur aus CrowdNet-Daten gezeichnet
            public Vector3 ProbePos; public bool ProbeHas, ProbeIn;
            public Vector3 DrawOff; public float LastDormTick = -99f;
            public ZDOID Id;
            public float NotInstSince = -1f;
            public bool ReleaseQueued;
            public bool LookFallback;      // Geist mit Ersatz-Aussehen (eigenes wird noch gebaut)
        }

        private readonly Dictionary<Player, PState> m_states = new Dictionary<Player, PState>();
        public CrowdLod() { ByPlayer = m_states; }
        public readonly Dictionary<VisEquipment, PState> ByVis = new Dictionary<VisEquipment, PState>();
        public readonly Dictionary<CharacterAnimEvent, PState> ByCae = new Dictionary<CharacterAnimEvent, PState>();
        public readonly Dictionary<ZSyncAnimation, PState> ByZsa = new Dictionary<ZSyncAnimation, PState>();
        public readonly Dictionary<Player, PState> ByPlayer;
        private readonly List<PState> m_far = new List<PState>();
        public readonly List<PState> Toggled = new List<PState>();
        private readonly List<PState> m_list = new List<PState>();
        private readonly List<Player> m_remove = new List<Player>();
        private float m_nextTiers;
        private readonly System.Random m_rng = new System.Random(7);

        // Zahlen fuer Anzeige und Messung
        public int Remote, Visible, AnimUpdatesFrame;
        public long ResetClothSuppressed;
        public readonly int[] TierCount = new int[4];
        public readonly Stopwatch Sw = new Stopwatch();
        private float m_toastUntil;
        private string m_toast = "";

        private void Awake()
        {
            I = this;
            try { SwitchesPerTick = int.Parse(CrowdBench.Arg("-crowd_impswitch", SwitchesPerTick.ToString())); } catch { }
            if (!CrowdPlugin.Bench && CrowdPlugin.CfgEnabled.Value) S = LodSettings.Product();
        }

        public void Apply(LodSettings s)
        {
            RestoreAll();
            S = s ?? LodSettings.Off();
            m_nextTiers = 0f;
        }

        // Schutz gegen die "Todesspirale": ein langsamer Frame -> Unity rechnet mehr Physik-Schritte nach -> noch
        // langsamer (gemessen: 10 Physik-Schritte pro Frame, 3,5 FPS, als ein PC 60 Trolle gegen 1000 Spieler rechnete).
        // Bei Ueberlast hoechstens 3 Schritte pro Frame (das Spiel laeuft kurz langsamer statt zu stocken).
        private static float s_origMaxDt = -1f;
        private int m_slowFrames, m_fastFrames;
        public static bool PhysicsCapped;
        private void GuardPhysics()
        {
            if (s_origMaxDt < 0f) s_origMaxDt = Time.maximumDeltaTime;
            float dt = Time.unscaledDeltaTime;
            if (dt > 0.05f) { m_slowFrames++; m_fastFrames = 0; } else if (dt < 0.03f) { m_fastFrames++; m_slowFrames = 0; }
            if (!PhysicsCapped && m_slowFrames >= 8)
            {
                Time.maximumDeltaTime = Mathf.Max(Time.fixedDeltaTime * 3f, 0.04f);
                PhysicsCapped = true;
                CrowdPlugin.Log.LogInfo("Crowd: Ueberlast, Physik-Schritte begrenzt (" + Time.maximumDeltaTime.ToString("0.000") + " s)");
            }
            else if (PhysicsCapped && m_fastFrames >= 120)
            {
                Time.maximumDeltaTime = s_origMaxDt;
                PhysicsCapped = false;
                CrowdPlugin.Log.LogInfo("Crowd: Last normal, Physik-Schritte wieder frei");
            }
        }

        private void Update()
        {
            Prof.FrameEnd(Time.frameCount);
            if (S.Any) GuardPhysics();
            try { TrailMeshFix.Tick(); } catch { }
            Sw.Start();
            try { Tick(); }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("CrowdLod: " + e); }
            Sw.Stop();
        }

        private void Tick()
        {
            CrowdNetClient.Tick();
            if (!CrowdPlugin.Bench && ZInput.instance != null && ZInput.GetKeyDown(CrowdPlugin.CfgToggleKey.Value, false))
            {
                // 07.12. (Discord, PolyphonyRequiem): auf einem Vastheim-Server nur fuer Admins - wer es versehentlich drueckt, bekommt sonst
                // alle 1000 Spieler als volle Figuren und das Spiel bricht ein
                if (CrowdNetClient.Active && !EventCfg.Admin && S.Any)
                {
                    m_toast = "Crowd LOD stays on on this server";
                    m_toastUntil = Time.unscaledTime + 2.5f;
                    goto afterToggle;
                }
                bool on = !S.Any;
                Apply(on ? LodSettings.Product() : LodSettings.Off());
                CrowdPlugin.CfgEnabled.Value = on;
                m_toast = "Crowd LOD " + (on ? "ON" : "OFF");
                m_toastUntil = Time.unscaledTime + 2.5f;
            }
            afterToggle:

            float now = Time.time;
            AnimUpdatesFrame = 0;
            ExtrapolateLive(now);
            try { GhostFrame(now); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Geister: " + e.Message); }
            if (now >= m_nextTiers)
            {
                m_nextTiers = now + 0.25f;
                Prof.B(Prof.Tiers);
                UpdateTiers(now);
                Prof.E(Prof.Tiers);
            }
            if (!S.Any) return;
            if (S.Impostor) { Prof.B(Prof.ImpBake); ImpostorSystem.I.Tick(CrowdPlugin.Bench ? 4f : 2f); Prof.E(Prof.ImpBake); }
            Prof.B(Prof.Budget);
            if (S.Anim == 1) RateLoop(now);
            else if (S.Anim == 3 || S.Anim == 4) BudgetLoop(now);
            Prof.E(Prof.Budget);
        }

        private void RateLoop(float now)
        {
            // Gedrosselte Animatoren selbst weiterlaufen lassen (gestaffelt, nicht alle im selben Frame)
            for (int i = 0; i < m_list.Count; i++)
            {
                var st = m_list[i];
                if (!st.AnimManual || st.Anim == null || now < st.NextAnimT) continue;
                if (S.Cull && st.Body != null && !st.Body.isVisible) { st.NextAnimT = now + 0.2f; continue; }
                float dt = now - st.LastAnimT;
                if (dt > 0.5f) dt = 0.5f;
                st.LastAnimT = now;
                st.NextAnimT = now + 1f / RateFor(st.Tier);
                if (dt > 0f)
                {
                    st.Anim.Update(dt);
                    AnimUpdatesFrame++;
                }
            }
        }

        // Festes Budget: pro Frame nur die N "ueberfaelligsten" fernen Animationen rechnen,
        // egal wie viele Spieler im Bild sind (wie das Animation-Budget in grossen Engines)
        private void BudgetLoop(float now)
        {
            m_far.Clear();
            for (int i = 0; i < m_list.Count; i++)
            {
                var st = m_list[i];
                if (!st.AnimManual || st.Anim == null || st.ImpOn) continue;
                if (st.Body != null && !st.Body.isVisible) continue;
                float w = st.Tier <= 1 ? 1f : (st.Tier == 2 ? 0.5f : 0.25f);
                st.Prio = (now - st.LastAnimT) * w;
                m_far.Add(st);
            }
            if (m_far.Count > S.Budget) m_far.Sort((a, b) => b.Prio.CompareTo(a.Prio));
            int n = Mathf.Min(S.Budget, m_far.Count);
            float frameDt = Mathf.Max(0.0001f, Time.deltaTime);
            for (int i = 0; i < n; i++)
            {
                var st = m_far[i];
                float dt = now - st.LastAnimT;
                if (dt > 0.5f) dt = 0.5f;
                st.LastAnimT = now;
                if (dt <= 0f) continue;
                if (S.Anim == 3)
                {
                    st.Anim.Update(dt);
                }
                else
                {
                    // Nur diesen Frame einschalten, Unity rechnet alle eingeschalteten gebuendelt;
                    // die verpasste Zeit holen wir ueber die Geschwindigkeit nach
                    st.SavedSpeed = st.Anim.speed;
                    st.Anim.speed = st.SavedSpeed * Mathf.Min(30f, dt / frameDt);
                    st.Anim.enabled = true;
                    st.ToggledOn = true;
                    Toggled.Add(st);
                }
                AnimUpdatesFrame++;
            }
        }

        // Fruehes LateUpdate (CrowdLodLate): eingeschaltete Animatoren wieder aus
        public void AfterAnimation()
        {
            for (int i = 0; i < Toggled.Count; i++)
            {
                var st = Toggled[i];
                if (st.Anim == null || !st.ToggledOn) continue;
                st.Anim.speed = st.SavedSpeed;
                if (st.AnimByUs) st.Anim.enabled = false;
                st.ToggledOn = false;
            }
            Toggled.Clear();
        }

        // Fixed-Update-Skripte fremder Spieler hoechstens einmal pro Frame (bei wenig FPS laufen sonst
        // mehrere Physik-Schritte pro Frame und alles wird mehrfach gerechnet -> Abwaertsspirale)
        public bool SkipFixed(ref int lastFrame, ref float lastT, ref float dt)
        {
            if (!S.Any || !S.OneFixed) return false;
            int f = Time.frameCount;
            if (lastFrame == f) return true;
            float t = Time.time;
            if (lastFrame >= 0) dt = Mathf.Clamp(t - lastT, Time.fixedDeltaTime, 0.1f);
            lastFrame = f;
            lastT = t;
            return false;
        }

        private float RateFor(int tier)
        {
            if (tier <= 1) return S.RateMid;
            if (tier == 2) return S.RateFar;
            return S.RateVeryFar;
        }

        // Andere Spieler schieben die eigene Figur nicht weg. In Valheim sind Spieler fuereinander fest: mit 150 Leuten im selben
        // Dungeon-Raum wurde die eigene Figur nach ~7 s durch die Ausgangstuer zurueck nach draussen gedrueckt (gemessen), und wenn
        // 1000 Leute am selben Punkt starten, schleudert die Physik alle auseinander. Treffer im Kampf sind davon nicht betroffen
        // (die laufen ueber Abfragen, nicht ueber Zusammenstoesse). -crowd_collide 1 stellt das alte Verhalten wieder her.
        public static bool NoCollide = CrowdBench.Arg("-crowd_collide", "0") == "0";
        public static long CollideIgnored;
        private Collider m_ownCol; private int m_ownColId;
        // 09.12. (Discord, LutheranRadical): vorher war die Kollision mit dem Mod ueberall aus, auch auf fremden Servern und im PvP.
        // Jetzt: normal wie in Vanilla. Nur auf einem Vastheim-Server und nur wo es eng wird - in der Schutzzone am Spawn, in den
        // ersten Sekunden nach dem Spawnen und im Gedraenge (CrowdNear andere Spieler in 3,5 m) - schieben sich Spieler nicht weg.
        public static int CrowdNear = int.Parse(CrowdBench.Arg("-crowd_collide_near", "4"));
        private float m_crowdUntil;
        private void IgnorePlayerCollisions()
        {
            var local = Player.m_localPlayer;
            if (local == null) return;
            if (m_ownCol == null) { m_ownCol = local.GetComponent<CapsuleCollider>(); m_ownColId = m_ownCol != null ? m_ownCol.GetInstanceID() : 0; }
            if (m_ownCol == null) return;
            Vector3 mp = local.transform.position;
            bool vast = NoCollide && CrowdNetClient.Active;
            string mode = vast ? EventCfg.Collide : "";
            if (mode == "on") vast = false;                 // Server: immer zusammenstossen
            bool always = vast && mode == "off";            // Server: nie (wie bis 0.6.1)
            bool zone = false;
            if (vast)
            {
                try { zone = SpawnGuard.IsProtected || SpawnGuard.InZone || SpawnGuard.InSafeZone(mp, 10f); } catch { }
                int close = 0;
                for (int i = 0; i < m_list.Count; i++)
                {
                    var st = m_list[i];
                    if (st.Ghost || st.P == null) continue;
                    if ((st.P.transform.position - mp).sqrMagnitude < 3.5f * 3.5f) close++;
                }
                if (close >= CrowdNear) m_crowdUntil = Time.time + 3f;
            }
            bool crowd = vast && Time.time < m_crowdUntil;
            for (int i = 0; i < m_list.Count; i++)
            {
                var st = m_list[i];
                if (st.Ghost || st.P == null) continue;
                if ((st.P.transform.position - mp).sqrMagnitude > 25f * 25f) continue;
                if (st.Col == null) st.Col = st.P.GetComponent<CapsuleCollider>();
                if (st.Col == null || !st.Col.enabled || !st.Col.gameObject.activeInHierarchy) { st.ColFor = 0; st.ColIgn = false; continue; }
                bool want = always || (vast && (zone || crowd));
                if (want)
                {
                    // Unity vergisst die Ausnahme, sobald einer der beiden Collider aus- und wieder eingeschaltet wird -> regelmaessig neu setzen
                    if (st.ColIgn && st.ColFor == m_ownColId && now_frame - st.ColFrame < 120) continue;
                    Physics.IgnoreCollision(m_ownCol, st.Col, true);
                    st.ColIgn = true; st.ColFor = m_ownColId; st.ColFrame = now_frame;
                    CollideIgnored++;
                }
                else if (st.ColIgn)
                {
                    Physics.IgnoreCollision(m_ownCol, st.Col, false);
                    st.ColIgn = false; st.ColFor = 0;
                    CollideRestored++;
                }
            }
        }
        public static long CollideRestored;
        private static int now_frame => Time.frameCount;

        // Gastgeber-Figur (Server-Objekt ohne Besitzer, Merker "vh_figure") - einmal pro Figur nachsehen
        private static readonly int k_figMark = "vh_figure".GetStableHashCode();
        private readonly Dictionary<Player, bool> m_isFig = new Dictionary<Player, bool>();
        private bool IsFigure(Player p)
        {
            if (m_isFig.TryGetValue(p, out bool f)) return f;
            var nv = p.GetComponent<ZNetView>(); var z = nv != null ? nv.GetZDO() : null;
            f = z != null && z.GetBool(k_figMark);
            if (m_isFig.Count > 512) m_isFig.Clear();
            m_isFig[p] = f; return f;
        }
        private void UpdateTiers(float now)
        {
            try { IgnorePlayerCollisions(); } catch (Exception e) { LogOnce("Zusammenstoesse", e); }
            var cam = Utils.GetMainCamera();
            var local = Player.m_localPlayer;
            var players = Player.GetAllPlayers();

            foreach (var kv in m_states)
                kv.Value.Seen = false;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || p == local) continue;
                if (IsFigure(p)) continue;      // 16.12.: Gastgeber-Figur auf der Buehne immer echt zeichnen (keine Menge/LOD/Schlaf)
                if (!m_states.TryGetValue(p, out var st))
                {
                    Prof.B(Prof.Create);
                    st = Create(p);
                    Prof.E(Prof.Create);
                    if (st == null) continue;
                    m_states[p] = st;
                    if (st.Vis != null) ByVis[st.Vis] = st;
                    if (st.Cae != null) ByCae[st.Cae] = st;
                    if (st.Zsa != null) ByZsa[st.Zsa] = st;
                }
                st.Seen = true;
            }
            m_remove.Clear();
            foreach (var kv in m_states)
                if (!kv.Value.Seen || kv.Key == null) m_remove.Add(kv.Key);
            foreach (var p in m_remove)
            {
                var st = m_states[p];
                // (object)-Vergleich: ist das Spieler-Objekt schon zerstoert (Tod, Logout, Valheim raeumt das Gebiet ab), gelten seine
                // Bauteile fuer Unity als "null" - mit dem normalen Vergleich blieben die Eintraege dann fuer immer stehen.
                if ((object)st.Vis != null) ByVis.Remove(st.Vis);
                if ((object)st.Cae != null) ByCae.Remove(st.Cae);
                if ((object)st.Zsa != null) ByZsa.Remove(st.Zsa);
                m_states.Remove(p);
            }

            m_list.Clear();
            m_list.AddRange(m_states.Values);
            SyncGhosts(now);
            m_list.AddRange(m_ghosts.Values);
            Vector3 cp = cam != null ? cam.transform.position : (local != null ? local.transform.position : Vector3.zero);
            for (int i = 0; i < m_list.Count; i++)
                m_list[i].Dist = Vector3.Distance(cp, m_list[i].Ghost ? m_list[i].DrawPos : m_list[i].P.transform.position);
            m_list.Sort(s_byDist);
            bool ready = ImpostorSystem.I.Ready;
            if (ready != m_lastReady) { m_lastReady = ready; foreach (var x in m_list) x.Tier = -1; }

            Remote = m_list.Count;
            Visible = 0;
            ImpCount = 0;
            Array.Clear(TierCount, 0, 4);
            ImpCount = 0;
            int heavy = HeavyPerTick;
            int switches = SwitchesPerTick > 0 ? SwitchesPerTick : int.MaxValue;
            bool ghostsOn = GhostsOn;
            m_instSet.Clear(); m_realSet.Clear();
            GhostCount = 0; InstCount = 0;
            for (int i = 0; i < m_list.Count; i++)
            {
                var st = m_list[i];
                // Rangfolge ueber ALLE (echte Objekte + Geister): wer bekommt ein Objekt, wer wird voll animiert
                // mit Puffer, damit Spieler an der Grenze nicht staendig zwischen echt/Impostor/Geist springen
                bool isReal = !st.Ghost && st.P != null && !st.ImpOn;
                bool wantReal = isReal
                    ? (i < S.ImpFull + 6 || st.Dist < S.ImpDist + 5f) && i < S.RealMax + 8
                    : (i < S.ImpFull || st.Dist < S.ImpDist) && i < S.RealMax - 4;
                bool isInst = !st.Ghost && st.P != null;
                bool wantInst = wantReal || (isInst ? (i < S.InstMax + S.InstBand && st.Dist < S.InstDist + 10f) : (i < S.InstMax && st.Dist < S.InstDist));
                ZDOID sid = st.Ghost ? st.Id : (st.Zdo != null ? st.Zdo.m_uid : ZDOID.None);
                if (ghostsOn && !sid.IsNone())
                {
                    if (wantInst) m_instSet.Add(sid);
                    if (wantReal) m_realSet.Add(sid);
                }
                if (st.Ghost)
                {
                    GhostCount++; ImpCount++; TierCount[3]++;
                    continue;
                }
                InstCount++;
                if (ghostsOn && !wantInst && st.Crowd != null && st.Zdo != null && !st.Zdo.IsOwner())
                {
                    if (st.NotInstSince < 0f) st.NotInstSince = now;
                    else if (now - st.NotInstSince > S.InstHold && !st.ReleaseQueued) { st.ReleaseQueued = true; m_release.Enqueue(st); }
                }
                else { st.NotInstSince = -1f; st.ReleaseQueued = false; }
                if (st.Body != null && st.Body.isVisible) Visible++;
                int tier = 0;
                if (S.Any)
                {
                    if (i < S.FullCount && st.Dist < S.FullDist) tier = 0;
                    else if (st.Dist < S.MidDist) tier = 1;
                    else if (st.Dist < S.FarDist) tier = 2;
                    else tier = 3;
                }
                TierCount[tier]++;
                // Teile neu einsammeln nur, wenn sich die Ausruestung wirklich geaendert hat (Hash aus den Netzdaten),
                // gedeckelt pro Durchlauf. Vorher: jeder Spieler alle 2-3 s -> bei 1000 Spielern 400x/s GetComponentsInChildren = Ruckler.
                // Hash nur neu rechnen, wenn das volle Objekt neu kam (CrowdNet-Daten erhoehen die Version nicht)
                int eh = st.EquipHash;
                if (st.Zdo != null && (st.Zdo.DataRevision != st.EquipRev || !st.Inited)) { st.EquipRev = st.Zdo.DataRevision; eh = EquipHashOf(st.Zdo); }
                if (!st.Inited)
                {
                    st.Inited = true;
                    st.EquipHash = eh;
                    Prof.B(Prof.Refresh);
                    RefreshParts(st);
                    Prof.E(Prof.Refresh);
                    st.Tier = -1;
                    st.NextRefresh = now + 20f + (float)m_rng.NextDouble() * 5f;
                }
                else
                {
                    if (eh != st.EquipHash) { st.EquipHash = eh; st.PendLeft = 2; st.PendAt = now + 0.3f; }
                    bool slow = !st.ImpOn && now >= st.NextRefresh;
                    if (((st.PendLeft > 0 && now >= st.PendAt) || slow) && heavy > 0)
                    {
                        heavy--;
                        HeavyRefreshes++;
                        if (st.PendLeft > 0) { st.PendLeft--; st.PendAt = now + 1.5f; }
                        st.NextRefresh = now + 20f + (float)m_rng.NextDouble() * 5f;
                        Prof.B(Prof.Refresh);
                        if (st.ImpOn) RefreshImpostor(st);
                        else { RefreshParts(st); st.Tier = -1; }
                        Prof.E(Prof.Refresh);
                    }
                }
                if (tier != st.Tier)
                {
                    try { SetTier(st, tier, now); } catch (Exception e) { st.Tier = tier; LogOnce("SetTier", e); }
                }

                // echt bleiben: die naechsten ImpFull, und wer naeher als ImpDist ist - aber nie mehr als RealMax
                // (mitten in der Schlacht sind sonst hunderte "nah")
                bool wantImp = S.Any && S.Impostor && ImpostorSystem.I.Ready && !wantReal;
                // Aufwachen (Impostor -> echt) gedeckelt pro Durchlauf: laufen viele gleichzeitig ueber die Grenze (Teleport, Gedraenge),
                // kostete das in einem Frame 30-40 ms (Komponenten an/aus + Stoff-Simulation startet neu, gemessen 153-ms-Ruckler).
                // Die Liste ist nach Entfernung sortiert -> die Naechsten wechseln zuerst, der Rest im naechsten Durchlauf.
                if (wantImp && !st.ImpOn)
                {
                    // schlafen legen ist billig und senkt die Last -> nie aufschieben (sonst bleiben mehr echte Figuren aktiv)
                    try { if (ImpostorSystem.I.Build(st, st.Imp)) EnterImpostor(st, now); }
                    catch (Exception e) { LogOnce("EnterImpostor", e); }
                }
                else if (!wantImp && st.ImpOn)
                {
                    if (switches > 0) { switches--; ExitImpostor(st); }
                    else SwitchDeferred++;
                }
                if (st.ImpOn) ImpCount++;
            }

            m_byZdo.Clear();
            foreach (var st in m_list)
            {
                if (st.Ghost) { m_byZdo[st.Id] = st; continue; }
                if (st.Nview == null && st.P != null) st.Nview = st.P.GetComponent<ZNetView>();
                var z = st.Nview != null ? st.Nview.GetZDO() : null;
                st.Zdo = z;
                if (z != null)
                {
                    m_byZdo[z.m_uid] = st;
                    CrowdNetClient.States.TryGetValue(z.m_uid, out st.Crowd);
                }
                else st.Crowd = null;
            }

            // Namensschilder nur fuer die naechsten paar Spieler
            NameAllowed.Clear();
            if (S.Any && S.LimitNames)
            {
                for (int i = 0; i < m_list.Count && NameAllowed.Count < S.NameTags; i++)
                    if (m_list[i].Dist < S.NameTagDist && m_list[i].P != null) NameAllowed.Add(m_list[i].P);
            }
            if (!ImpostorSystem.I.Ready && S.Any && S.Impostor && m_list.Count > 0)
            {
                foreach (var st in m_list) if (st.P != null) { ImpostorSystem.I.TryInit(st.P); break; }
            }
        }

        public IEnumerable<PState> States => m_states.Values;
        public bool IsDormant(ZDOID id) => m_byZdo.TryGetValue(id, out var st) && st.Dormant;

        // Echte (nicht schlafende) Spieler mit CrowdNet-Daten: Position pro Frame vorausberechnen
        public static bool LiveSmooth = CrowdBench.Arg("-crowd_livesmooth", "1") != "0";
        public static long LiveSet;
        private void ExtrapolateLive(float now)
        {
            if (!CrowdNetClient.Active) return;
            CrowdNetClient.RefreshRel();
            for (int i = 0; i < m_list.Count; i++)
            {
                var st = m_list[i];
                if (st.Dormant || st.Crowd == null || st.Zdo == null || !st.Zdo.IsValid() || st.Zdo.IsOwner()) continue;
                var c = st.Crowd;
                if (c.Gone) continue;            // wegteleportiert/ausgeloggt: Position nicht mehr anfassen, Valheim raeumt die Figur ab
                Vector3 lp = c.Predict(now);
                st.Zdo.SetPosition(lp);
                // Echte Figuren selbst jeden Frame genau auf die Bahn setzen. Valheim zieht fremde Spieler sonst nur im
                // 50-Hz-Physiktakt nach (ruckelt gegen die Bildrate und haengt ~0,1 s hinterher, bei wenig FPS mehr).
                // Danach findet Valheims eigener Abgleich nichts mehr zu tun (Abstand 0).
                // Nicht, wenn die Figur an etwas haengt (Schiff, Sattel): da setzt Valheim sie relativ zum Traeger.
                if (LiveSmooth && st.P != null && CrowdNetClient.Interp
                    && st.Zdo.GetConnectionZDOID(ZDOExtraData.ConnectionType.SyncTransform).IsNone()) { st.P.transform.position = lp; LiveSet++; }
                // Haltung (stehen bleiben) erst uebernehmen, wenn die Figur an der Stelle angekommen ist
                if (c.PoseDue && now >= c.PoseAt) { c.PoseDue = false; CrowdNetClient.ApplyFull(st.Zdo, st.Zdo.m_uid, c); }
            }
        }

        private static readonly Comparison<PState> s_byDist = (a, b) => a.Dist.CompareTo(b.Dist);
        private bool m_lastReady;

        private readonly HashSet<string> m_logged = new HashSet<string>();
        private void LogOnce(string what, Exception e)
        {
            if (m_logged.Add(what + e.GetType().Name)) CrowdPlugin.Log.LogWarning("CrowdLod " + what + ": " + e);
        }

        public int HeavyPerTick = 6;
        public int SwitchesPerTick = 0;      // Aufwachen pro Durchlauf, -crowd_impswitch (0 = unbegrenzt; A/B 05.12.: Deckel 8 brachte nichts)
        public long SwitchDeferred;
        public long HeavyRefreshes;

        // Ausruestung/Aussehen hat sich geaendert: Modelle aktualisieren und Impostor-Teile neu einsammeln
        private void RefreshImpostor(PState st)
        {
            if (st.Dormant && st.Vis != null) { try { st.Vis.CustomUpdate(0f, Time.time); } catch { } }
            RefreshParts(st);
            foreach (var r in st.Rends) if (r != null && !r.forceRenderingOff) { r.forceRenderingOff = true; st.ForcedOff.Add(r); }
            var tmp = new List<ImpostorSystem.PartInst>();
            if (ImpostorSystem.I.Build(st, tmp)) { st.Imp.Clear(); st.Imp.AddRange(tmp); }
        }

        private static readonly int[] s_equipInts =
        {
            ZDOVars.s_beardItem, ZDOVars.s_chestItem, ZDOVars.s_hairItem, ZDOVars.s_helmetItem, ZDOVars.s_leftBackItem,
            ZDOVars.s_leftBackItemQuality, ZDOVars.s_leftBackItemVariant, ZDOVars.s_leftItem, ZDOVars.s_leftItemQuality,
            ZDOVars.s_leftItemVariant, ZDOVars.s_legItem, ZDOVars.s_modelIndex, ZDOVars.s_rightBackItem,
            ZDOVars.s_rightBackItemQuality, ZDOVars.s_rightItem, ZDOVars.s_rightItemQuality, ZDOVars.s_shoulderItem,
            ZDOVars.s_shoulderItemQuality, ZDOVars.s_shoulderItemVariant, ZDOVars.s_trinketItem, ZDOVars.s_utilityItem
        };

        public static int EquipHashOf(ZDO z)
        {
            if (z == null) return 0;
            unchecked
            {
                int h = 17;
                foreach (int k in s_equipInts) h = h * 31 + z.GetInt(k, 0);
                h = h * 31 + z.GetVec3(ZDOVars.s_skinColor, Vector3.zero).GetHashCode();
                h = h * 31 + z.GetVec3(ZDOVars.s_hairColor, Vector3.zero).GetHashCode();
                h = h * 31 + (z.GetBool(ZDOVars.s_noBeard, false) ? 1 : 0) + (z.GetBool(ZDOVars.s_noHair, false) ? 2 : 0);
                return h;
            }
        }

        public readonly HashSet<Character> NameAllowed = new HashSet<Character>();
        private readonly Dictionary<ZDOID, PState> m_byZdo = new Dictionary<ZDOID, PState>();

        // Angriffe/Emotes ferner Spieler (aus RPC oder CrowdNet) als gebackene Bewegung abspielen
        public void OnTrigger(ZDOID id, string name)
        {
            if (!m_byZdo.TryGetValue(id, out var st)) return;
            if (st.ImpOn) OnTrigger(st, name);
            else if (st.Anim != null)
            {
                // echte (nahe) Spieler: Angriff kommt jetzt ueber CrowdNet statt per RPC
                try { st.Anim.SetTrigger(name); } catch { }
            }
        }

        public void OnTrigger(PState st, string name)
        {
            if (!st.ImpOn || !S.Any || !S.Impostor) return;
            float now = Time.time;
            int clip = ImpostorSystem.I.ActionClip(name);
            if (clip < 0) return;
            if (clip == st.ActionClip && now - st.ActionStart < 0.4f) return;
            st.ActionClip = clip;
            st.ActionT = 0f;
            st.ActionStart = now;
        }
        public int ImpCount;

        // ---------------------------------------------------------------- Impostor an/aus
        public long ImpSwitches;
        private void EnterImpostor(PState st, float now)
        {
            ImpSwitches++;
            st.ImpOn = true;
            st.NextImpRefresh = now + 3f + (float)m_rng.NextDouble() * 2f;
            if (st.Rb == null) st.Rb = st.P.GetComponent<Rigidbody>();
            if (st.Nview == null) st.Nview = st.P.GetComponent<ZNetView>();
            st.VisLocal = st.P.transform.worldToLocalMatrix * st.Anim.transform.localToWorldMatrix;
            st.DrawPos = st.P.transform.position;
            st.DrawRot = st.P.transform.rotation;
            var zdo = st.Nview != null ? st.Nview.GetZDO() : null;
            if (zdo != null) { st.LastZPos = zdo.GetPosition(); st.LastZTime = now; }
            foreach (var r in st.Rends)
                if (r != null && !r.forceRenderingOff) { r.forceRenderingOff = true; st.ForcedOff.Add(r); }
            if (S.Dormant)
            {
                // Ganzen Spieler schlafen legen: keine Skripte, kein Animator, keine Physik-Bewegung.
                // Treffer gehen weiter, weil Collider und ZNetView bleiben.
                st.Dormant = true;
                foreach (var comp in st.P.GetComponentsInChildren<Component>(true))
                {
                    // (als Component holen und pruefen: fehlende/halb zerstoerte Skripte liefern sonst falsche Typen)
                    if (!(comp is Behaviour b) || b == null || !b.enabled) continue;
                    if (b is ZNetView) continue;
                    if (!MagicaToggle && b.GetType().Name == "MagicaCloth") continue;   // Test: Stoff nie an/aus schalten
                    b.enabled = false;
                    st.DormOff.Add(b);
                }
                foreach (var c in st.P.GetComponentsInChildren<Cloth>(true))
                    if (c.enabled) { c.enabled = false; st.DormCloth.Add(c); }
                if (st.Rb != null) { st.OrigKinematic = st.Rb.isKinematic; st.Rb.isKinematic = true; }
                // Ganzes Aussehen-Objekt aus: keine Renderer-/Bounds-/Culling-Kosten mehr
                if (st.Anim != null && st.Anim.gameObject.activeSelf && st.Anim.transform != st.P.transform)
                {
                    st.Anim.gameObject.SetActive(false);
                    st.VisualOff = true;
                }
            }
        }

        private void ExitImpostor(PState st)
        {
            ImpSwitches++;
            st.ImpOn = false;
            st.Imp.Clear();
            foreach (var r in st.ForcedOff) if (r != null) r.forceRenderingOff = false;
            st.ForcedOff.Clear();
            if (st.Dormant)
            {
                st.Dormant = false;
                if (st.VisualOff && st.Anim != null) st.Anim.gameObject.SetActive(true);
                st.VisualOff = false;
                var zdo = st.Nview != null ? st.Nview.GetZDO() : null;
                if (zdo != null && st.Crowd != null && !zdo.IsOwner())
                {
                    // waehrend des Schlafens nur Position mitgeschrieben -> jetzt den Rest nachtragen
                    CrowdNetClient.ApplyFull(zdo, zdo.m_uid, st.Crowd);
                    zdo.SetPosition(st.Crowd.Predict(Time.time));
                }
                if (st.Rb != null)
                {
                    st.Rb.isKinematic = st.OrigKinematic;
                    if (zdo != null) { st.Rb.position = zdo.GetPosition(); st.P.transform.position = zdo.GetPosition(); }
                }
                foreach (var b in st.DormOff) if (b != null) b.enabled = true;
                if (st.AnimByUs && st.Anim != null) st.Anim.enabled = false;
                foreach (var c in st.DormCloth) if (c != null) c.enabled = true;
                st.DormOff.Clear();
                st.DormCloth.Clear();
                st.Tier = -1;
            }
        }

        private static readonly int s_fwdHash = 438569 + Animator.StringToHash("forward_speed");

        // Position/Geschwindigkeit der Impostors weich nachfuehren (aus den Netzdaten, mit Vorhersage)
        // Worker-Thread: Position/Geschwindigkeit eines schlafenden Spielers aus den Netzdaten (nur verwaltete Daten)
        private void TickDormant(PState st, float now, float dt)
        {
            if (st.ActionClip >= 0) st.ActionT += dt;
            var c = st.Crowd;
            if (c != null)
            {
                Vector3 pr = c.Predict(now);
                float spd;
                if (CrowdNetClient.Interp)
                {
                    // Die Bahn ist schon stetig (verzoegert gezeichnet, siehe CState) -> direkt uebernehmen, nichts nachziehen.
                    // Nur beim Wechsel echte Figur -> vereinfachte Figur (die echte haengt durch Valheims eigene Glaettung
                    // ein Stueck hinterher) den kleinen Versatz ueber ~0,3 s ausblenden statt zu springen.
                    if (now - st.LastDormTick > 0.25f)
                    {
                        st.DrawOff = st.DrawPos - pr;
                        if (st.DrawOff.sqrMagnitude > 25f) st.DrawOff = Vector3.zero;
                    }
                    st.LastDormTick = now;
                    if (st.DrawOff.x != 0f || st.DrawOff.y != 0f || st.DrawOff.z != 0f)
                    {
                        st.DrawOff *= Mathf.Exp(-dt * 7f);
                        if (st.DrawOff.sqrMagnitude < 1e-4f) st.DrawOff = Vector3.zero;
                    }
                    st.DrawPos = pr + st.DrawOff;
                    spd = c.DrawSpeed(now);
                }
                else
                {
                    // alt: Abweichung weich nachziehen (Sprung erst ab 30 m, grosse Fehler etwas langsamer)
                    float e2 = (pr - st.DrawPos).sqrMagnitude;
                    if (e2 > 900f) st.DrawPos = pr;
                    else st.DrawPos = Vector3.Lerp(st.DrawPos, pr, 1f - Mathf.Exp(-dt * (e2 > 16f ? 5f : 10f)));
                    spd = Mathf.Abs(c.Fwd);
                    float hv = new Vector3(c.Vel.x, 0f, c.Vel.z).magnitude;
                    if (hv > 0.5f && spd < 0.3f) spd = hv;
                }
                st.DrawRot = Quaternion.Slerp(st.DrawRot, Quaternion.Euler(0f, c.DrawYaw, 0f), 1f - Mathf.Exp(-dt * 8f));
                st.ImpSpeed = Mathf.Lerp(st.ImpSpeed, spd, 1f - Mathf.Exp(-dt * 6f));
                st.ImpRoot = Matrix4x4.TRS(st.DrawPos, st.DrawRot, Vector3.one) * st.VisLocal;
                return;
            }
            var zdo = st.Zdo;
            if (zdo == null) return;
            Vector3 zp = zdo.GetPosition();
            if ((zp - st.LastZPos).sqrMagnitude > 1e-6f) { st.LastZPos = zp; st.LastZTime = now; }
            Vector3 vel = zdo.GetVec3(ZDOVars.s_velHash, Vector3.zero);
            Vector3 pred = zp + vel * Mathf.Min(now - st.LastZTime, 0.5f);
            if ((pred - st.DrawPos).sqrMagnitude > 64f) st.DrawPos = pred;
            else st.DrawPos = Vector3.Lerp(st.DrawPos, pred, 1f - Mathf.Exp(-dt * 8f));
            st.DrawRot = Quaternion.Slerp(st.DrawRot, zdo.GetRotation(), 1f - Mathf.Exp(-dt * 8f));
            float sp = Mathf.Max(new Vector3(vel.x, 0f, vel.z).magnitude, Mathf.Abs(zdo.GetFloat(s_fwdHash, 0f)));
            st.ImpSpeed = Mathf.Lerp(st.ImpSpeed, sp, 1f - Mathf.Exp(-dt * 6f));
            st.ImpRoot = Matrix4x4.TRS(st.DrawPos, st.DrawRot, Vector3.one) * st.VisLocal;
        }

        private readonly List<PState> m_imp = new List<PState>();
        public readonly System.Diagnostics.Stopwatch SwImpPar = new System.Diagnostics.Stopwatch();

        // Waffen-Schweif: springt eine Figur (neu platziert, Teleport, grosser Netz-Sprung), zieht der Schweif
        // fuer ~1 s einen langen weissen Strich vom alten zum neuen Ort. Hier, nach dem Schweif-Update und vor
        // dem Zeichnen: Punkte und Netz leeren -> der Strich wird nie gezeichnet.
        private static readonly HarmonyLib.AccessTools.FieldRef<MeleeWeaponTrail, List<MeleeWeaponTrail.Point>> s_trPts =
            HarmonyLib.AccessTools.FieldRefAccess<MeleeWeaponTrail, List<MeleeWeaponTrail.Point>>("m_points");
        private static readonly HarmonyLib.AccessTools.FieldRef<MeleeWeaponTrail, List<MeleeWeaponTrail.Point>> s_trSmooth =
            HarmonyLib.AccessTools.FieldRefAccess<MeleeWeaponTrail, List<MeleeWeaponTrail.Point>>("m_smoothedPoints");
        private static readonly HarmonyLib.AccessTools.FieldRef<MeleeWeaponTrail, Mesh> s_trMesh =
            HarmonyLib.AccessTools.FieldRefAccess<MeleeWeaponTrail, Mesh>("m_trailMesh");
        private static readonly HarmonyLib.AccessTools.FieldRef<MeleeWeaponTrail, Vector3> s_trLast =
            HarmonyLib.AccessTools.FieldRefAccess<MeleeWeaponTrail, Vector3>("m_lastPosition");
        private static readonly HarmonyLib.AccessTools.FieldRef<MeleeWeaponTrail, int> s_trPool =
            HarmonyLib.AccessTools.FieldRefAccess<MeleeWeaponTrail, int>("m_pointsPoolIndex");
        public static int TrailJumps;

        public static void ClearTrail(MeleeWeaponTrail t)
        {
            if (t == null) return;
            try
            {
                s_trPts(t).Clear(); s_trSmooth(t).Clear();
                var mesh = s_trMesh(t); if (mesh != null) mesh.Clear();
                s_trLast(t) = t.transform.position; s_trPool(t) = 0;
            }
            catch { }
        }

        // Fuer ALLE Waffen-Schweife im Spiel (auch nachtraeglich angezogene Waffen, Anprobe-Figuren, eigene Figur):
        // springt der Schweif-Punkt mehr als 3 m zwischen zwei Bildern, Punkte leeren
        private readonly Dictionary<MeleeWeaponTrail, Vector3> m_trailLast = new Dictionary<MeleeWeaponTrail, Vector3>();
        private readonly List<MeleeWeaponTrail> m_trailDead = new List<MeleeWeaponTrail>();
        public static int TrailJumpsProbe, TrailJumpsLocal, TrailInstances;
        public static readonly Dictionary<string, int> TrailJumpRoots = new Dictionary<string, int>();

        private void FixTrailJumps()
        {
            var inst = MeleeWeaponTrail.Instances;
            TrailInstances = inst.Count;
            for (int i = 0; i < inst.Count; i++)
            {
                var t = inst[i] as MeleeWeaponTrail;
                if (t == null) continue;
                Vector3 p = t.transform.position;
                bool had = m_trailLast.TryGetValue(t, out var last);
                m_trailLast[t] = p;
                if (!had) { ClearTrail(t); continue; }     // neu: evtl. schon Punkte vom Erzeugungsort (Ursprung, Anprobe ...)
                if ((p - last).sqrMagnitude <= 9f) continue;
                ClearTrail(t);
                TrailJumps++;
                var root = t.transform.root;
                string rn = root != null ? root.name : "?";
                if (rn == "RustyCrowd_Anprobe") TrailJumpsProbe++;
                else if (Player.m_localPlayer != null && root == Player.m_localPlayer.transform) TrailJumpsLocal++;
                if (TrailJumpRoots.Count < 40 || TrailJumpRoots.ContainsKey(rn)) { TrailJumpRoots.TryGetValue(rn, out int c); TrailJumpRoots[rn] = c + 1; }
            }
            if (Time.frameCount % 300 == 0)
            {
                m_trailDead.Clear();
                foreach (var kv in m_trailLast) if (kv.Key == null || !kv.Key.isActiveAndEnabled) m_trailDead.Add(kv.Key);
                foreach (var k in m_trailDead) m_trailLast.Remove(k);
            }
        }

        private static readonly int s_fwdSpeedHash = Animator.StringToHash("forward_speed");
        private void LateUpdate()
        {
            if (S.Any) { try { FixTrailJumps(); } catch { } }
            if (!S.Any || !S.Impostor || !ImpostorSystem.I.Ready) return;
            var cam = Utils.GetMainCamera();
            if (cam == null) return;
            Sw.Start();
            try
            {
                float now = Time.time, dt = Time.deltaTime;
                Prof.B(Prof.LatePre);
                m_imp.Clear();
                foreach (var st in m_list)
                {
                    if (!st.ImpOn) continue;
                    if (st.Ghost) { if (st.Imp.Count > 0) m_imp.Add(st); continue; }
                    if (st.P == null) continue;
                    if (!st.Dormant)
                    {
                        if (st.ActionClip >= 0) st.ActionT += dt;
                        st.ImpRoot = st.Anim.transform.localToWorldMatrix;
                        st.ImpSpeed = Mathf.Abs(st.Anim.GetFloat(s_fwdSpeedHash));
                    }
                    m_imp.Add(st);
                }
                var imp = ImpostorSystem.I;
                CrowdNetClient.RefreshRel();
                imp.BeginFrame(cam);
                Prof.E(Prof.LatePre);
                Prof.B(Prof.Par);
                SwImpPar.Start();
                System.Threading.Tasks.Parallel.For(0, m_imp.Count, i =>
                {
                    var st = m_imp[i];
                    if (st.Dormant) TickDormant(st, now, dt);
                    imp.Compute(st);
                });
                SwImpPar.Stop();
                Prof.E(Prof.Par);
                Prof.B(Prof.Coll);
                // Collider grob mitziehen (Unity-Aufrufe nur auf dem Hauptthread)
                foreach (var st in m_imp)
                {
                    if (st.Dormant && !st.Ghost && st.P != null && now >= st.NextColl)
                    {
                        st.NextColl = now + 0.15f + (float)m_rng.NextDouble() * 0.05f;
                        st.P.transform.SetPositionAndRotation(st.DrawPos, st.DrawRot);
                    }
                }
                Prof.E(Prof.Coll);
                Prof.B(Prof.Submit);
                imp.Submit(m_imp);
                Prof.E(Prof.Submit);
                if (ProbeOn) MotionProbe(dt);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Impostor: " + e); }
            Sw.Stop();
            try { AfterDraw?.Invoke(); } catch { }      // Messungen direkt nach dem Setzen der Figuren (Selbsttest)
        }

        // ---------------------------------------------------------------- Messung: unnatuerliche Bewegung
        // Zaehlt pro gezeichneter Figur (bis 120 m): "Sprint" = laeuft sichtbar viel schneller als sie eigentlich laeuft
        // (so sieht das Zurechtziehen nach einer falschen Vorhersage aus), "Sprung" = > 1 m in einem Bild.
        public bool ProbeOn;
        public int ProbeSprints, ProbeJumps, ProbeFigs; public double ProbeFigSec, ProbeFastSec;
        private void MotionProbe(float dt)
        {
            var me = Player.m_localPlayer;
            // nach einem Haenger (Bildschirmfoto, Laden) ist die gemerkte Position alt -> diesen Frame nur neu merken
            if (me == null || dt <= 0f || dt > 0.2f) { m_probeStale = true; return; }
            bool stale = m_probeStale; m_probeStale = false;
            Vector3 mp = me.transform.position;
            int figs = 0;
            foreach (var st in m_list)
            {
                if (st.Crowd == null || (!st.Ghost && st.P == null)) continue;
                Vector3 p = (st.Ghost || (st.ImpOn && st.Dormant)) ? st.DrawPos : st.P.transform.position;
                float ddx = p.x - mp.x, ddz = p.z - mp.z;
                if (ddx * ddx + ddz * ddz > 120f * 120f) { st.ProbeHas = false; continue; }
                figs++;
                if (st.ProbeHas && !stale)
                {
                    float sx = p.x - st.ProbePos.x, sz = p.z - st.ProbePos.z;
                    float step = Mathf.Sqrt(sx * sx + sz * sz), v = step / dt;
                    float nominal = Mathf.Sqrt(st.Crowd.Vel.x * st.Crowd.Vel.x + st.Crowd.Vel.z * st.Crowd.Vel.z);
                    // wer gerade stehen bleibt, laeuft die letzte Strecke noch mit seinem alten Tempo -> das zaehlt nicht als Sprint
                    st.ProbeNom = Mathf.Max(nominal, st.ProbeNom - 6f * dt); nominal = st.ProbeNom;
                    float lim = Mathf.Max(nominal, 4.5f) * 1.5f + 1.5f;
                    ProbeFigSec += dt;
                    bool live = !(st.Ghost || (st.ImpOn && st.Dormant));
                    if (live != st.ProbeLiveWas) { st.ProbeLiveWas = live; ProbeSwitch++; if (step > 0.25f) ProbeSwitchJump++; }
                    if (step > 1f && v > lim * 1.5f) { ProbeJumps++; st.ProbeIn = false; if (live) ProbeLive++; ProbeNote(st, v, nominal, step, dt, mp, "Sprung"); }
                    else if (v > lim) { ProbeFastSec += dt; if (!st.ProbeIn) { st.ProbeIn = true; ProbeSprints++; if (live) ProbeLive++; ProbeNote(st, v, nominal, step, dt, mp, "Sprint"); } }
                    else st.ProbeIn = false;
                    // Haenger: soll laufen (gezeichnete Bahn >= 3 m/s), steht in diesem Frame aber fast
                    float ds = st.Crowd.DrawSpeed(Time.time);
                    if (ds >= 3f) { ProbeMoveSec += dt; if (v < ds * 0.3f) ProbeStallSec += dt; }
                }
                st.ProbePos = p; st.ProbeHas = true;
            }
            ProbeFigs = figs;
        }
        public int ProbeLive, ProbeSwitch, ProbeSwitchJump;
        private bool m_probeStale;
        public double ProbeMoveSec, ProbeStallSec;
        private readonly System.Text.StringBuilder m_probeNotes = new System.Text.StringBuilder();
        private int m_probeNoteN;
        private void ProbeNote(PState st, float v, float nominal, float step, float dt, Vector3 mp, string kind)
        {
            if (m_probeNoteN >= 6) return;
            m_probeNoteN++;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var c = st.Crowd; float now = Time.time;
            Vector3 p = (st.Ghost || st.ImpOn) ? st.DrawPos : st.P.transform.position;
            m_probeNotes.Append(" [").Append(kind).Append(st.Ghost ? " Geist" : st.ImpOn ? (st.Dormant ? " Impostor" : " Impostor(wach)") : " echt")
                .Append(" v ").Append(v.ToString("0.0", ci)).Append(" soll ").Append(nominal.ToString("0.0", ci)).Append(" Schritt ").Append(step.ToString("0.00", ci))
                .Append(" dt ").Append((dt * 1000f).ToString("0", ci)).Append("ms dist ").Append(Vector3.Distance(p, mp).ToString("0", ci))
                .Append(" Verz ").Append(c.Delay.ToString("0.00", ci)).Append(" seit ").Append((now - c.Time).ToString("0.00", ci))
                .Append(now - c.Delay >= c.TA ? " hochger." : " Strecke " + c.ChordSpeed.ToString("0.0", ci))
                .Append(" off ").Append(st.DrawOff.magnitude.ToString("0.00", ci)).Append(c.Mounted ? " Reiter" : "").Append(']');
        }
        public string ProbeText()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            double min = ProbeFigSec / 60.0;
            string t = "Bewegung (" + ProbeFigs + " Figuren < 120 m): Sprints " + ProbeSprints + ", Spruenge " + ProbeJumps
                + (min > 0 ? " = " + ((ProbeSprints + ProbeJumps) / min * 100.0).ToString("0", ci) + " je 100 Figuren-Minuten, zu schnell " + (ProbeFastSec / ProbeFigSec * 1000.0).ToString("0.0", ci) + " Promille der Zeit" : "");
            t += ", Haenger " + (ProbeMoveSec > 0 ? (ProbeStallSec / ProbeMoveSec * 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "-") + " Promille der Laufzeit";
            ProbeMoveSec = ProbeStallSec = 0;
            t += ", davon echte Figuren " + ProbeLive + ", Wechsel echt/vereinfacht " + ProbeSwitch + " (mit Ruck " + ProbeSwitchJump + ")" + m_probeNotes;
            ProbeSprints = ProbeJumps = ProbeLive = ProbeSwitch = ProbeSwitchJump = 0; ProbeFigSec = ProbeFastSec = 0; m_probeNotes.Length = 0; m_probeNoteN = 0;
            return t;
        }

        private PState Create(Player p)
        {
            var st = new PState { P = p, CreatedAt = Time.time };
            st.Anim = p.GetComponentInChildren<Animator>();
            st.Vis = p.GetComponent<VisEquipment>();
            st.Cae = p.GetComponentInChildren<CharacterAnimEvent>();
            st.Zsa = p.GetComponent<ZSyncAnimation>();
            st.Body = st.Vis != null ? st.Vis.m_bodyModel : null;
            st.NextRefresh = 0f;
            st.Nview = p.GetComponent<ZNetView>();
            st.Zdo = st.Nview != null ? st.Nview.GetZDO() : null;
            if (st.Anim != null) { st.OrigCull = st.Anim.cullingMode; st.Anim.keepAnimatorStateOnDisable = true; }
            if (!s_dumped)
            {
                s_dumped = true;
                Dump(p);
            }
            return st;
        }

        private static bool s_dumped;

        private static void Dump(Player p)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("Crowd: Aufbau eines fremden Spielers (" + p.GetPlayerName() + "):");
                foreach (var c in p.GetComponentsInChildren<Component>(true))
                {
                    if (c is Transform) continue;
                    string extra = "";
                    if (c is Animator a) extra = " cull=" + a.cullingMode + " update=" + a.updateMode + " layers=" + a.layerCount + " root=" + a.applyRootMotion;
                    if (c is SkinnedMeshRenderer smr) extra = " bones=" + smr.bones.Length + " verts=" + (smr.sharedMesh != null ? smr.sharedMesh.vertexCount : 0) + " mats=" + smr.sharedMaterials.Length + " shadow=" + smr.shadowCastingMode + " q=" + smr.quality + " offscreen=" + smr.updateWhenOffscreen;
                    if (c is MeshRenderer mr) extra = " mats=" + mr.sharedMaterials.Length + " shadow=" + mr.shadowCastingMode;
                    if (c is LODGroup lg) extra = " lods=" + lg.lodCount;
                    if (c is Cloth cl) extra = " cloth verts=" + cl.vertices.Length;
                    if (c is Light li) extra = " enabled=" + li.enabled + " type=" + li.type + " range=" + li.range + " int=" + li.intensity + " shadows=" + li.shadows + " active=" + li.gameObject.activeInHierarchy;
                    if (c is Behaviour bh && !(c is Light)) extra += " en=" + bh.enabled;
                    if (c is Renderer rr) extra += " en=" + rr.enabled + " act=" + rr.gameObject.activeInHierarchy;
                    sb.AppendLine("  " + c.gameObject.name + " : " + c.GetType().Name + extra);
                }
                CrowdPlugin.Log.LogInfo(sb.ToString());
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Dump: " + e.Message); }
        }

        private void RefreshParts(PState st)
        {
            if (st.P == null) return;
            var rends = st.P.GetComponentsInChildren<Renderer>(true);
            var orig = new ShadowCastingMode[rends.Length];
            var origEn = new bool[rends.Length];
            var shOff = new bool[rends.Length];
            var hid = new bool[rends.Length];
            for (int i = 0; i < rends.Length; i++)
            {
                int old = Array.IndexOf(st.Rends, rends[i]);
                if (old >= 0)
                {
                    orig[i] = st.OrigShadow[old];
                    origEn[i] = st.OrigEnabled[old];
                    shOff[i] = st.ShadowOff[old];
                    hid[i] = st.HiddenByUs[old];
                }
                else
                {
                    orig[i] = rends[i].shadowCastingMode;
                    origEn[i] = rends[i].enabled;
                }
            }
            st.Rends = rends; st.OrigShadow = orig; st.OrigEnabled = origEn; st.ShadowOff = shOff; st.HiddenByUs = hid;

            var cloths = st.P.GetComponentsInChildren<Cloth>(true);
            var cOff = new bool[cloths.Length];
            for (int i = 0; i < cloths.Length; i++)
            {
                int old = Array.IndexOf(st.Cloths, cloths[i]);
                if (old >= 0) cOff[i] = st.ClothOff[old];
            }
            st.Cloths = cloths; st.ClothOff = cOff;

            // Umhaenge laufen ueber MagicaCloth (eigenes Stoff-System), Lichter ueber Light + LightLod
            var mag = new List<Behaviour>();
            var lights = new List<Behaviour>();
            var trails = new List<Behaviour>();
            foreach (var comp in st.P.GetComponentsInChildren<Component>(true))
            {
                if (!(comp is Behaviour b) || b == null) continue;
                string tn = b.GetType().Name;
                if (tn == "MagicaCloth") mag.Add(b);
                else if (b is MeleeWeaponTrail) trails.Add(b);
                else if (b is Light || tn == "LightLod") lights.Add(b);
            }
            st.Magica = Keep(st.Magica, st.MagicaOff, mag, out st.MagicaOff);
            st.Lights = Keep(st.Lights, st.LightOff, lights, out st.LightOff);
            st.Trails = Keep(st.Trails, st.TrailOff, trails, out st.TrailOff);

            // Partikel (Atemwolke, Upgrade-Glanz): nur reine Partikel-Objekte ohne Kinder abschalten
            var ps = new List<GameObject>();
            foreach (var r in rends)
            {
                if (r == null || r.GetType().Name != "ParticleSystemRenderer") continue;
                var go = r.gameObject;
                if (go.transform.childCount == 0 && go.GetComponents<Component>().Length <= 3) ps.Add(go);
            }
            var psArr = ps.ToArray();
            var psOff = new bool[psArr.Length];
            for (int i = 0; i < psArr.Length; i++)
            {
                int o = Array.IndexOf(st.PsGos, psArr[i]);
                if (o >= 0) psOff[i] = st.PsOff[o];
            }
            st.PsGos = psArr; st.PsOff = psOff;
        }

        private static Behaviour[] Keep(Behaviour[] old, bool[] oldOff, List<Behaviour> now, out bool[] off)
        {
            var arr = now.ToArray();
            off = new bool[arr.Length];
            for (int i = 0; i < arr.Length; i++)
            {
                int o = Array.IndexOf(old, arr[i]);
                if (o >= 0) off[i] = oldOff[o];
            }
            return arr;
        }

        // 06.12. abends gefunden: Umhaenge (MagicaCloth) an/aus schalten laesst den MagicaManager mit der Zeit immer teurer werden
        // (Schlacht 1000 Bots: 1,9 -> 8,2 ms/Frame in 8 min, FPS 45 -> 33, weiter linear). Ohne Umschalten: 1,2 ms flach, FPS 46.
        // Deshalb ab 0.5.2 nie mehr an/aus schalten. -crowd_magicatoggle 1 = altes Verhalten (nur zum Vergleichen).
        public static readonly bool MagicaToggle = CrowdBench.Arg("-crowd_magicatoggle", "0") != "0";
        private static void Toggle(Behaviour[] arr, bool[] off, bool disable)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                var b = arr[i];
                if (b == null) continue;
                if (disable) { if (b.enabled) { b.enabled = false; off[i] = true; } }
                else if (off[i]) { b.enabled = true; off[i] = false; }
            }
        }

        private void SetTier(PState st, int tier, float now)
        {
            st.Tier = tier;
            bool cheap = S.Any && tier >= 1;

            // Schatten
            bool shadowsOff = S.Any && S.Shadows && tier >= S.ShadowMinTier;
            for (int i = 0; i < st.Rends.Length; i++)
            {
                var r = st.Rends[i];
                if (r == null) continue;
                if (shadowsOff)
                {
                    if (!st.ShadowOff[i] && r.shadowCastingMode != ShadowCastingMode.Off)
                    {
                        st.OrigShadow[i] = r.shadowCastingMode;
                        r.shadowCastingMode = ShadowCastingMode.Off;
                        st.ShadowOff[i] = true;
                    }
                }
                else if (st.ShadowOff[i])
                {
                    r.shadowCastingMode = st.OrigShadow[i];
                    st.ShadowOff[i] = false;
                }
                // Nur fuer die Messung: alles unsichtbar
                bool hide = S.Any && ((S.Hide && cheap) || (S.HideFar && tier >= 2));
                if (hide)
                {
                    if (!st.HiddenByUs[i] && r.enabled) { st.OrigEnabled[i] = true; r.enabled = false; st.HiddenByUs[i] = true; }
                }
                else if (st.HiddenByUs[i])
                {
                    r.enabled = st.OrigEnabled[i];
                    st.HiddenByUs[i] = false;
                }
            }

            // Umhang-Stoffsimulation
            bool clothOff = S.Any && S.Cloth && tier >= S.ClothMinTier;
            for (int i = 0; i < st.Cloths.Length; i++)
            {
                var c = st.Cloths[i];
                if (c == null) continue;
                if (clothOff) { if (c.enabled) { c.enabled = false; st.ClothOff[i] = true; } }
                else if (st.ClothOff[i]) { c.enabled = true; st.ClothOff[i] = false; }
            }

            if (MagicaToggle) Toggle(st.Magica, st.MagicaOff, clothOff);
            Toggle(st.Trails, st.TrailOff, S.Any && S.Trails && (tier >= 1 || Time.time - st.CreatedAt < 2f));
            bool psOffNow = S.Any && S.Particles && tier >= 1;
            for (int i = 0; i < st.PsGos.Length; i++)
            {
                var go = st.PsGos[i];
                if (go == null) continue;
                if (psOffNow) { if (go.activeSelf) { go.SetActive(false); st.PsOff[i] = true; } }
                else if (st.PsOff[i]) { go.SetActive(true); st.PsOff[i] = false; }
            }
            Toggle(st.Lights, st.LightOff, S.Any && S.Lights && tier >= S.LightMinTier);

            // Animation
            if (st.Anim != null)
            {
                bool norm = (cheap || S.AllTiers) && S.Any && S.AnimNormal;
                if (norm && !st.UpdByUs) { st.OrigUpd = st.Anim.updateMode; st.Anim.updateMode = AnimatorUpdateMode.Normal; st.UpdByUs = true; }
                else if (!norm && st.UpdByUs) { st.Anim.updateMode = st.OrigUpd; st.UpdByUs = false; }

                bool cull = (cheap || S.AllTiers) && S.Any && S.Cull;
                if (cull && !st.CullByUs) { st.OrigCull = st.Anim.cullingMode; st.Anim.cullingMode = AnimatorCullingMode.CullCompletely; st.CullByUs = true; }
                else if (!cull && st.CullByUs) { st.Anim.cullingMode = st.OrigCull; st.CullByUs = false; }

                // Mit Impostorn sind nur noch wenige echte Spieler uebrig (max RealMax): die rechnet Unity selbst,
                // gebuendelt auf mehreren Kernen - das ist schneller als unser Budget von Hand auf dem Hauptthread
                bool throttle = cheap && S.Anim != 0 && !(S.Impostor && ImpostorSystem.I.Ready);
                if (throttle && !st.AnimByUs)
                {
                    st.Anim.keepAnimatorStateOnDisable = true;
                    st.Anim.enabled = false;
                    st.AnimByUs = true;
                    st.LastAnimT = now;
                    st.NextAnimT = now + (float)m_rng.NextDouble() / RateFor(tier);
                }
                else if (!throttle && st.AnimByUs)
                {
                    if (st.ToggledOn) { st.Anim.speed = st.SavedSpeed; st.ToggledOn = false; }
                    st.Anim.enabled = true;
                    st.AnimByUs = false;
                }
                st.AnimManual = throttle && (S.Anim == 1 || S.Anim == 3 || S.Anim == 4);
            }
        }

        public void RestoreAll()
        {
            ClearGhosts();
            AfterAnimation();
            foreach (var st in m_states.Values) if (st.ImpOn && st.P != null) ExitImpostor(st);
            var keep = S;
            S = LodSettings.Off();
            foreach (var st in m_states.Values)
            {
                if (st.P == null) continue;
                SetTier(st, 0, Time.time);
            }
            S = keep;
            foreach (var st in m_states.Values) st.Tier = -1;
        }

        // Wird von VisEquipment.CustomUpdate gefragt: diesen Frame auslassen?
        public bool SkipVis(VisEquipment v)
        {
            if (!S.Any || !S.Vis) return false;
            if (!ByVis.TryGetValue(v, out var st) || st.Tier < 1) return false;
            float now = Time.time;
            if (now < st.NextVisT) return true;
            st.NextVisT = now + (st.Tier == 1 ? 0.25f : 1f) + (float)m_rng.NextDouble() * 0.1f;
            return false;
        }

        public Animator SkipIK(CharacterAnimEvent c)
        {
            if (!S.Any || !S.IK) return null;
            return ByCae.TryGetValue(c, out var st) && st.Tier >= 1 ? st.Anim : null;
        }

        private GUIStyle m_style;
        private float m_fpsAvg;

        private void OnGUI()
        {
            if (CrowdDirector.Clean) return;
            if (CrowdPlugin.Bench && CrowdBench.Arg("-crowd_gui", "0") != "1") return;
            bool toast = Time.unscaledTime < m_toastUntil;
            if (!toast && !CrowdPlugin.CfgShowStats.Value) return;
            // 11.12. (Test 1: "FPS-Leiste verschwindet nach dem ersten Tod"): sie stand nur da, solange mindestens 20 Spieler geladen
            // waren - nach dem Respawn abseits der Menge war sie weg. Auf einem Vastheim-Server jetzt immer.
            if (Remote < 20 && !toast && !EventNet.Connected) return;
            if (m_style == null)
            {
                m_style = new GUIStyle(GUI.skin.label) { fontSize = 15 };
                m_style.normal.textColor = Color.white;
            }
            m_fpsAvg = Mathf.Lerp(m_fpsAvg <= 0f ? 60f : m_fpsAvg, 1f / Mathf.Max(0.001f, Time.unscaledDeltaTime), 0.05f);
            string txt = toast ? m_toast : ("FPS " + m_fpsAvg.ToString("0") + "  |  Crowd LOD " + (S.Any ? "ON" : "OFF") + " (F8)" + (CrowdPlugin.LowEnd ? " low-end" : "") + "  |  players nearby " + Remote + ", on screen " + Visible
                + (S.Any ? "  |  full " + TierCount[0] + " / mid " + TierCount[1] + " / far " + (TierCount[2] + TierCount[3]) + (S.Impostor ? " (impostors " + ImpCount + ")" : "") : ""));
            GUI.Label(new Rect(12, 8, 900, 26), txt, m_style);
        }
    }
}
