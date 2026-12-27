using System;
using System.Collections.Generic;
using System.Linq;

namespace AndroidTvHub.Core
{
    public sealed class AppPreset
    {
        public string Id;
        public string Name;
        public string Uri;
        public string AdbPackage;
        public string Icon;
        public string Category;

        public AppPreset(string id, string name, string uri, string adbPackage, string icon, string category)
        {
            Id = id; Name = name; Uri = uri; AdbPackage = adbPackage; Icon = icon; Category = category;
        }
    }

    public sealed class IconOption
    {
        public string Id;
        public string Label;
        public IconOption(string id, string label) { Id = id; Label = label; }
    }

    public sealed class RemoteButtonSpec
    {
        public string Token;
        public string Label;
        public string DefaultAndroid;
        public string DefaultCable;
        public string Group;

        public RemoteButtonSpec(string token, string label, string defaultAndroid, string defaultCable, string group)
        {
            Token = token; Label = label; DefaultAndroid = defaultAndroid; DefaultCable = defaultCable; Group = group;
        }
    }

    public sealed class AndroidKeyOption
    {
        public string Name;
        public int Code;
        public string Label;

        public AndroidKeyOption(string name, int code, string label)
        {
            Name = name; Code = code; Label = label;
        }
    }

    public static class AppCatalog
    {
        public static readonly AppPreset[] Presets =
        {
            new AppPreset("netflix", "Netflix", "netflix://", "com.netflix.ninja", "icPlayingVideoRegular", "Streaming"),
            new AppPreset("youtube", "YouTube", "https://www.youtube.com", "com.google.android.youtube.tv", "icPlayCircled", "Streaming"),
            new AppPreset("youtube-tv", "YouTube TV", "https://tv.youtube.com", "com.google.android.youtube.tvunplugged", "icTvOn", "Live TV"),
            new AppPreset("prime-video", "Prime Video", "https://app.primevideo.com", "com.amazon.amazonvideo.livingroom", "icPlayingVideoRegular", "Streaming"),
            new AppPreset("disney-plus", "Disney+", "https://www.disneyplus.com", "com.disney.disneyplus", "icStarOn", "Streaming"),
            new AppPreset("apple-tv", "Apple TV", "https://tv.apple.com", "com.apple.atve.androidtv.appletv", "icTvOn", "Streaming"),
            new AppPreset("plex", "Plex", "plex://", "com.plexapp.android", "icPlay", "Media"),
            new AppPreset("spotify", "Spotify", "spotify://", "com.spotify.tv.android", "icAudioOn", "Music"),
            new AppPreset("hulu", "Hulu", "hulu://", "com.hulu.livingroomplus", "icPlayingVideoRegular", "Streaming"),
            new AppPreset("max", "Max", "hbomax://deeplink", "com.wbd.stream", "icPlayingVideoRegular", "Streaming"),
            new AppPreset("paramount-plus", "Paramount+", "https://www.paramountplus.com/", "com.cbs.ott", "icPlayingVideoRegular", "Streaming"),
            new AppPreset("peacock", "Peacock", "https://www.peacocktv.com/", "com.peacocktv.peacockandroid", "icPlayingVideoRegular", "Streaming"),
            new AppPreset("crave", "Crave", "https://www.crave.ca/", "ca.bellmedia.cravetv", "icPlayingVideoRegular", "Canada"),
            new AppPreset("telus-tv", "TELUS TV+", "", "com.telus.mediaroom.tvx", "icTvOn", "Canada"),
            new AppPreset("sportsnet", "Sportsnet", "https://www.sportsnet.ca/", "ca.rogers.sportsnet.tv", "icBroadcastRegular", "Canada"),
            new AppPreset("tsn", "TSN", "https://www.tsn.ca/", "ca.tsn.androidtv", "icBroadcastRegular", "Canada"),
            new AppPreset("cbc-gem", "CBC Gem", "https://gem.cbc.ca/", "ca.cbc.android.cbctv", "icBroadcastRegular", "Canada"),
            new AppPreset("dazn", "DAZN", "https://www.dazn.com/", "com.dazn", "icBroadcastRegular", "Sports"),
            new AppPreset("espn", "ESPN", "https://www.espn.com/watch/", "com.espn.score_center", "icBroadcastRegular", "Sports"),
            new AppPreset("tubi", "Tubi", "https://tubitv.com/", "com.tubitv", "icPlay", "Free TV"),
            new AppPreset("pluto-tv", "Pluto TV", "https://pluto.tv/en/live-tv", "tv.pluto.android", "icTvOn", "Free TV"),
            new AppPreset("jellyfin", "Jellyfin", "", "org.jellyfin.androidtv", "icPlay", "Media"),
            new AppPreset("kodi", "Kodi", "", "org.xbmc.kodi", "icPlay", "Media"),
            new AppPreset("tivimate", "TiviMate", "", "ar.tvplayer.tv", "icTvOn", "Live TV"),
            new AppPreset("twitch", "Twitch", "twitch://", "tv.twitch.android.app", "icGames", "Gaming"),
            new AppPreset("crunchyroll", "Crunchyroll", "crunchyroll://", "com.crunchyroll.crunchyroid", "icPlayCircled", "Streaming"),
        };

