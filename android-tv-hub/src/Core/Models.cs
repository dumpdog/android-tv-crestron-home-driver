using System;
using System.Collections.Generic;

namespace AndroidTvHub.Core
{
    public sealed class BoxInfo
    {
        public string Folder = "";
        public string Id = "";
        public string Ip = "";
        public string Kind = "android"; // "android" | "cable"
        public bool Paired;
        public string State = "idle";   // idle | starting_pairing | waiting_for_code | submitting_code | paired | error
        public string Attempt = "";
        public bool Online;
        public string Power = "unknown"; // on | off | unknown
        public string CurrentApp = "";
        public bool TrackAppEnabled;
        public bool AdbEnabled;
        public string AdbState = "off";
        public string LastError = "";
        public List<string> InstalledApps = new List<string>();

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(Id) && !string.Equals(Id, Ip, StringComparison.OrdinalIgnoreCase))
                    return Id;
                return string.IsNullOrEmpty(Ip) ? Folder : Ip;
            }
        }

        public string KindLabel
        {
            get
            {
                return string.Equals(Kind, "cable", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Kind, "telus", StringComparison.OrdinalIgnoreCase)
                    ? "Cable Android TV"
                    : "Android TV";
            }
        }

        public string StateLabel
        {
            get
            {
                switch (State)
                {
                    case "paired": return Online ? "Paired · Online" : "Paired · Offline";
                    case "waiting_for_code": return "Waiting for code";
                    case "starting_pairing": return "Starting pairing...";
                    case "submitting_code": return "Checking code...";
                    case "error": return "Error — try again";
                    default: return Paired ? (Online ? "Paired · Online" : "Paired · Offline") : "Not paired";
                }
            }
        }
    }

    public sealed class ActivityDef
    {
        public string Id = "";
        public string Name = "";
        public string BoxIp = "";            // target box IP; empty = first available box
        public string Icon = "icPlayingVideoRegular";
        public string LaunchMode = "auto";   // auto | applink | adb
        public string Uri = "";              // e.g. netflix:// or https://www.youtube.com
        public string AdbTarget = "";        // e.g. com.netflix.ninja/.MainActivity or com.plexapp.android
        public bool PowerOnBox = true;
        public int LaunchDelayMs = 1500;
        public bool SwitchSource;
        public string MediaRoomId = "";
        public string MediaRoomName = "";
        public string SourceId = "";
        public string SourceName = "";
        public bool ShowInBoxTile = true;    // button inside the box's App Launcher tile
        public bool PinAsTile;               // also offer a standalone tile in Crestron Home
        public int SortOrder;

        public ActivityDef Clone() { return (ActivityDef)MemberwiseClone(); }
    }

    public sealed class ButtonRemapDto
    {
        public string Action = "default";    // default | key | hold | adb_key | app | none
        public string Key = "";
        public int HoldMs = 1500;
        public int AdbKeyCode;
        public string ActivityId = "";       // optional link to a configured activity
        public string LaunchMode = "auto";
        public string Uri = "";
        public string AdbTarget = "";
        public bool PowerOn;
        public int DelayMs;

        public ButtonRemapDto Clone() { return (ButtonRemapDto)MemberwiseClone(); }
    }

    public sealed class TileVisOptions
    {
        public bool ShowHome = true;
        public bool ShowRoom = true;
        public string CustomName = "";

        public TileVisOptions Clone() { return (TileVisOptions)MemberwiseClone(); }
    }

    public sealed class HubOptions
    {
        public bool WebSetup = true;
        public bool SetupHome;
        public bool SetupRoom = true;
        public Dictionary<string, TileVisOptions> Tiles = new Dictionary<string, TileVisOptions>(StringComparer.OrdinalIgnoreCase);

        public TileVisOptions GetTile(string key)
        {
            TileVisOptions o;
            return key != null && Tiles.TryGetValue(key, out o) ? o.Clone() : new TileVisOptions();
        }

        public void SetTile(string key, TileVisOptions value)
        {
            if (string.IsNullOrEmpty(key) || value == null) return;
            Tiles[key] = value.Clone();
        }
    }

    public sealed class MediaSourceInfo
    {
        public string Id = "";
        public string Name = "";
    }

    public sealed class MediaRoomInfo
    {
        public string Id = "";
        public string Name = "";
        public string CurrentPowerState = "";
        public string CurrentSourceId = "";
        public List<MediaSourceInfo> Sources = new List<MediaSourceInfo>();
    }

    public sealed class LaunchRecord
    {
        public DateTime Utc;
        public string ActivityId = "";
        public string ActivityName = "";
        public string BoxIp = "";
        public bool Ok;
        public string Message = "";
    }

    public sealed class LogBuffer
    {
        private readonly object _lock = new object();
        private readonly Queue<string> _lines = new Queue<string>();
        private readonly int _cap;

        public LogBuffer(int capacity = 200) { _cap = Math.Max(20, capacity); }

        public void Add(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            string entry = DateTime.Now.ToString("HH:mm:ss") + "  " + line;
            lock (_lock)
            {
                _lines.Enqueue(entry);
                while (_lines.Count > _cap) _lines.Dequeue();
            }
        }

        public List<string> Snapshot()
        {
            lock (_lock) return new List<string>(_lines);
        }
    }
}
