using System;
using System.Collections.Generic;

namespace AndroidTvRadDriver
{
    // App name -> deep link sent as an AppLink launch. These are each app's
    // public URI scheme / web link; the TV hands the link to whichever app
    // registered for it. Launch is fire-and-forget (the TV does not confirm).
    internal static class AppLaunchCatalog
    {
        private static readonly Dictionary<string, string> Links =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Netflix", "netflix://" },
            { "Prime Video", "https://app.primevideo.com" },
            { "Disney+", "https://www.disneyplus.com" },
            { "Hulu", "hulu://" },
            { "Max", "hbomax://deeplink" },
            { "Peacock", "https://www.peacocktv.com/" },
            { "Paramount+", "https://www.paramountplus.com/" },
            { "Apple TV", "https://tv.apple.com" },
            { "YouTube", "https://www.youtube.com" },
            { "YouTube TV", "https://tv.youtube.com" },
            { "Spotify", "spotify://" },
            { "Plex", "plex://" },
            { "Tubi", "https://tubitv.com/" },
            { "Pluto TV", "https://pluto.tv/en/live-tv" },
        };

        public static bool TryGet(string name, out string uri)
        {
            return Links.TryGetValue(name ?? string.Empty, out uri);
        }
    }
}
