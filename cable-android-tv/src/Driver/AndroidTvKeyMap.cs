using System;
using System.Collections.Generic;
using AndroidTvRemote.Protocol;

namespace AndroidTvRadDriver
{
    // Token (the part after "KEY:" in the manifest's StandardCommands strings)
    // -> Android TV Remote Protocol keycode. Menu is mapped to Back in the
    // manifest itself (KEY:BACK), Info/Guide/Channel/Dvr use their own real
    // Android keycodes, OnDemand has no universal keycode so it sends the
    // letter-E key a TELUS box binds to its On Demand button.
    internal static class AndroidTvKeyMap
    {
        private static readonly Dictionary<string, RemoteKeyCode> Map =
            new Dictionary<string, RemoteKeyCode>(StringComparer.OrdinalIgnoreCase)
        {
            { "UP", RemoteKeyCode.DpadUp },
            { "DOWN", RemoteKeyCode.DpadDown },
            { "LEFT", RemoteKeyCode.DpadLeft },
            { "RIGHT", RemoteKeyCode.DpadRight },
            { "OK", RemoteKeyCode.DpadCenter },
            { "ENTER", RemoteKeyCode.Enter },
            { "HOME", RemoteKeyCode.Home },
            { "BACK", RemoteKeyCode.Back },
            // Android TV has no distinct "exit app" key; Back is what real remotes use.
            { "EXIT", RemoteKeyCode.Back },
            // Default Menu -> Back (same as v0.2.7), individually remappable via Android TV Hub.
            { "MENU", RemoteKeyCode.Back },
            { "INFO", RemoteKeyCode.Info },
            { "GUIDE", RemoteKeyCode.Guide },
            // Measured on the TELUSTV-24S box: the remote service replays keys through
            // a virtual keyboard whose layout has no channel up/down (they are dropped),
            // but Media Next / Previous change channel instantly.
            { "CH_UP", RemoteKeyCode.MediaNext },
            { "CH_DOWN", RemoteKeyCode.MediaPrevious },
            // No Last/Prev: the TELUS remote's Prev (KEY_LAST) only pops up a list of recent
            // channels, and the box's remote service rejects keycode 229 anyway.
            { "DVR", RemoteKeyCode.Dvr },
            { "FAVORITE", RemoteKeyCode.Bookmark },
            { "ON_DEMAND", RemoteKeyCode.KeyE },
            { "REPLAY", RemoteKeyCode.MediaRewind },
            { "PLAY", RemoteKeyCode.MediaPlay },
            { "PAUSE", RemoteKeyCode.MediaPause },
            { "PLAY_PAUSE", RemoteKeyCode.MediaPlayPause },
            { "STOP", RemoteKeyCode.MediaStop },
            { "FFWD", RemoteKeyCode.MediaFastForward },
            { "REW", RemoteKeyCode.MediaRewind },
            { "NEXT", RemoteKeyCode.MediaNext },
            { "PREV", RemoteKeyCode.MediaPrevious },
            { "POWER_ON", RemoteKeyCode.Wakeup },
            { "POWER_OFF", RemoteKeyCode.Sleep },
            { "0", RemoteKeyCode.Digit0 },
            { "1", RemoteKeyCode.Digit1 },
            { "2", RemoteKeyCode.Digit2 },
            { "3", RemoteKeyCode.Digit3 },
            { "4", RemoteKeyCode.Digit4 },
            { "5", RemoteKeyCode.Digit5 },
            { "6", RemoteKeyCode.Digit6 },
            { "7", RemoteKeyCode.Digit7 },
            { "8", RemoteKeyCode.Digit8 },
            { "9", RemoteKeyCode.Digit9 },
        };

        // Tokens that are sent as a long press (hold) of a key. Info on the TELUS box is
        // a 1.5 s hold of the center button (as Home Assistant's hold_secs does).
        public static bool TryGetHold(string token, out RemoteKeyCode key, out int holdMs)
        {
            if (string.Equals(token, "INFO", StringComparison.OrdinalIgnoreCase))
            {
                key = RemoteKeyCode.DpadCenter;
                holdMs = 1500;
                return true;
            }
            key = RemoteKeyCode.Unknown;
            holdMs = 0;
            return false;
        }

        // Keys the TELUS box's remote service drops; they are sent over ADB when that is on.
        public static bool TryGetAdb(string token, out int keyCode)
        {
            if (string.Equals(token, "GUIDE", StringComparison.OrdinalIgnoreCase)) { keyCode = 172; return true; }
            if (string.Equals(token, "LAST", StringComparison.OrdinalIgnoreCase)) { keyCode = 229; return true; }
            keyCode = 0;
            return false;
        }

        public static bool TryGet(string token, out RemoteKeyCode key)
        {
            return Map.TryGetValue(token ?? string.Empty, out key);
        }

        // Parses either a RemoteKeyCode enum name ("Home", "DpadCenter"), a standard token ("UP"),
        // or a numeric Android keycode ("3", "176") for custom button remaps and web key tests.
        public static bool TryParseKeyCode(string value, out RemoteKeyCode key)
        {
            key = RemoteKeyCode.Unknown;
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            int num;
            if (int.TryParse(value, out num) && num > 0 && num < 1000)
            {
                key = (RemoteKeyCode)num;
                return true;
            }
            if (Enum.TryParse(value, true, out RemoteKeyCode parsed) && parsed != RemoteKeyCode.Unknown)
            {
                key = parsed;
                return true;
            }
            return Map.TryGetValue(value, out key);
        }
    }
}
