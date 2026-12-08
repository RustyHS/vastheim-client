using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RustyCrowd
{
    // Ferne Spieler als "Impostor": statt ~10 Einzelteilen mit Skelett, Animator und Stoff werden vorgebackene
    // Posen (Lauf-/Gehzyklus) gezeichnet, gleiche Teile mehrerer Spieler in einem Rutsch (GPU-Instancing).
    // Die Posen kommen von einer unsichtbaren Puppe (Kopie eines Spieler-Skeletts), die einmal durch die
    // Animationen laeuft. Jedes Ausruestungsteil wird einmal pro Pose gebacken und dann von allen benutzt.
    public class ImpostorSystem
    {
        public static ImpostorSystem I = new ImpostorSystem();

        public bool Ready;
        public string Failed;
        private bool m_initTried;

        private GameObject m_holder;
        private Transform m_man;                 // Puppe (Kopie des "Visual"-Objekts)
        private Animator m_manAnim;
        private Transform[] m_bones;             // alle Transforms der Puppe in fester Reihenfolge
        private readonly Dictionary<string, Transform> m_byName = new Dictionary<string, Transform>();
        private readonly Dictionary<Transform, int> m_index = new Dictionary<Transform, int>();
        private SkinnedMeshRenderer m_bakeSmr;

        public class Clip
        {
            public string Name = "";
            public float Speed, Length;
            public int N;
            public Vector3[][] Pos;
            public Quaternion[][] Rot;
            public Matrix4x4[][] Mat;            // Knochen relativ zur Puppe
        }
        public readonly List<Clip> Clips = new List<Clip>();
        public int Loco;                                   // Anzahl Lauf-Zyklen (danach Angriffe usw.)
        private readonly Dictionary<string, int> m_actions = new Dictionary<string, int>();

        public class Part
        {
            public Mesh Src;
            public SkinnedMeshRenderer SrcSmr;    // Vorlage zum Backen (von einem echten Spieler)
            public Transform[] SrcBones;
            public Transform SrcRoot;
            public readonly List<Mesh[]> Frames = new List<Mesh[]>();   // [clip][frame]
            public Transform[] ManBones;          // zugeordnete Puppen-Knochen (einmal ermittelt)
            public Transform ManRoot;
            public readonly List<bool> Done = new List<bool>();
            public bool Ready, Failed, Queued;
            public int SubCount;
        }
        // 07.12. abends (t2mem2): Teile wurden nach der Mesh-ID gemerkt. Bart, Haare, Umhang usw. sind aber pro Spieler-Objekt KOPIEN
        // ("Beard_01(Clone)(Clone)") -> jeder neue echte Spieler bekam eigene Teile und es wurden alle Bewegungen neu gebacken,
        // nie wieder freigegeben (27.000 namenlose Meshes nach einem Test, 300.000 nach 13). Jetzt: gleicher Name (ohne "(Clone)"),
        // gleiche Eckenzahl und Untermeshes = dasselbe Teil.
        private readonly Dictionary<string, Part> m_parts = new Dictionary<string, Part>();
        private readonly Dictionary<int, Part> m_partById = new Dictionary<int, Part>();
        public static long PartKeyShared;
        public int PartCount => m_parts.Count;
        private static string StableKey(Mesh m)
        {
            string n = m.name ?? "";
            n = n.Replace("(Clone)", "").Replace(" Instance", "").Trim();
            // dazu Knochenzahl und Groesse, damit zwei verschiedene Teile mit zufaellig gleichem Namen (z. B. "default") nie verwechselt werden
            Vector3 sz = m.bounds.size;
            int bp = 0; try { bp = m.bindposeCount; } catch { }
            return n + "|" + m.vertexCount + "|" + m.subMeshCount + "|" + bp + "|" + Mathf.RoundToInt(sz.x * 1000f) + "," + Mathf.RoundToInt(sz.y * 1000f) + "," + Mathf.RoundToInt(sz.z * 1000f);
        }
        private readonly Queue<KeyValuePair<Part, int>> m_queue = new Queue<KeyValuePair<Part, int>>();
        private int m_bakeClip, m_bakeFrame;
        private Part m_baking;

        public class PartInst
        {
            public Part P;                        // gebackenes Hautteil (oder null)
            public Mesh Rigid;                    // starres Teil (Helm, Waffe)
            public int Bone;                      // Index in der Puppe
            public Matrix4x4 Offset;              // Knochen -> Teil
            public Material[] Mats;
            public int Layer;
            public Look L;                        // gemeinsamer Batch-Speicher fuer gleiches Teil + gleiche Materialien
            public int SubCount;
        }

        // Pro (Teil, Materialien) einmal: direkte Batch-Verweise je Bewegung/Bild/Untermesh (kein Suchen pro Frame)
        public class Look
        {
            public readonly List<Batch[]> ByClip = new List<Batch[]>();
        }
        private readonly Dictionary<string, Look> m_looks = new Dictionary<string, Look>();

        // Diagnose: welche Teile/Materialien erzeugen die vielen Looks?
        public string LookStats()
        {
            var byPart = new Dictionary<string, int>(); var byMat = new Dictionary<string, int>();
            foreach (var k in m_looks.Keys)
            {
                var parts = k.Split('|');
                string pn = parts[0];
                if (int.TryParse(pn, out int id)) { if (s_meshNames.TryGetValue(id, out var nm)) pn = nm; }
                byPart.TryGetValue(pn, out int c); byPart[pn] = c + 1;
            }
            foreach (var k in m_matCache.Keys)
            {
                var parts = k.Split('|');
                string mn = parts.Length > 1 ? parts[1] : k;
                byMat.TryGetValue(mn, out int c); byMat[mn] = c + 1;
            }
            var lp = new List<KeyValuePair<string, int>>(byPart); lp.Sort((a, b) => b.Value.CompareTo(a.Value));
            var lm = new List<KeyValuePair<string, int>>(byMat); lm.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new System.Text.StringBuilder("Looks je Teil: ");
            for (int i = 0; i < Math.Min(12, lp.Count); i++) sb.Append(lp[i].Key).Append('=').Append(lp[i].Value).Append(' ');
            sb.Append("| Materialien je Name: ");
            for (int i = 0; i < Math.Min(12, lm.Count); i++) sb.Append(lm[i].Key).Append('=').Append(lm[i].Value).Append(' ');
            return sb.ToString();
        }
        private static readonly Dictionary<int, string> s_meshNames = new Dictionary<int, string>();

        private Look LookFor(PartInst pi)
        {
            try { var src = pi.P != null ? pi.P.Src : pi.Rigid; int id = pi.P != null ? pi.P.Src.GetInstanceID() : -pi.Rigid.GetInstanceID(); if (!s_meshNames.ContainsKey(id)) s_meshNames[id] = (pi.P != null ? "S:" : "R:") + src.name; } catch { }
            var sb = new System.Text.StringBuilder();
            sb.Append(pi.P != null ? pi.P.Src.GetInstanceID() : -pi.Rigid.GetInstanceID()).Append('|').Append(pi.Layer);
            foreach (var m in pi.Mats) sb.Append('|').Append(m != null ? m.GetInstanceID() : 0);
            string k = sb.ToString();
            if (!m_looks.TryGetValue(k, out var l)) { l = new Look(); m_looks[k] = l; }
            return l;
        }

        public int PartsReady => m_ready;
        private int m_ready;
        public int DrawnPlayers, DrawCalls, Instances;
        public int StatLooks => m_looks.Count;
        public int StatMats => m_matCache.Count;
        public int StatSkinCalls, StatRigidCalls, StatSkinInst, StatRigidInst;
        public readonly Stopwatch SwBake = new Stopwatch(), SwDraw = new Stopwatch();
        private readonly HashSet<string> m_loggedErr = new HashSet<string>();

        private static readonly float[] s_speeds = { 0f, 1.6f, 4.0f, 7.0f };
        private const int Frames = 16;

        // ---------------------------------------------------------------- Puppe + Posen
        public void TryInit(Player src)
        {
            if (m_initTried || src == null) return;
            m_initTried = true;
            try
            {
                var anim = src.GetComponentInChildren<Animator>();
                if (anim == null || anim.runtimeAnimatorController == null) { Failed = "kein Animator"; return; }
                m_holder = new GameObject("RustyCrowd_Puppe");
                UnityEngine.Object.DontDestroyOnLoad(m_holder);
                m_holder.SetActive(false);
                m_holder.transform.position = new Vector3(0f, -5000f, 0f);
                var clone = UnityEngine.Object.Instantiate(anim.gameObject, m_holder.transform, false);
                clone.name = "Puppe";
                m_man = clone.transform;
                m_man.localPosition = Vector3.zero;
                m_man.localRotation = Quaternion.identity;
                Strip(clone);
                m_manAnim = clone.GetComponent<Animator>();
                foreach (var r in clone.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;

                var bakeGo = new GameObject("Backform");
                bakeGo.transform.SetParent(m_man, false);
                m_bakeSmr = bakeGo.AddComponent<SkinnedMeshRenderer>();
                m_bakeSmr.forceRenderingOff = true;
                m_bakeSmr.updateWhenOffscreen = true;

                IndexBones();
                m_holder.SetActive(true);
                m_manAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                m_manAnim.updateMode = AnimatorUpdateMode.Normal;
                m_manAnim.applyRootMotion = false;
                m_manAnim.keepAnimatorStateOnDisable = true;
                m_manAnim.Rebind();
                m_manAnim.Update(0f);
                m_manAnim.enabled = false;

                var sb = new System.Text.StringBuilder("Impostor: Animator-Parameter: ");
                foreach (var p in m_manAnim.parameters) sb.Append(p.name).Append('(').Append(p.type).Append(") ");
                CrowdPlugin.Log.LogInfo(sb.ToString());

                foreach (float sp in s_speeds) Clips.Add(Record(sp));
                Loco = Clips.Count;
                var trig = new System.Text.StringBuilder("Impostor: Trigger: ");
                foreach (var p in m_manAnim.parameters) if (p.type == AnimatorControllerParameterType.Trigger) trig.Append(p.name).Append(' ');
                CrowdPlugin.Log.LogInfo(trig.ToString());
                Ready = true;
                CrowdPlugin.Log.LogInfo("Impostor: Puppe fertig, " + m_bones.Length + " Knochen, Zyklen " + string.Join(", ", Clips.ConvertAll(c => c.Speed + "m/s " + c.Length.ToString("0.00") + "s").ToArray()));
            }
            catch (Exception e)
            {
                Failed = e.Message;
                CrowdPlugin.Log.LogWarning("Impostor: Puppe fehlgeschlagen: " + e);
            }
        }

        private static void Strip(GameObject go)
        {
            for (int pass = 0; pass < 3; pass++)
            {
                foreach (var c in go.GetComponentsInChildren<Component>(true))
                {
                    if (c == null || c is Transform || c is Renderer || c is MeshFilter) continue;
                    if (c is Animator && c.gameObject == go) continue;
                    try { UnityEngine.Object.DestroyImmediate(c); } catch { }
                }
            }
            // Partikel-Renderer ohne Partikelsystem sind nutzlos
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (r != null && r.GetType().Name == "ParticleSystemRenderer") { try { UnityEngine.Object.DestroyImmediate(r); } catch { } }
        }

        private void IndexBones()
        {
            var all = m_man.GetComponentsInChildren<Transform>(true);
            m_bones = all;
            m_byName.Clear();
            m_index.Clear();
            for (int i = 0; i < all.Length; i++)
            {
                if (!m_byName.ContainsKey(all[i].name)) m_byName[all[i].name] = all[i];
                m_index[all[i]] = i;
            }
        }

        private void SetParams(float speed)
        {
            foreach (var p in m_manAnim.parameters)
            {
                switch (p.type)
                {
                    case AnimatorControllerParameterType.Float: m_manAnim.SetFloat(p.nameHash, 0f); break;
                    case AnimatorControllerParameterType.Int: m_manAnim.SetInteger(p.nameHash, 0); break;
                    case AnimatorControllerParameterType.Bool: m_manAnim.SetBool(p.nameHash, p.name == "onGround"); break;
                }
            }
            m_manAnim.SetFloat("forward_speed", speed);
            m_manAnim.SetFloat("animation_speed", 1f);
        }

        private Clip Record(float speed)
        {
            SetParams(speed);
            for (int i = 0; i < 30; i++) m_manAnim.Update(0.1f);
            float len = m_manAnim.GetCurrentAnimatorStateInfo(0).length;
            if (float.IsNaN(len) || len < 0.3f) len = 1f;
            if (len > 3f) len = 3f;
            var c = new Clip { Speed = speed, Length = len, N = Frames };
            c.Pos = new Vector3[Frames][]; c.Rot = new Quaternion[Frames][]; c.Mat = new Matrix4x4[Frames][];
            Matrix4x4 rootInv = m_man.worldToLocalMatrix;
            for (int f = 0; f < Frames; f++)
            {
                m_manAnim.Update(len / Frames);
                var pos = new Vector3[m_bones.Length];
                var rot = new Quaternion[m_bones.Length];
                var mat = new Matrix4x4[m_bones.Length];
                for (int b = 0; b < m_bones.Length; b++)
                {
                    pos[b] = m_bones[b].localPosition;
                    rot[b] = m_bones[b].localRotation;
                    mat[b] = rootInv * m_bones[b].localToWorldMatrix;
                }
                c.Pos[f] = pos; c.Rot[f] = rot; c.Mat[f] = mat;
            }
            return c;
        }

        private void ApplyPose(Clip c, int f)
        {
            var pos = c.Pos[f]; var rot = c.Rot[f];
            for (int b = 0; b < pos.Length && b < m_bones.Length; b++)
            {
                if (m_bones[b] == null || m_bones[b] == m_man) continue;
                m_bones[b].localPosition = pos[b];
                m_bones[b].localRotation = rot[b];
            }
        }

        // Knochen, die die Puppe nicht hat (z. B. Umhang-Knochen), als Hilfsobjekt am naechsten bekannten Elternteil anlegen
        private Transform MapBone(Transform b)
        {
            if (b == null) return null;
            if (m_byName.TryGetValue(b.name, out var t)) return t;
            Transform a = b.parent;
            while (a != null && !m_byName.ContainsKey(a.name)) a = a.parent;
            if (a == null) return null;
            var parent = m_byName[a.name];
            var go = new GameObject(b.name);
            go.transform.SetParent(parent, false);
            Matrix4x4 rel = a.worldToLocalMatrix * b.localToWorldMatrix;
            go.transform.localPosition = rel.GetColumn(3);
            go.transform.localRotation = rel.rotation;
            m_byName[b.name] = go.transform;
            // neue Knochen bekommen keine aufgezeichnete Pose; sie haengen fest am Elternteil
            return go.transform;
        }

        // ---------------------------------------------------------------- Backen
        public Part GetPart(SkinnedMeshRenderer smr)
        {
            var mesh = smr.sharedMesh;
            if (mesh == null) return null;
            int id = mesh.GetInstanceID();
            if (!m_partById.TryGetValue(id, out var p))
            {
                string key = StableKey(mesh);
                if (!m_parts.TryGetValue(key, out p))
                {
                    p = new Part { Src = mesh, SrcSmr = smr, SrcBones = smr.bones, SrcRoot = smr.rootBone, SubCount = mesh.subMeshCount };
                    m_parts[key] = p;
                }
                else PartKeyShared++;
                if (m_partById.Count > 50000) m_partById.Clear();
                m_partById[id] = p;
            }
            // Vorlage war eine Kopie, die inzwischen weg ist -> diese hier nehmen (sonst scheitert das Nachbacken neuer Bewegungen)
            if (p.Src == null) { p.Src = mesh; if (p.Failed && !p.Ready) p.Failed = false; }
            if (!p.Ready && !p.Failed && !p.Queued)
            {
                if (p.SrcSmr == null) { p.SrcSmr = smr; p.SrcBones = smr.bones; p.SrcRoot = smr.rootBone; }
                p.Queued = true;
                for (int c = 0; c < Clips.Count; c++) m_queue.Enqueue(new KeyValuePair<Part, int>(p, c));
            }
            return p;
        }

        // Pro Frame nur ein paar Millisekunden backen
        public void Tick(float budgetMs)
        {
            if (!Ready) return;
            SwBake.Start();
            var sw = Stopwatch.StartNew();
            try
            {
                while (sw.Elapsed.TotalMilliseconds < budgetMs)
                {
                    if (m_baking == null)
                    {
                        if (m_queue.Count == 0) break;
                        var task = m_queue.Dequeue();
                        m_baking = task.Key;
                        m_bakeClip = task.Value;
                        m_bakeFrame = 0;
                        if (m_baking.Failed || !BeginBake(m_baking)) { m_baking.Failed = true; m_baking.Queued = false; m_baking = null; continue; }
                        while (m_baking.Frames.Count <= m_bakeClip) { m_baking.Frames.Add(null); m_baking.Done.Add(false); }
                        m_baking.Frames[m_bakeClip] = new Mesh[Clips[m_bakeClip].N];
                    }
                    var c = Clips[m_bakeClip];
                    ApplyPose(c, m_bakeFrame);
                    var mesh = new Mesh();
                    m_bakeSmr.BakeMesh(mesh, true);
                    FlattenNormals(mesh);
                    mesh.RecalculateBounds();
                    mesh.UploadMeshData(true);
                    m_baking.Frames[m_bakeClip][m_bakeFrame] = mesh;
                    m_bakeFrame++;
                    if (m_bakeFrame >= c.N)
                    {
                        m_baking.Done[m_bakeClip] = true;
                        bool loco = true;
                        for (int i = 0; i < Loco; i++) if (i >= m_baking.Done.Count || !m_baking.Done[i]) loco = false;
                        if (loco && !m_baking.Ready) { m_baking.Ready = true; m_ready++; }
                        m_baking = null;
                    }
                }
            }
            catch (Exception e)
            {
                CrowdPlugin.Log.LogWarning("Impostor: Backen fehlgeschlagen: " + e.Message);
                if (m_baking != null) { m_baking.Failed = true; m_baking.Queued = false; m_baking = null; }
            }
            SwBake.Stop();
        }

        // Beim instanzierten Zeichnen drehen Valheims Shader die Normalen nicht mit -> jede Figur wird beleuchtet,
        // als ob sie nach Norden schaut (wer zur Kamera/Sonne schaut, war fast schwarz). Normalen deshalb
        // ueberwiegend nach oben kippen: das ist von der Drehung um die Hochachse unabhaengig.
        public static float NormalUp = ParseUp();
        private static float ParseUp()
        {
            try { return float.Parse(CrowdBench.Arg("-crowd_impnormal", "0.7"), System.Globalization.CultureInfo.InvariantCulture); } catch { return 0.7f; }
        }
        public static void FlattenNormals(Mesh m)
        {
            if (NormalUp <= 0f || m == null) return;
            var ns = m.normals;
            if (ns == null || ns.Length == 0) return;
            float k = 1f - NormalUp;
            for (int i = 0; i < ns.Length; i++)
            {
                var n = ns[i];
                ns[i] = new Vector3(n.x * k, n.y * k + NormalUp, n.z * k).normalized;
            }
            m.normals = ns;
        }
        private readonly Dictionary<Mesh, Mesh> m_flatRigid = new Dictionary<Mesh, Mesh>();
        public static int RigidFlat, RigidNotReadable;
        private Mesh Flat(Mesh src)
        {
            if (src == null || NormalUp <= 0f) return src;
            if (m_flatRigid.TryGetValue(src, out var f)) return f;
            f = src;
            try
            {
                if (!src.isReadable) { RigidNotReadable++; Unflat.Add(src); CrowdPlugin.Log.LogInfo("Impostor: Starrteil nicht lesbar: " + src.name); }
                if (src.isReadable)
                {
                    RigidFlat++;
                    f = UnityEngine.Object.Instantiate(src);
                    FlattenNormals(f);
                    f.UploadMeshData(true);
                }
            }
            catch { f = src; }
            m_flatRigid[src] = f;
            return f;
        }

        // Sitzhaltung auf dem Lox: ferne Reiter liefen vorher als Impostor mit Renn-Animation 3,4 m in der Luft
        // (und setzten sich hin, sobald sie nah genug fuer ein echtes Objekt waren)
        public int RideClip = -1;
        private bool m_rideTried;
        public int EnsureRideClip()
        {
            if (RideClip >= 0 || m_rideTried || !Ready || Clips.Count >= 40) return RideClip;
            m_rideTried = true;
            try
            {
                SetParams(0f);
                m_manAnim.SetBool("attach_lox", true);
                for (int i = 0; i < 15; i++) m_manAnim.Update(0.1f);
                const int N = 8;
                const float len = 2f;
                var c = new Clip { Name = "ride", Speed = -2f, Length = len, N = N };
                c.Pos = new Vector3[N][]; c.Rot = new Quaternion[N][]; c.Mat = new Matrix4x4[N][];
                Matrix4x4 rootInv = m_man.worldToLocalMatrix;
                for (int f = 0; f < N; f++)
                {
                    m_manAnim.Update(len / N);
                    var pos = new Vector3[m_bones.Length]; var rot = new Quaternion[m_bones.Length]; var mat = new Matrix4x4[m_bones.Length];
                    for (int b = 0; b < m_bones.Length; b++)
                    {
                        pos[b] = m_bones[b].localPosition; rot[b] = m_bones[b].localRotation;
                        mat[b] = rootInv * m_bones[b].localToWorldMatrix;
                    }
                    c.Pos[f] = pos; c.Rot[f] = rot; c.Mat[f] = mat;
                }
                m_manAnim.SetBool("attach_lox", false);
                for (int i = 0; i < 10; i++) m_manAnim.Update(0.1f);
                int idx = Clips.Count;
                Clips.Add(c);
                foreach (var p in m_parts.Values)
                    if (!p.Failed && (p.Ready || p.Queued)) m_queue.Enqueue(new KeyValuePair<Part, int>(p, idx));
                RideClip = idx;
                CrowdPlugin.Log.LogInfo("Impostor: Reit-Haltung aufgenommen");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Impostor: Reit-Haltung: " + e.Message); }
            return RideClip;
        }

        // Angriff/Emote: einmal an der Puppe aufnehmen und fuer alle Teile nachbacken
        public int ActionClip(string name)
        {
            if (!Ready || string.IsNullOrEmpty(name)) return -1;
            if (m_actions.TryGetValue(name, out int idx)) return idx;
            if (Clips.Count >= 40) return -1;
            try
            {
                SetParams(0f);
                for (int i = 0; i < 10; i++) m_manAnim.Update(0.1f);
                m_manAnim.SetTrigger(name);
                m_manAnim.Update(0.02f);
                const int N = 16;
                const float len = 1.1f;
                var c = new Clip { Name = name, Speed = -1f, Length = len, N = N };
                c.Pos = new Vector3[N][]; c.Rot = new Quaternion[N][]; c.Mat = new Matrix4x4[N][];
                Matrix4x4 rootInv = m_man.worldToLocalMatrix;
                for (int f = 0; f < N; f++)
                {
                    m_manAnim.Update(len / N);
                    var pos = new Vector3[m_bones.Length]; var rot = new Quaternion[m_bones.Length]; var mat = new Matrix4x4[m_bones.Length];
                    for (int b = 0; b < m_bones.Length; b++)
                    {
                        pos[b] = m_bones[b].localPosition; rot[b] = m_bones[b].localRotation;
                        mat[b] = rootInv * m_bones[b].localToWorldMatrix;
                    }
                    c.Pos[f] = pos; c.Rot[f] = rot; c.Mat[f] = mat;
                }
                m_manAnim.ResetTrigger(name);
                idx = Clips.Count;
                Clips.Add(c);
                m_actions[name] = idx;
                foreach (var p in m_parts.Values)
                    if (!p.Failed && (p.Ready || p.Queued)) m_queue.Enqueue(new KeyValuePair<Part, int>(p, idx));
                CrowdPlugin.Log.LogInfo("Impostor: neue Bewegung aufgenommen: " + name);
                return idx;
            }
            catch (Exception e)
            {
                CrowdPlugin.Log.LogWarning("Impostor: Bewegung " + name + ": " + e.Message);
                m_actions[name] = -1;
                return -1;
            }
        }

        public bool ClipReady(List<PartInst> parts, int clip)
        {
            if (clip < 0) return false;
            foreach (var pi in parts)
                if (pi.P != null && (pi.P.Done.Count <= clip || !pi.P.Done[clip])) return false;
            return true;
        }

        private int m_debugParts;
        public static bool NoInstancing;

        private bool BeginBake(Part p)
        {
            if (p.ManBones == null)
            {
                if (p.SrcSmr == null || p.SrcBones == null) return false;
                var bones = new Transform[p.SrcBones.Length];
                int direct = 0, dummy = 0, none = 0;
                for (int i = 0; i < bones.Length; i++)
                {
                    bool had = p.SrcBones[i] != null && m_byName.ContainsKey(p.SrcBones[i].name);
                    bones[i] = MapBone(p.SrcBones[i]);
                    if (bones[i] == null) { bones[i] = m_man; none++; }
                    else if (had) direct++; else dummy++;
                }
                if (m_debugParts++ < 8)
                    CrowdPlugin.Log.LogInfo("Impostor: backe " + p.Src.name + " verts=" + p.Src.vertexCount + " subs=" + p.Src.subMeshCount + " Knochen direkt/neu/fehlt " + direct + "/" + dummy + "/" + none
                        + " root=" + (p.SrcRoot != null ? p.SrcRoot.name : "-") + " bindposes=" + p.Src.bindposes.Length);
                p.ManBones = bones;
                p.ManRoot = MapBone(p.SrcRoot) ?? m_man;
                p.SrcSmr = null; p.SrcBones = null; p.SrcRoot = null;
            }
            if (p.Src == null) return false;
            m_bakeSmr.sharedMesh = p.Src;
            m_bakeSmr.bones = p.ManBones;
            m_bakeSmr.rootBone = p.ManRoot;
            return true;
        }



        private static void DumpObj(Mesh mesh, string name)
        {
            string dir = CrowdBench.Arg("-crowd_out", "");
            if (dir == "") return;
            var sb = new System.Text.StringBuilder();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var v in mesh.vertices) sb.Append("v ").Append(v.x.ToString(inv)).Append(' ').Append(v.y.ToString(inv)).Append(' ').Append(v.z.ToString(inv)).Append('\n');
            var tris = mesh.triangles;
            for (int i = 0; i < tris.Length; i += 3) sb.Append("f ").Append(tris[i] + 1).Append(' ').Append(tris[i + 1] + 1).Append(' ').Append(tris[i + 2] + 1).Append('\n');
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "imp_" + name.Replace(' ', '_') + ".obj"), sb.ToString());
        }

        public int BoneIndexFor(Transform t)
        {
            // naechstes Elternteil, das die Puppe kennt
            Transform a = t;
            while (a != null)
            {
                if (m_byName.TryGetValue(a.name, out var mt) && m_index.TryGetValue(mt, out int idx)) return idx;
                a = a.parent;
            }
            return -1;
        }

        // ---------------------------------------------------------------- Teile eines Spielers einsammeln
        private static readonly int s_skinColor = Shader.PropertyToID("_SkinColor");
        private readonly Dictionary<string, Material> m_matCache = new Dictionary<string, Material>();
        private readonly MaterialPropertyBlock m_mpb = new MaterialPropertyBlock();

        // false = (noch) nicht als Impostor darstellbar
        public bool Build(CrowdLod.PState st, List<PartInst> outParts)
        {
            outParts.Clear();
            if (!Ready || st.P == null || st.Anim == null) return false;
            Transform visual = st.Anim.transform;
            bool allReady = true;
            foreach (var r in st.Rends)
            {
                if (r == null || !r.enabled || !ActiveBelow(r.transform, st.P.transform)) continue;
                var rs = r as SkinnedMeshRenderer;
                if (rs != null && (rs.sharedMesh == null || rs.sharedMesh.bindposes.Length == 0 || rs.bones.Length <= 1))
                {
                    // "Haut" ohne echte Knochen (z. B. mancher Bart): starr am naechsten Knochen haengen
                    if (rs.sharedMesh == null) continue;
                    int bone0 = BoneIndexFor(r.transform);
                    if (bone0 < 0) continue;
                    Transform lb = r.transform;
                    string bn0 = m_bones[bone0].name;
                    while (lb != null && lb.name != bn0) lb = lb.parent;
                    if (lb == null) continue;
                    outParts.Add(new PartInst { Rigid = Flat(rs.sharedMesh), Bone = bone0, Offset = lb.worldToLocalMatrix * r.transform.localToWorldMatrix, Mats = MapMats(r), Layer = r.gameObject.layer });
                }
                else if (r is SkinnedMeshRenderer smr)
                {
                    var part = GetPart(smr);
                    if (part == null) continue;
                    if (part.Failed) continue;
                    if (!part.Ready) { allReady = false; continue; }
                    outParts.Add(new PartInst { P = part, Bone = -1, Mats = MapMats(r), Layer = r.gameObject.layer });
                }
                else if (r is MeshRenderer)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    int bone = BoneIndexFor(r.transform);
                    if (bone < 0) continue;
                    // Knochen im echten Spieler finden (gleicher Name) fuer den Versatz
                    Transform liveBone = r.transform;
                    string bn = m_bones[bone].name;
                    while (liveBone != null && liveBone.name != bn) liveBone = liveBone.parent;
                    if (liveBone == null) continue;
                    outParts.Add(new PartInst
                    {
                        Rigid = Flat(mf.sharedMesh),
                        Bone = bone,
                        Offset = liveBone.worldToLocalMatrix * r.transform.localToWorldMatrix,
                        Mats = MapMats(r),
                        Layer = r.gameObject.layer
                    });
                }
            }
            foreach (var pi in outParts)
            {
                pi.L = LookFor(pi);
                var mm = pi.P != null ? pi.P.Src : pi.Rigid;
                pi.SubCount = Mathf.Min(mm != null ? mm.subMeshCount : 0, pi.Mats.Length);
            }
            return allReady && outParts.Count > 0;
        }

        // aktiv, wenn man das (evtl. von uns abgeschaltete) Aussehen-Objekt ignoriert
        private static bool ActiveBelow(Transform t, Transform root)
        {
            for (var a = t; a != null && a != root; a = a.parent)
            {
                if (!a.gameObject.activeSelf && !(a.GetComponent<Animator>() != null && a.parent == root)) return false;
            }
            return true;
        }

        // Spieler-eigene Material-Kopien (Hautfarbe, Ruestungs-Texturen) auf gemeinsame Kopien abbilden,
        // damit gleiche Looks zusammen gezeichnet werden koennen
        private Material[] MapMats(Renderer r)
        {
            var src = r.sharedMaterials;
            var res = new Material[src.Length];
            Color? hue = null;
            if (r.HasPropertyBlock())
            {
                r.GetPropertyBlock(m_mpb);
                var col = m_mpb.GetColor(s_skinColor);
                if (col != default(Color)) hue = col;
            }
            for (int i = 0; i < src.Length; i++)
            {
                var m = src[i];
                if (m == null) continue;
                string key = Sig(m, hue);
                if (!m_matCache.TryGetValue(key, out var copy))
                {
                    copy = new Material(m) { name = m.name + "_imp" };
                    if (hue.HasValue && copy.HasProperty(s_skinColor)) copy.SetColor(s_skinColor, hue.Value);
                    copy.enableInstancing = true;
                    m_matCache[key] = copy;
                    if (m_matCache.Count <= 12) CrowdPlugin.Log.LogInfo("Impostor: Material " + m.name + " shader=" + (m.shader != null ? m.shader.name : "-") + " instancing=" + copy.enableInstancing);
                }
                res[i] = copy;
            }
            return res;
        }

        private static string Sig(Material m, Color? hue)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(m.shader != null ? m.shader.GetInstanceID() : 0).Append('|').Append(m.name.Replace(" (Instance)", ""));
            foreach (var tn in new[] { "_MainTex", "_ChestTex", "_LegsTex" })
                if (m.HasProperty(tn)) { var t = m.GetTexture(tn); sb.Append('|').Append(t != null ? t.GetInstanceID() : 0); }
            // Koerper: Hautton nur grob (hell/mittel/dunkel) - auf Impostor-Entfernung sieht man davon fast nichts,
            // aber jede Abstufung war ein eigenes Material und damit ein eigener Zeichenaufruf (97 Koerper-Materialien)
            bool body = m.name.StartsWith("PlayerMaterial");
            if (m.HasProperty(s_skinColor)) sb.Append('|').Append(body && CoarseSkin ? L3(m.GetColor(s_skinColor)) : Q(m.GetColor(s_skinColor)));
            if (hue.HasValue) sb.Append("|h").Append(body && CoarseSkin ? L3(hue.Value) : Q(hue.Value));
            return sb.ToString();
        }

        public static bool CoarseSkin = true;      // -crowd_impskin 0 = alte feine Abstufung
        private static string L3(Color c) => "L" + Mathf.Clamp((int)((0.299f * c.r + 0.587f * c.g + 0.114f * c.b) * 3f), 0, 2);
        private static string Q(Color c) => ((int)(c.r * 5)) + "," + ((int)(c.g * 5)) + "," + ((int)(c.b * 5));

        // ---------------------------------------------------------------- Zeichnen
        public class Batch { public Mesh Mesh; public int Sub; public Material Mat; public int Layer; public bool Bright, Skinned; public readonly List<Matrix4x4> M = new List<Matrix4x4>(); }
        // Starrteile, deren Normalen wir nicht kippen koennen (Mesh nicht lesbar): etwas Eigenleuchten, sonst schwarze Scheiben
        public static readonly HashSet<Mesh> Unflat = new HashSet<Mesh>();
        private MaterialPropertyBlock m_brightMpb;
        private MaterialPropertyBlock BrightMpb
        {
            get
            {
                if (m_brightMpb == null) { m_brightMpb = new MaterialPropertyBlock(); m_brightMpb.SetColor("_EmissionColor", new Color(0.22f, 0.19f, 0.15f)); }
                return m_brightMpb;
            }
        }
        private readonly Dictionary<long, Batch> m_batches = new Dictionary<long, Batch>();
        private readonly List<Batch> m_active = new List<Batch>();
        public static float QuantNear = 35f, QuantFar = 1e9f;    // -crowd_impq "35 80", 0 = aus
        public static float SyncDist = 50f;                       // -crowd_impsync 50, 0 = aus
        private float m_syncTime;
        private readonly Plane[] m_planes = new Plane[6];
        private readonly HashSet<int> m_noInstancing = new HashSet<int>();

        public float Phase(CrowdLod.PState st, float dt, out int clip, out int frame)
        {
            int rc = RideClip;
            if (rc >= 0 && st.Crowd != null && st.Crowd.Mounted && ClipReady(st.Imp, rc))
            {
                var r = Clips[rc];
                st.ImpPhase = (st.ImpPhase + dt / r.Length) % 1f;
                clip = rc;
                frame = Mathf.Clamp((int)(st.ImpPhase * r.N), 0, r.N - 1);
                return 0f;
            }
            if (st.ActionClip >= Loco && st.ActionClip < Clips.Count && ClipReady(st.Imp, st.ActionClip))
            {
                var ac = Clips[st.ActionClip];
                if (st.ActionT < ac.Length)
                {
                    clip = st.ActionClip;
                    frame = Mathf.Clamp((int)(st.ActionT / ac.Length * ac.N), 0, ac.N - 1);
                    return 0f;
                }
                st.ActionClip = -1;
            }
            float sp = st.ImpSpeed;
            clip = 0;
            float best = float.MaxValue;
            for (int i = 0; i < Loco; i++)
            {
                float d = Mathf.Abs(Clips[i].Speed - sp);
                if (d < best) { best = d; clip = i; }
            }
            var c = Clips[clip];
            st.ImpPhase = (st.ImpPhase + dt / c.Length) % 1f;
            frame = Mathf.Clamp((int)(st.ImpPhase * c.N), 0, c.N - 1);
            return sp;
        }
        private static readonly int s_fwd = Animator.StringToHash("forward_speed");

        // ---------- Parallel: pro Spieler rechnen (Worker-Threads), dann auf dem Hauptthread einsammeln ----------
        private float m_frameDt;

        public void BeginFrame(Camera cam)
        {
            GeometryUtility.CalculateFrustumPlanes(cam, m_planes);
            m_frameDt = Time.deltaTime;
            m_syncTime = Time.time;
            foreach (var b in m_active) b.M.Clear();
            m_active.Clear();
            DrawnPlayers = 0; DrawCalls = 0; Instances = 0;
        }

        private bool InFrustum(Vector3 c, float r)
        {
            for (int i = 0; i < 6; i++)
                if (m_planes[i].GetDistanceToPoint(c) < -r) return false;
            return true;
        }

        private readonly object m_lock = new object();

        // laeuft auf Worker-Threads: nur verwaltete Daten, keine Unity-Aufrufe
        public void Compute(CrowdLod.PState st)
        {
            st.ImpVisible = false;
            st.MatBuf.Clear();
            st.BatchBuf.Clear();
            if (st.Imp.Count == 0) return;
            Phase(st, m_frameDt, out int clip, out int frame);
            // Ferne Figuren mit weniger Animations-Bildern zeichnen: dann teilen sich viel mehr Figuren dasselbe Bild
            // und werden in EINEM Zeichenaufruf gezeichnet (vorher ~2 Figurteile pro Aufruf, ueber 4000 Aufrufe pro Frame)
            if (SyncDist > 0f && st.Dist > SyncDist && clip < Loco && Clips[clip].N >= 4)
            {
                // Weit weg: Lauf-Bewegungen im Gleichtakt (2 Gruppen, halber Schritt versetzt). Dann zeigen alle fernen
                // Figuren mit gleichem Aussehen dasselbe Bild -> ein Zeichenaufruf statt einer pro Figur.
                var cc = Clips[clip];
                int g = (int)(st.Id.ID & 1u);
                frame = ((int)(m_syncTime / cc.Length * cc.N) + g * (cc.N / 2)) % cc.N;
            }
            else if (QuantNear > 0f && st.Dist > QuantNear && Clips[clip].N >= 8)
            {
                int q = st.Dist > QuantFar ? 4 : 2;
                frame = frame / q * q;
            }
            Vector3 pos = st.ImpRoot.GetColumn(3);
            if (!InFrustum(pos + Vector3.up, 1.6f)) return;
            st.ImpVisible = true;
            Matrix4x4 root = st.ImpRoot;
            var boneMats = Clips[clip].Mat[frame];
            foreach (var pi in st.Imp)
            {
                Mesh mesh;
                Matrix4x4 m;
                int c = 0, f = 0;
                if (pi.P != null)
                {
                    if (pi.P.Frames.Count <= clip || pi.P.Frames[clip] == null) continue;
                    mesh = pi.P.Frames[clip][frame]; m = root; c = clip; f = frame;
                }
                else { mesh = pi.Rigid; m = root * boneMats[pi.Bone] * pi.Offset; }
                if ((object)mesh == null) continue;
                int subs = pi.SubCount;
                if (subs <= 0) continue;
                var look = pi.L;
                Batch[] arr;
                lock (look)
                {
                    while (look.ByClip.Count <= c) look.ByClip.Add(null);
                    arr = look.ByClip[c];
                    if (arr == null) { arr = new Batch[Frames * subs]; look.ByClip[c] = arr; }
                }
                for (int sIdx = 0; sIdx < subs; sIdx++)
                {
                    int bi = f * subs + sIdx;
                    if (bi >= arr.Length) break;
                    var b = arr[bi];
                    if (b == null)
                    {
                        lock (look)
                        {
                            b = arr[bi];
                            if (b == null) { b = new Batch { Mesh = mesh, Sub = sIdx, Mat = pi.Mats[sIdx], Layer = pi.Layer, Bright = Unflat.Contains(mesh), Skinned = pi.P != null }; arr[bi] = b; }
                        }
                    }
                    if ((object)b.Mat == null) continue;
                    st.MatBuf.Add(m);
                    st.BatchBuf.Add(b);
                }
            }
        }

        // Hauptthread: einsammeln und zeichnen
        public void Submit(List<CrowdLod.PState> list)
        {
            SwDraw.Start();
            foreach (var st in list)
            {
                if (!st.ImpVisible) continue;
                DrawnPlayers++;
                var mb = st.MatBuf; var bb = st.BatchBuf;
                for (int k = 0; k < bb.Count; k++)
                {
                    var b = bb[k];
                    if (b.M.Count == 0) m_active.Add(b);
                    b.M.Add(mb[k]);
                }
                Instances += bb.Count;
            }
            DrawBatches();
            SwDraw.Stop();
        }

        private void DrawBatches()
        {
            StatSkinCalls = StatRigidCalls = StatSkinInst = StatRigidInst = 0;
            foreach (var b in m_active)
            {
                if (b.Skinned) { StatSkinCalls++; StatSkinInst += b.M.Count; } else { StatRigidCalls++; StatRigidInst += b.M.Count; }
                bool inst = !NoInstancing && !m_noInstancing.Contains(b.Mat.GetInstanceID()) && b.Mat.enableInstancing;
                if (inst)
                {
                    try
                    {
                        for (int off = 0; off < b.M.Count; off += 1023)
                        {
                            int n = Mathf.Min(1023, b.M.Count - off);
                            if (off == 0 && n == b.M.Count)
                                Graphics.DrawMeshInstanced(b.Mesh, b.Sub, b.Mat, b.M, b.Bright ? BrightMpb : null, ShadowCastingMode.Off, true, b.Layer);
                            else
                                Graphics.DrawMeshInstanced(b.Mesh, b.Sub, b.Mat, b.M.GetRange(off, n), b.Bright ? BrightMpb : null, ShadowCastingMode.Off, true, b.Layer);
                            DrawCalls++;
                        }
                        continue;
                    }
                    catch (Exception e)
                    {
                        m_noInstancing.Add(b.Mat.GetInstanceID());
                        if (m_loggedErr.Add(b.Mat.name)) CrowdPlugin.Log.LogWarning("Impostor: kein Instancing fuer " + b.Mat.name + ": " + e.Message);
                    }
                }
                foreach (var m in b.M)
                {
                    Graphics.DrawMesh(b.Mesh, m, b.Mat, b.Layer, null, b.Sub, null, false, true);
                    DrawCalls++;
                }
            }
        }

        public void Draw(List<CrowdLod.PState> list, Camera cam)
        {
            if (!Ready || cam == null) return;
            SwDraw.Start();
            DrawnPlayers = 0; DrawCalls = 0; Instances = 0;
            GeometryUtility.CalculateFrustumPlanes(cam, m_planes);
            float dt = Time.deltaTime;
            foreach (var b in m_active) b.M.Clear();
            m_active.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (!st.ImpOn || st.Imp.Count == 0 || st.P == null) continue;
                Phase(st, dt, out int clip, out int frame);
                Vector3 pos = st.ImpRoot.GetColumn(3);
                if (!GeometryUtility.TestPlanesAABB(m_planes, new Bounds(pos + Vector3.up, new Vector3(2.5f, 2.5f, 2.5f)))) continue;
                DrawnPlayers++;
                Matrix4x4 root = st.ImpRoot;
                var boneMats = Clips[clip].Mat[frame];
                foreach (var pi in st.Imp)
                {
                    Mesh mesh;
                    Matrix4x4 m;
                    int c = 0, f = 0;
                    if (pi.P != null)
                    {
                        if (pi.P.Frames.Count <= clip || pi.P.Frames[clip] == null) continue;
                        mesh = pi.P.Frames[clip][frame]; m = root; c = clip; f = frame;
                    }
                    else { mesh = pi.Rigid; m = root * boneMats[pi.Bone] * pi.Offset; }
                    if (mesh == null) continue;
                    var look = pi.L;
                    while (look.ByClip.Count <= c) look.ByClip.Add(null);
                    var arr = look.ByClip[c];
                    int subs = pi.Mats.Length;
                    if (arr == null) { arr = new Batch[Frames * Mathf.Max(1, subs)]; look.ByClip[c] = arr; }
                    for (int sIdx = 0; sIdx < subs; sIdx++)
                    {
                        int bi = f * subs + sIdx;
                        if (bi >= arr.Length) break;
                        var b = arr[bi];
                        if (b == null)
                        {
                            var mat = pi.Mats[sIdx];
                            if (mat == null || sIdx >= mesh.subMeshCount) continue;
                            b = new Batch { Mesh = mesh, Sub = sIdx, Mat = mat, Layer = pi.Layer, Bright = Unflat.Contains(mesh) };
                            arr[bi] = b;
                        }
                        if (b.M.Count == 0) m_active.Add(b);
                        b.M.Add(m);
                        Instances++;
                    }
                }
            }
            foreach (var b in m_active)
            {
                bool inst = !NoInstancing && !m_noInstancing.Contains(b.Mat.GetInstanceID()) && b.Mat.enableInstancing;
                if (inst)
                {
                    try
                    {
                        for (int off = 0; off < b.M.Count; off += 1023)
                        {
                            int n = Mathf.Min(1023, b.M.Count - off);
                            if (off == 0 && n == b.M.Count)
                                Graphics.DrawMeshInstanced(b.Mesh, b.Sub, b.Mat, b.M, b.Bright ? BrightMpb : null, ShadowCastingMode.Off, true, b.Layer);
                            else
                                Graphics.DrawMeshInstanced(b.Mesh, b.Sub, b.Mat, b.M.GetRange(off, n), b.Bright ? BrightMpb : null, ShadowCastingMode.Off, true, b.Layer);
                            DrawCalls++;
                        }
                        continue;
                    }
                    catch (Exception e)
                    {
                        m_noInstancing.Add(b.Mat.GetInstanceID());
                        if (m_loggedErr.Add(b.Mat.name)) CrowdPlugin.Log.LogWarning("Impostor: kein Instancing fuer " + b.Mat.name + " (" + b.Mat.shader.name + "): " + e.Message);
                    }
                }
                foreach (var m in b.M)
                {
                    Graphics.DrawMesh(b.Mesh, m, b.Mat, b.Layer, null, b.Sub, null, false, true);
                    DrawCalls++;
                }
            }
            SwDraw.Stop();
        }
    }
}
