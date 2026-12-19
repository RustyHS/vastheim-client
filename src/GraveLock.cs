using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // 12.12. (Rusty): Ausruestung bleibt im Grab, der Tote muss sie selbst holen. Fremde duerfen nur Materialien,
    // Trophaeen und Fische nehmen. Hier sperrt das Inventar-Fenster die Ausruestung fremder Graeber (Anklicken, Shift-Klick,
    // Tauschen, Rechtsklick, "Alles nehmen"). Der Server prueft zusaetzlich (veraenderte Clients).
    [HarmonyPatch]
    internal static class GraveLock
    {
        private static readonly AccessTools.FieldRef<InventoryGui, Container> f_cur = AccessTools.FieldRefAccess<InventoryGui, Container>("m_currentContainer");
        private static readonly AccessTools.FieldRef<InventoryGui, GameObject> f_dragGo = AccessTools.FieldRefAccess<InventoryGui, GameObject>("m_dragGo");
        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> f_dragItem = AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData>("m_dragItem");
        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> f_dragInv = AccessTools.FieldRefAccess<InventoryGui, Inventory>("m_dragInventory");
        public static int Blocked;
        private static float s_nextMsg;

        public static bool Gear(ItemDrop.ItemData it)
        {
            if (it == null || it.m_shared == null) return false;
            if (it.m_shared.m_questItem) return true;
            var t = it.m_shared.m_itemType;
            return t != ItemDrop.ItemData.ItemType.Material && t != ItemDrop.ItemData.ItemType.Trophy && t != ItemDrop.ItemData.ItemType.Fish;
        }

        // Grab eines anderen Spielers? ownerName fuer die Meldung
        public static bool Foreign(Container c, out string ownerName)
        {
            ownerName = "";
            if (!EventCfg.GraveLock || c == null) return false;
            var ts = c.GetComponent<TombStone>(); if (ts == null) return false;
            var nv = c.GetComponent<ZNetView>(); if (nv == null || !nv.IsValid()) return false;
            long owner = nv.GetZDO().GetLong(ZDOVars.s_owner, 0L);
            if (owner == 0L || Game.instance == null || owner == Game.instance.GetPlayerProfile().GetPlayerID()) return false;
            ownerName = ts.GetOwnerName();
            return true;
        }

        private static void Deny(string owner)
        {
            Blocked++;
            if (Time.time < s_nextMsg) return; s_nextMsg = Time.time + 1.5f;
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "Only " + (string.IsNullOrEmpty(owner) ? "its owner" : owner) + " can take gear from this grave");
        }

        [HarmonyPatch(typeof(InventoryGui), "OnSelectedItem"), HarmonyPrefix]
        static bool Select(InventoryGui __instance, InventoryGrid grid, ItemDrop.ItemData item, Vector2i pos)
        {
            try
            {
                var c = f_cur(__instance); if (grid == null || !Foreign(c, out string owner)) return true;
                var ginv = grid.GetInventory(); var cinv = c.GetInventory();
                // Ausruestung im Grab anklicken, verschieben oder mit etwas anderem tauschen
                if (ginv == cinv && Gear(item)) { Deny(owner); return false; }
                // etwas Gezogenes aus dem Grab (sollte nicht vorkommen) - sicherheitshalber
                if (f_dragGo(__instance) != null && f_dragInv(__instance) == cinv && Gear(f_dragItem(__instance)) && ginv != cinv) { Deny(owner); return false; }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Grab-Sperre: " + e.Message); }
            return true;
        }

        [HarmonyPatch(typeof(InventoryGui), "OnRightClickItem"), HarmonyPrefix]
        static bool RightClick(InventoryGui __instance, InventoryGrid grid, ItemDrop.ItemData item)
        {
            try
            {
                var c = f_cur(__instance);
                if (grid != null && Foreign(c, out string owner) && grid.GetInventory() == c.GetInventory() && Gear(item)) { Deny(owner); return false; }
            }
            catch { }
            return true;
        }

        [HarmonyPatch(typeof(InventoryGui), "OnTakeAll"), HarmonyPrefix]
        static bool TakeAll(InventoryGui __instance)
        {
            try
            {
                var c = f_cur(__instance); var me = Player.m_localPlayer;
                if (me == null || !Foreign(c, out string owner)) return true;
                if (me.IsTeleporting()) return false;
                var cinv = c.GetInventory(); bool left = false;
                foreach (var it in new List<ItemDrop.ItemData>(cinv.GetAllItems()))
                {
                    if (Gear(it)) { left = true; continue; }
                    me.GetInventory().MoveItemToThis(cinv, it);
                }
                if (left) Deny(owner);
                return false;
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Grab-Sperre (alles nehmen): " + e.Message); }
            return true;
        }

        [HarmonyPatch(typeof(TombStone), "GetHoverText"), HarmonyPostfix]
        static void Hover(TombStone __instance, ref string __result)
        {
            try
            {
                var c = __instance.GetComponent<Container>();
                if (!string.IsNullOrEmpty(__result) && Foreign(c, out string owner))
                    __result += "\n<color=#b8b8b8><size=85%>Gear stays for " + owner + ", only materials can be taken</size></color>";
            }
            catch { }
        }
    }
}