        // Every icon below is verified present in Crestron Home's official Extension Device Icons catalog.
        public static readonly IconOption[] Icons =
        {
            new IconOption("icPlayingVideoRegular", "Video"),
            new IconOption("icTvOn", "TV"),
            new IconOption("icPlay", "Play"),
            new IconOption("icPlayCircled", "Play Circle"),
            new IconOption("icRemoteRegular", "Remote"),
            new IconOption("icBroadcastRegular", "Live / Sports"),
            new IconOption("icAudioOn", "Music / Audio"),
            new IconOption("icGames", "Games"),
            new IconOption("icDvrOn", "DVR"),
            new IconOption("icBlurayOn", "Movies / Disc"),
            new IconOption("icStarOn", "Featured / Star"),
            new IconOption("icFavoritesRegular", "Favorites"),
            new IconOption("icQuickAction", "Quick Action"),
            new IconOption("icHomeRegular", "Home"),
            new IconOption("icGrid", "Apps Grid"),
            new IconOption("icGenericDeviceOn", "Device"),
        };

        private static readonly HashSet<string> ValidIcons =
            new HashSet<string>(Icons.Select(i => i.Id), StringComparer.Ordinal);

        public static string SafeIcon(string icon)
        {
            return !string.IsNullOrEmpty(icon) && ValidIcons.Contains(icon) ? icon : "icPlayingVideoRegular";
        }

