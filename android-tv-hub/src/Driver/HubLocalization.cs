using System;
using System.Collections.Generic;
using Crestron.DeviceDrivers.SDK.EntityModel;

namespace AndroidTvHubDriver
{
    public sealed class HubLocalization : IDriverControllerLocalization
    {
        private static readonly string[] Cultures = { "en-US" };
        private static readonly IDictionary<string, string> Strings = new Dictionary<string, string>
        {
            ["PropertyChangedEventDisplayNameFormat"] = "{0} changed"
        };

        public ICollection<string> SupportedCultures { get { return Cultures; } }
        public event EventHandler SupportedCulturesChanged { add { } remove { } }
        public event EventHandler LanguageTranslationsChanged { add { } remove { } }
        public IDictionary<string, string> GetLanguageTranslations(string culture) { return Strings; }
    }
}
