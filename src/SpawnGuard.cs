using System;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Spawn-Schutz und Schutzzone (Werte kommen vom Server, Standard aus):
    //  - nach jedem (Re-)Spawn N Sekunden unverwundbar (zaehlt erst nach der Walkuere), endet sofort beim ersten eigenen Angriff
    //  - in der Zone um die Opfersteine: kein Schaden von anderen Spielern (und keiner von Spielern, die in der Zone stehen, nach draussen),
    //    kein Bauen/Abreissen/Graben/Truhen (Admins duerfen)
    // Umgesetzt beim Getroffenen (Valheim rechnet Schaden beim Besitzer der Figur aus) - jeder hat die Mod, also greift es ueberall.
    public class SpawnGuard : MonoBehaviour
    {
        public static float ProtectedUntil = -1f;
        public static bool InZone;
        public static int Blocked, BuildBlocked;
        private static Player s_last;
        private static bool s_wasZone;
        private static float s_nextZoneMsg, s_nextPvp;
        private static bool s_pvpTold;

        public static bool IsProtected => Time.time < ProtectedUntil;

        public static bool InSafeZone(Vector3 p, float extra = 0f)
        {
            if (EventCfg.SafeRadius <= 0f) return false;
            float dx = p.x - EventCfg.SafeCenter.x, dz = p.z - EventCfg.SafeCenter.z;
            float r = EventCfg.SafeRadius + extra;
            return dx * dx + dz * dz < r * r && p.y < 3000f;      // Dungeons liegen weit oben und gehoeren nicht dazu
        }

        public static void End(string why)
        {
            if (!IsProtected) return;
            ProtectedUntil = -1f;
            EventNet.Say("spawn protection ended (" + why + ")");
        }

        private void Update()
        {
            var p = Player.m_localPlayer;
            if (p == null) { s_last = null; return; }
            if (p != s_last)
            {
                s_last = p;
                if (EventCfg.SpawnProtect > 0f)
                {
                    ProtectedUntil = Time.time + EventCfg.SpawnProtect + 1f;
                    CrowdPlugin.Log.LogInfo("Spawn-Schutz: " + EventCfg.SpawnProtect.ToString("0") + " s");
                }
            }
            // PvP-Zwang (Server-Einstellung): PvP ist fuer alle an. Regelmaessig nachziehen, falls es jemand anders umstellt.
            if (EventCfg.PvpForce && Time.time > s_nextPvp && !p.InIntro() && !p.IsDead())
            {
                s_nextPvp = Time.time + 1f;
                try
                {
                    if (!p.IsPVPEnabled())
                    {
                        p.SetPVP(true);
                        if (!s_pvpTold) { s_pvpTold = true; EventNet.Say("pvp is on for everyone on this server, you can't turn it off (safe zones still protect you)"); }
                    }
                }
                catch { }
            }
            // Walkuere-Flug zaehlt nicht mit
            if (IsProtected && p.InIntro()) ProtectedUntil = Mathf.Max(ProtectedUntil, Time.time + EventCfg.SpawnProtect);
            InZone = InSafeZone(((Component)p).transform.position);
            if (InZone != s_wasZone && Time.time > s_nextZoneMsg && !p.InIntro())
            {
                s_nextZoneMsg = Time.time + 8f;
                try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.TopLeft, InZone ? "you entered the spawn zone - no pvp, no building" : "you left the spawn zone"); } catch { }
            }
            s_wasZone = InZone;
        }

        private GUIStyle m_style;
        private void OnGUI()
        {
            if (CrowdDirector.Clean || Player.m_localPlayer == null) return;
            bool prot = IsProtected && !Player.m_localPlayer.InIntro();
            if (!prot && !InZone) return;
            if (m_style == null) { m_style = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter }; }
            string t = prot ? "spawn protection " + Mathf.CeilToInt(ProtectedUntil - Time.time) + " s" : "";
            if (InZone) t += (t.Length > 0 ? "  |  " : "") + "spawn zone";
            m_style.normal.textColor = new Color(0.6f, 0.9f, 1f);
            GUI.Label(new Rect(0, Screen.height - 210, Screen.width, 24), t, m_style);
        }
    }

    public static class SpawnGuardPatches
    {
        // PvP-Zwang: der Schalter im Inventar ist gesperrt
        [HarmonyPatch(typeof(Player), "CanSwitchPVP"), HarmonyPostfix]
        private static void NoPvpSwitch(Player __instance, ref bool __result)
        {
            if (EventCfg.PvpForce && (object)__instance == Player.m_localPlayer) __result = false;
        }

        // Schaden an der eigenen Figur
        [HarmonyPatch(typeof(Character), "RPC_Damage"), HarmonyPrefix]
        private static bool Damage(Character __instance, HitData hit)
        {
            try
            {
                if (__instance == null || (object)__instance != Player.m_localPlayer || hit == null) return true;
                if (SpawnGuard.IsProtected) { SpawnGuard.Blocked++; return false; }
                // Kein PvP in der Schutzzone - in beide Richtungen: wer drin steht, bekommt keinen Schaden von Spielern, und wer drin
                // steht, kann auch niemanden draussen verletzen (sonst schiesst man aus der Zone heraus und ist selbst unangreifbar).
                if (EventCfg.SafeRadius > 0f)
                {
                    var att = hit.GetAttacker();
                    if (att != null && att.IsPlayer() && att != __instance && (SpawnGuard.InZone || SpawnGuard.InSafeZone(((Component)att).transform.position))) { SpawnGuard.Blocked++; return false; }
                }
            }
            catch { }
            return true;
        }

        // Wer selbst angreift, verliert den Schutz
        [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack)), HarmonyPostfix]
        private static void Attack(Humanoid __instance, bool __result)
        {
            if (__result && (object)__instance == Player.m_localPlayer && SpawnGuard.IsProtected) SpawnGuard.End("you attacked");
        }

        // Kraefte an den Opfersteinen (ItemStand mit Guardian Power) fragen in Vanilla auch CheckAccess ab -
        // die muessen in der Schutzzone weiter gehen (Test 9.12.: "getting the forsaken power doesnt work")
        private static int s_powerFrame = -1;
        [HarmonyPatch(typeof(ItemStand), nameof(ItemStand.Interact)), HarmonyPrefix]
        private static void PowerInteract(ItemStand __instance) { if (__instance != null && __instance.m_guardianPower != null) s_powerFrame = Time.frameCount; }
        [HarmonyPatch(typeof(ItemStand), nameof(ItemStand.GetHoverText)), HarmonyPrefix]
        private static void PowerHover(ItemStand __instance) { if (__instance != null && __instance.m_guardianPower != null) s_powerFrame = Time.frameCount; }

        // Bauen, Abreissen, Graben, Truhen, Tueren: in der Schutzzone wie in einem fremden Schutzgebiet
        private static float s_nextMsg;
        [HarmonyPatch(typeof(PrivateArea), nameof(PrivateArea.CheckAccess)), HarmonyPostfix]
        private static void Access(Vector3 point, float radius, bool flash, ref bool __result)
        {
            if (!__result || EventCfg.SafeRadius <= 0f || EventCfg.Admin) return;
            if (s_powerFrame == Time.frameCount) return;
            if (!SpawnGuard.InSafeZone(point, radius)) return;
            __result = false;
            SpawnGuard.BuildBlocked++;
            if (flash && Time.time > s_nextMsg)
            {
                s_nextMsg = Time.time + 2f;
                try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, "not in the spawn zone"); } catch { }
            }
        }
    }
}