        // Standard Crestron Home remote buttons that can be customized per box or globally.
        public static readonly RemoteButtonSpec[] RemappableButtons =
        {
            new RemoteButtonSpec("MENU", "Menu", "Back", "Back", "Navigation"),
            new RemoteButtonSpec("INFO", "Info", "Hold Center (1.5s)", "Hold Center (1.5s)", "Navigation"),
            new RemoteButtonSpec("ASTERISK", "Asterisk (*) [Video Server]", "Hold Center (1.5s)", "Hold Center (1.5s)", "Navigation"),
            new RemoteButtonSpec("EXIT", "Exit", "Back", "Back", "Navigation"),
            new RemoteButtonSpec("HOME", "Home", "Home", "Home", "Navigation"),
            new RemoteButtonSpec("BACK", "Back", "Back", "Back", "Navigation"),
            new RemoteButtonSpec("GUIDE", "Guide", "Guide", "ADB Key 172 (Guide)", "Cable / TV"),
            new RemoteButtonSpec("LAST", "Last / Prev Channel", "LastChannel", "ADB Key 229 (Last)", "Cable / TV"),
            new RemoteButtonSpec("CH_UP", "Channel Up", "ChannelUp", "MediaNext", "Cable / TV"),
            new RemoteButtonSpec("CH_DOWN", "Channel Down", "ChannelDown", "MediaPrevious", "Cable / TV"),
            new RemoteButtonSpec("DVR", "DVR", "Dvr", "Dvr", "Cable / TV"),
            new RemoteButtonSpec("REPLAY", "Replay", "MediaRewind", "MediaRewind", "Playback"),
            new RemoteButtonSpec("FAVORITE", "Favorite", "Bookmark", "Bookmark", "Cable / TV"),
            new RemoteButtonSpec("ON_DEMAND", "On Demand", "KeyE", "KeyE", "Cable / TV"),
            new RemoteButtonSpec("PLAY", "Play", "MediaPlay", "MediaPlay", "Playback"),
            new RemoteButtonSpec("PAUSE", "Pause", "MediaPause", "MediaPause", "Playback"),
            new RemoteButtonSpec("PLAY_PAUSE", "Play / Pause", "MediaPlayPause", "MediaPlayPause", "Playback"),
            new RemoteButtonSpec("STOP", "Stop", "MediaStop", "MediaStop", "Playback"),
            new RemoteButtonSpec("FFWD", "Fast Forward", "MediaFastForward", "MediaFastForward", "Playback"),
            new RemoteButtonSpec("REW", "Rewind", "MediaRewind", "MediaRewind", "Playback"),
            new RemoteButtonSpec("NEXT", "Skip Next", "MediaNext", "MediaNext", "Playback"),
            new RemoteButtonSpec("PREV", "Skip Previous", "MediaPrevious", "MediaPrevious", "Playback"),
        };

        // Android TV Remote Protocol keycodes exposed in the remap picker.
        public static readonly AndroidKeyOption[] AndroidKeys =
        {
            new AndroidKeyOption("Home", 3, "Home (3)"),
            new AndroidKeyOption("Back", 4, "Back (4)"),
            new AndroidKeyOption("DpadUp", 19, "D-Pad Up (19)"),
            new AndroidKeyOption("DpadDown", 20, "D-Pad Down (20)"),
            new AndroidKeyOption("DpadLeft", 21, "D-Pad Left (21)"),
            new AndroidKeyOption("DpadRight", 22, "D-Pad Right (22)"),
            new AndroidKeyOption("DpadCenter", 23, "D-Pad Center / OK (23)"),
            new AndroidKeyOption("Enter", 66, "Enter (66)"),
            new AndroidKeyOption("Menu", 82, "Menu (82)"),
            new AndroidKeyOption("Search", 84, "Search (84)"),
            new AndroidKeyOption("MediaPlayPause", 85, "Play / Pause (85)"),
            new AndroidKeyOption("MediaStop", 86, "Stop (86)"),
            new AndroidKeyOption("MediaNext", 87, "Media Next (87)"),
            new AndroidKeyOption("MediaPrevious", 88, "Media Previous (88)"),
            new AndroidKeyOption("MediaRewind", 89, "Rewind (89)"),
            new AndroidKeyOption("MediaFastForward", 90, "Fast Forward (90)"),
            new AndroidKeyOption("PageUp", 92, "Page Up (92)"),
            new AndroidKeyOption("PageDown", 93, "Page Down (93)"),
            new AndroidKeyOption("Escape", 111, "Escape (111)"),
            new AndroidKeyOption("MediaPlay", 126, "Media Play (126)"),
            new AndroidKeyOption("MediaPause", 127, "Media Pause (127)"),
            new AndroidKeyOption("Info", 165, "Info (165)"),
            new AndroidKeyOption("ChannelUp", 166, "Channel Up (166)"),
            new AndroidKeyOption("ChannelDown", 167, "Channel Down (167)"),
            new AndroidKeyOption("Tv", 170, "Live TV (170)"),
            new AndroidKeyOption("Guide", 172, "Guide (172)"),
            new AndroidKeyOption("Dvr", 173, "DVR (173)"),
            new AndroidKeyOption("Bookmark", 174, "Bookmark (174)"),
            new AndroidKeyOption("Captions", 175, "Closed Captions (175)"),
            new AndroidKeyOption("Settings", 176, "Settings (176)"),
            new AndroidKeyOption("AppSwitch", 187, "Recent Apps / App Switch (187)"),
            new AndroidKeyOption("Assist", 219, "Assistant (219)"),
            new AndroidKeyOption("Sleep", 223, "Sleep (223)"),
            new AndroidKeyOption("Wakeup", 224, "Wake Up (224)"),
            new AndroidKeyOption("LastChannel", 229, "Last Channel (229)"),
            new AndroidKeyOption("KeyE", 33, "Letter E / On Demand (33)"),
            new AndroidKeyOption("Power", 26, "Power Toggle (26)"),
            new AndroidKeyOption("Mute", 91, "Mute (91)"),
            new AndroidKeyOption("VolumeUp", 24, "Volume Up (24)"),
            new AndroidKeyOption("VolumeDown", 25, "Volume Down (25)"),
        };

