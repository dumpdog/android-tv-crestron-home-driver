using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Schema;
using AndroidTvHub.Core;
using AndroidTvHubDriver;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Hub.Tests
{
    public class UiSchemaTests
    {
        private static readonly Lazy<XmlSchemaSet> Schema = new Lazy<XmlSchemaSet>(() =>
        {
            string xsd = Path.Combine(AppContext.BaseDirectory, "Assets", "ExtensionsSchemaDefinition.xsd");
            Assert.True(File.Exists(xsd), "Missing XSD: " + xsd);
            var set = new XmlSchemaSet();
            set.Add(null, xsd);
            set.Compile();
            return set;
        });

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Driver", "AndroidTvHubDriver.json")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir.FullName;
        }

        private static Dictionary<string, string> LoadTranslations()
        {
            string path = Path.Combine(RepoRoot(), "src", "Driver", "IncludeInPkg", "Translations", "en-US.json");
            var obj = JObject.Parse(File.ReadAllText(path));
            return obj.Properties().ToDictionary(p => p.Name, p => (string)p.Value, StringComparer.Ordinal);
        }

        private static List<string> ValidateXml(string xml)
        {
            var errors = new List<string>();
            var settings = new XmlReaderSettings
            {
                ValidationType = ValidationType.Schema,
                Schemas = Schema.Value
            };
            settings.ValidationEventHandler += (s, e) => errors.Add(e.Message);
            using (var sr = new StringReader(xml))
            using (var xr = XmlReader.Create(sr, settings))
            {
                while (xr.Read()) { }
            }
            return errors;
        }

        private static IEnumerable<string> Find(string xml, string pattern)
        {
            return Regex.Matches(xml, pattern).Cast<Match>().Select(m => m.Groups[1].Value).Distinct();
        }

        private static void CheckReferences(string xml, ICollection<string> props, ICollection<string> cmds)
        {
            var texts = LoadTranslations();
            Assert.Empty(ValidateXml(xml));
            Assert.DoesNotContain("--", xml);
            Assert.Single(Regex.Matches(xml, "isdefaultlayout=\"#true\"").Cast<Match>());
            foreach (var p in Find(xml, @"\{([^}]*)\}")) Assert.True(props.Contains(p), "Unknown property binding: " + p);
            foreach (var k in Find(xml, @"\^(\w+)")) Assert.True(texts.ContainsKey(k), "Missing translation key: " + k);
            foreach (var c in Find(xml, @"command:(\w+)")) Assert.True(cmds.Contains(c), "Unknown command: " + c);
            foreach (var id in Find(xml, @"\sid=""([^""]*)""")) Assert.Matches("^[A-Za-z0-9]+$", id);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, false)]
        public void SetupTile_ValidatesAgainstCrestronXsd(bool home, bool room)
        {
            string xml = TileModel.BuildSetupUi(home, room);
            CheckReferences(xml, TileModel.SetupPropNames, new[] { "refresh" });
            Assert.Contains("showinhomepage=\"" + (home ? "#true" : "#false") + "\" showinroompage=\"" + (room ? "#true" : "#false") + "\"", xml);
        }

        [Theory]
        [InlineData(0, true, true)]
        [InlineData(1, true, false)]
        [InlineData(6, false, true)]
        [InlineData(24, true, true)]
        public void BoxLauncherTile_ValidatesAgainstCrestronXsd(int count, bool home, bool room)
        {
            var acts = Enumerable.Range(0, count).Select(i => new ActivityDef
            {
                Id = "act" + i,
                Name = "App " + i,
                Icon = AppCatalog.Icons[i % AppCatalog.Icons.Length].Id
            }).ToList();

            string xml = TileModel.BuildBoxLauncherUi(acts, home, room);
            var props = new List<string> { "status", "boxTitle", "boxState", "lastAction" };
            var cmds = new List<string>();
            for (int i = 0; i < count; i++)
            {
                props.Add("actLabel" + i);
                cmds.Add("launch" + i);
            }

            CheckReferences(xml, props, cmds);
            var vals = TileModel.DescribeBoxLauncher(new BoxInfo { Id = "LIVING", Ip = "192.168.1.50", Paired = true, Online = true, Power = "on" }, acts, "Netflix");
            foreach (var p in props) Assert.True(vals.ContainsKey(p), "Missing DescribeBoxLauncher value: " + p);
        }

        [Fact]
        public void ActivityTile_ValidatesAcrossEveryCatalogIcon()
        {
            foreach (var icon in AppCatalog.Icons)
            {
                var act = new ActivityDef { Id = "test", Name = "Watch Netflix", Icon = icon.Id, BoxIp = "192.168.1.50", SwitchSource = true, MediaRoomName = "Living Room", SourceName = "Shield TV" };
                string xml = TileModel.BuildActivityTileUi(act, true, true);
                CheckReferences(xml, TileModel.ActivityTilePropNames, new[] { "launch" });
                Assert.Contains("action=\"command:launch\"", xml);
                var vals = TileModel.DescribeActivityTile(act, new BoxInfo { Id = "SHIELD", Ip = "192.168.1.50" }, "");
                Assert.All(vals.Values, v => Assert.True(v.Length <= 34, v));
            }

            // Active app state on both tile types
            var netflixAct = new ActivityDef { Id = "nf", Name = "Watch Netflix", Uri = "netflix://", BoxIp = "192.168.1.50" };
            var liveBox = new BoxInfo { Id = "SHIELD", Ip = "192.168.1.50", Paired = true, Online = true, Power = "on", CurrentApp = "com.netflix.ninja" };
            var actVals = TileModel.DescribeActivityTile(netflixAct, liveBox, "");
            Assert.Equal("Active", actVals["status"]);
            Assert.Equal("Running now", actVals["lastLine"]);

            var boxVals = TileModel.DescribeBoxLauncher(liveBox, new[] { netflixAct }, "");
            Assert.Equal("Watch Netflix", boxVals["status"]);
            Assert.Equal("Now: Watch Netflix", boxVals["lastAction"]);
        }

        [Fact]
        public void SchemaValidator_ReallyRejectsBrokenXml()
        {
            string good = TileModel.BuildSetupUi(false, true);
            Assert.Empty(ValidateXml(good));
            Assert.NotEmpty(ValidateXml(good.Replace("<button ", "<badbutton ")));
            Assert.NotEmpty(ValidateXml(good.Replace("id=\"boxes\"", "id=\"page\"")));
        }

        [Fact]
        public void AllTranslationKeysAreUsedAndNoFilesHaveBom()
        {
            var texts = LoadTranslations();
            string allXml = TileModel.BuildSetupUi(false, true)
                + TileModel.BuildBoxLauncherUi(new List<ActivityDef>(), true, true)
                + TileModel.BuildActivityTileUi(new ActivityDef { Id = "a", Name = "A" }, true, true);
            var used = new HashSet<string>(Find(allXml, @"\^(\w+)"));
            Assert.Equal(texts.Keys.OrderBy(k => k), used.OrderBy(k => k));

            string hubRoot = RepoRoot();
            string repoRoot = Directory.GetParent(hubRoot).FullName;
            var shipped = new[]
            {
                Path.Combine(hubRoot, "src", "Driver", "AndroidTvHubDriver.json"),
                Path.Combine(hubRoot, "src", "Driver", "IncludeInPkg", "Translations", "en-US.json"),
                Path.Combine(hubRoot, "src", "Web", "index.html"),
                Path.Combine(repoRoot, "android-tv-remote", "src", "Driver", "AndroidTvVideoServer.json"),
                Path.Combine(repoRoot, "cable-android-tv", "src", "Driver", "AndroidTvCableBox.json"),
            };
            foreach (var path in shipped)
            {
                Assert.True(File.Exists(path), "Missing shipped file: " + path);
                byte[] bytes = File.ReadAllBytes(path);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "UTF-8 BOM found in " + path);
            }
        }

        [Fact]
        public void ManifestVersionMatchesCsprojAndHasNoDeveloperSuffix()
        {
            string hubRoot = RepoRoot();
            var manifest = JObject.Parse(File.ReadAllText(Path.Combine(hubRoot, "src", "Driver", "AndroidTvHubDriver.json")));
            string driverVersion = (string)manifest["GeneralInformation"]["DriverVersion"];
            string baseModel = (string)manifest["GeneralInformation"]["BaseModel"];
            string csproj = File.ReadAllText(Path.Combine(hubRoot, "src", "Driver", "AndroidTvHub.Driver.csproj"));
            string projVersion = Regex.Match(csproj, "<Version>(.*?)</Version>").Groups[1].Value;

            Assert.Equal(driverVersion, projVersion);
            Assert.DoesNotContain("Stray Dev", baseModel, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Platform", (string)manifest["GeneralInformation"]["DeviceType"]);
            Assert.Equal("2.0", (string)manifest["SchemaVersion"]);
        }
    }
}
