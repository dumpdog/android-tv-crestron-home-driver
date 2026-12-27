using System.Collections.Generic;
using AndroidTvRemote.Pairing;

namespace AndroidTvPairingUtility
{
    // UI-independent decisions, kept separate from the Crestron types.
    internal static class PairingLogic
    {
        // Android TV pairing codes are 6 hex characters.
        internal static bool TryNormalizeCode(string input, out string code)
        {
            code = null;
            if (input == null) return false;
            string trimmed = input.Trim().ToUpperInvariant();
            if (trimmed.Length != 6) return false;
            foreach (char c in trimmed)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            code = trimmed;
            return true;
        }

        internal static string StateText(Dictionary<string, string> box)
        {
            switch (PairingPacket.Value(box, "state"))
            {
                case "paired": return "Paired";
                case "waiting_for_code": return "Waiting for code";
                case "starting_pairing": return "Starting pairing...";
                case "submitting_code": return "Checking code...";
                case "error": return "Error - show a new code";
                default: return PairingPacket.Value(box, "paired") == "1" ? "Paired" : "Not paired";
            }
        }

        // State plus, for drivers that publish one, the ADB status ("off" is not shown).
        internal static string DetailText(Dictionary<string, string> box)
        {
            string adb = PairingPacket.Value(box, "adb");
            return (adb == "" || adb == "off") ? StateText(box) : StateText(box) + " | ADB: " + adb;
        }

        internal static string Label(Dictionary<string, string> box)
        {
            return Name(box) + " -- " + StateText(box);
        }

        // "KITCHEN (192.168.1.10)" when the box has a Box ID, otherwise just the IP.
        internal static string Name(Dictionary<string, string> box)
        {
            string ip = PairingPacket.Value(box, "ip");
            string id = PairingPacket.Value(box, "id");
            return (id == "" || id == ip) ? ip : id + " (" + ip + ")";
        }

        internal static bool CanSubmit(Dictionary<string, string> box, bool fresh)
        {
            return fresh && box != null
                && PairingPacket.Value(box, "state") == "waiting_for_code"
                && PairingPacket.Value(box, "attempt") != "";
        }

        internal static bool CanStart(Dictionary<string, string> box, bool fresh)
        {
            if (!fresh || box == null) return false;
            string state = PairingPacket.Value(box, "state");
            // A new code can be requested while one is already showing (missed it,
            // or it timed out on the TV); only block while a start/submit is running.
            return state != "starting_pairing" && state != "submitting_code";
        }
    }
}