        private static readonly Dictionary<string, string> SystemAppNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["com.google.android.tvlauncher"] = "Home",
            ["com.google.android.apps.tv.launcherx"] = "Home",
            ["com.android.tv.launcher"] = "Home",
            ["com.google.android.leanbacklauncher"] = "Home",
            ["com.android.tv.settings"] = "Settings",
            ["com.android.vending"] = "Google Play",
            ["com.google.android.backdrop"] = "Screensaver",
            ["com.google.android.katniss"] = "Google Assistant",
            ["com.nvidia.tegrazone3"] = "NVIDIA Games",
        };

        /// <summary>Extracts the bare Android package name from a component ("pkg/.Activity") or package string.</summary>
        public static string ExtractPackage(string target)
        {
            string t = (target ?? "").Trim();
            if (t.Length == 0 || t.Contains("://")) return "";
            int slash = t.IndexOf('/');
            return slash > 0 ? t.Substring(0, slash).Trim() : t;
        }

        /// <summary>Returns the Android package associated with an ActivityDef (from AdbTarget or matching preset URI).</summary>
        public static string PackageForActivity(ActivityDef activity)
        {
            if (activity == null) return "";
            string pkg = ExtractPackage(activity.AdbTarget);
            if (pkg.Length > 0) return pkg;
            string uri = (activity.Uri ?? "").Trim();
            if (uri.Length > 0)
            {
                foreach (var p in Presets)
                {
                    if (!string.IsNullOrEmpty(p.Uri) && string.Equals(p.Uri.TrimEnd('/'), uri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                        return p.AdbPackage ?? "";
                }
            }
            return "";
        }

        /// <summary>True when the box's current foreground package matches this activity.</summary>
        public static bool ActivityMatchesPackage(ActivityDef activity, string currentAppPackage)
        {
            string cur = ExtractPackage(currentAppPackage);
            if (cur.Length == 0 || activity == null) return false;
            string targetPkg = PackageForActivity(activity);
            return targetPkg.Length > 0 && string.Equals(targetPkg, cur, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Maps an Android package name (e.g. com.netflix.ninja) to a friendly display name.</summary>
        public static string ResolveAppName(string currentAppPackage, IEnumerable<ActivityDef> customActivities = null)
        {
            string pkg = ExtractPackage(currentAppPackage);
            if (pkg.Length == 0) return "";

            if (customActivities != null)
            {
                foreach (var a in customActivities)
                {
                    if (ActivityMatchesPackage(a, pkg) && !string.IsNullOrWhiteSpace(a.Name))
                        return a.Name.Trim();
                }
            }

            foreach (var p in Presets)
            {
                if (!string.IsNullOrEmpty(p.AdbPackage) && string.Equals(p.AdbPackage, pkg, StringComparison.OrdinalIgnoreCase))
                    return p.Name;
            }

            string sys;
            if (SystemAppNames.TryGetValue(pkg, out sys)) return sys;

            return pkg;
        }
    }
}
