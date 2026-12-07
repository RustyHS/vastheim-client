using System;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Nur fuer den Test der Server-Option -lt_sleeppct: -crowd_sleeptest bed|chair|awake
    //   bed   = legt sich nachts ins Bett (ohne echtes Bett: Figur haengt an einem leeren Punkt, inBed=true wie Vanilla)
    //   chair = sitzt (angehaengt, aber nicht im Bett) -> darf beim Schlafen der anderen NICHT runtergeholt werden
    //   awake = steht nur rum
    // Schreibt alle 5 s und bei jeder Aenderung eine Zeile "Schlaftest: ..." ins Log.
    public class CrowdSleepTest : MonoBehaviour
    {
        public static string Mode = "";
        public static int SleepTrue, SleepFalse, GoodMorning, ProgressMsgs;
        public static string LastProgress = "";

        private GameObject m_point;
        private float m_readySince = -1f, m_nextLog, m_nextTry, m_wokeAt = -1f;
        private int m_lastDay = -1, m_seenWake;
        private bool m_lastSleeping, m_lastAttached, m_lastSkip;

        public static void Init(Harmony h)
        {
            Mode = CrowdBench.Arg("-crowd_sleeptest", "");
            if (Mode == "") return;
            h.PatchAll(typeof(SleepTestPatches));
            var go = new GameObject("RustySleepTest");
            DontDestroyOnLoad(go);
            go.AddComponent<CrowdSleepTest>();
            CrowdPlugin.Log.LogInfo("Schlaftest: Modus " + Mode);
        }

        private static void L(string s) => CrowdPlugin.Log.LogInfo("Schlaftest: " + s);

        private void Update()
        {
            try { Tick(); } catch (Exception e) { L("Fehler " + e.Message); }
        }

        private void Tick()
        {
            var p = Player.m_localPlayer; var env = EnvMan.instance;
            if (p == null || env == null || ZNet.instance == null) { m_readySince = -1f; return; }
            if (p.InIntro()) return;
            if (m_readySince < 0f) { m_readySince = Time.time; L("Figur da"); }
            if (Time.time - m_readySince < 10f) return;

            bool sleeping = p.IsSleeping(), attached = p.IsAttached(), skip = env.IsTimeSkipping();
            int day = env.GetDay();
            if (sleeping != m_lastSleeping || attached != m_lastAttached || day != m_lastDay || Time.time >= m_nextLog)
            {
                m_nextLog = Time.time + 5f;
                L("Tag " + day + " Anteil " + env.GetDayFraction().ToString("0.000") + " schlaeft " + sleeping + " angehaengt " + attached
                  + " imBett " + p.InBed() + " Zwischensequenz " + p.InCutscene() + " Nacht " + (EnvMan.IsNight() || EnvMan.IsAfternoon())
                  + " | SetSleeping an " + SleepTrue + " aus " + SleepFalse + " Morgen " + GoodMorning + " Fortschritt " + ProgressMsgs + " '" + LastProgress + "'");
                m_lastSleeping = sleeping; m_lastAttached = attached; m_lastDay = day; m_lastSkip = skip;
            }
            if (!sleeping && SleepFalse != m_seenWake) { m_seenWake = SleepFalse; m_wokeAt = Time.time; }

            if (Time.time < m_nextTry || sleeping) return;
            m_nextTry = Time.time + 2f;
            if (Mode == "bed")
            {
                // nach dem Aufwachen 5 s liegen bleiben (wie Vanilla: man steht selbst auf), dann aufstehen;
                // in der naechsten Nacht wieder hinlegen
                bool justWoke = m_wokeAt >= 0f && Time.time - m_wokeAt < 8f;
                if (attached && m_wokeAt >= 0f && Time.time - m_wokeAt > 5f && !EnvMan.CanSleep()) { p.AttachStop(); m_wokeAt = -1f; L("aufgestanden"); }
                else if (!attached && !justWoke && EnvMan.CanSleep()) { Attach(p, true); L("ins Bett gelegt"); }
            }
            else if (Mode == "chair")
            {
                if (!attached) { Attach(p, false); L("hingesetzt"); }
            }
        }

        private void Attach(Player p, bool bed)
        {
            if (m_point == null) m_point = new GameObject("RustySleepPoint");
            m_point.transform.position = ((Component)p).transform.position;
            m_point.transform.rotation = ((Component)p).transform.rotation;
            p.AttachStart(m_point.transform, null, true, bed, false, bed ? "attach_bed" : "attach_chair", new Vector3(0f, 0.5f, 0f));
        }
    }

    internal static class SleepTestPatches
    {
        [HarmonyPatch(typeof(Player), nameof(Player.SetSleeping)), HarmonyPrefix]
        private static void SetSleeping(Player __instance, bool sleep)
        {
            if (__instance != Player.m_localPlayer) return;
            if (sleep) CrowdSleepTest.SleepTrue++; else CrowdSleepTest.SleepFalse++;
            CrowdPlugin.Log.LogInfo("Schlaftest: SetSleeping(" + sleep + ") war " + __instance.IsSleeping());
        }

        [HarmonyPatch(typeof(MessageHud), nameof(MessageHud.ShowMessage)), HarmonyPrefix]
        private static void Msg(MessageHud.MessageType type, string text)
        {
            if (text == null) return;
            if (text.Contains("vikings in bed")) { CrowdSleepTest.ProgressMsgs++; CrowdSleepTest.LastProgress = text; }
            else if (text.IndexOf("morning", StringComparison.OrdinalIgnoreCase) >= 0) CrowdSleepTest.GoodMorning++;
            else return;
            CrowdPlugin.Log.LogInfo("Schlaftest: Meldung " + type + " '" + text + "'");
        }
    }
}
