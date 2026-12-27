using System;
using System.Collections.Generic;
using System.Text;
using AndroidTvHub.Core;

namespace AndroidTvHubDriver
{
    /// <summary>
    /// Pure UI XML generator (Schema 3.0) and value formatter for all three tile types.
    /// Zero Crestron references so Driver.Tests can validate every generated layout against Crestron's XSD.
    /// </summary>
    public static class TileModel
    {
        public const int MaxBoxActivities = 24;

        public const string XmlHead =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<uidefinition xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" " +
            "xsi:noNamespaceSchemaLocation=\"https://prd-use-rad-assets.azurewebsites.net/ExtensionsSchemaDefinition.xsd\">\n" +
            "  <version ver=\"3.0\"/>\n";

        public const string XmlFoot = "  </layouts>\n  <alerts></alerts>\n</uidefinition>\n";

        public static readonly string[] SetupPropNames =
        {
            "status", "pageLine", "codeLine", "summaryLine",
            "boxesLine", "activitiesLine", "crestronLine"
        };

        public static readonly string[] ActivityTilePropNames =
        {
            "status", "actTitle", "targetLine", "routeLine", "lastLine"
        };

        public static string Fit(string text, int max = 34)
        {
            text = (text ?? "").Trim();
            if (text.Length <= max) return text;
            return text.Substring(0, max - 3).TrimEnd() + "...";
        }

        private static string BoolLit(bool v) { return v ? "#true" : "#false"; }

        // ---- Setup Tile ------------------------------------------------------------------

        public static string BuildSetupUi(bool showHome, bool showRoom)
        {
            return new StringBuilder(XmlHead)
                .Append("  <tile icon=\"#icSettings\" status=\"{status}\" navigation=\"show:main\" showinhomepage=\"")
                .Append(BoolLit(showHome)).Append("\" showinroompage=\"").Append(BoolLit(showRoom)).Append("\"/>\n")
                .Append("  <layouts>\n")
                .Append("    <layout id=\"main\" isdefaultlayout=\"#true\" title=\"^androidTvSetup\">\n")
                .Append("      <controls>\n")
                .Append("        <textdisplay id=\"page\" title=\"^setupPage\" line1label=\"{pageLine}\" line2label=\"{codeLine}\" line3label=\"{summaryLine}\"/>\n")
                .Append("        <textdisplay id=\"boxes\" title=\"^boxes\" line1label=\"{boxesLine}\" line2label=\"{activitiesLine}\" line3label=\"{crestronLine}\"/>\n")
                .Append("        <button id=\"refresh\" label=\"^refresh\" icon=\"#icRepeat\" action=\"command:refresh\"/>\n")
                .Append("      </controls>\n")
                .Append("    </layout>\n")
                .Append(XmlFoot)
                .ToString();
        }

        public static Dictionary<string, string> DescribeSetup(
            string processorIp,
            bool webEnabled,
            string setupCode,
            int boxCount,
            int pairedCount,
            int activityCount,
            bool crestronConnected)
        {
            string url = webEnabled
                ? "https://" + (string.IsNullOrEmpty(processorIp) ? "processor" : processorIp) + "/cws/androidtv/"
                : "Web setup page is off";
            string code = webEnabled && !string.IsNullOrEmpty(setupCode)
                ? "Setup code: " + setupCode
                : "";
            string summary = boxCount == 0
                ? "No boxes found yet"
                : pairedCount + " of " + boxCount + " paired";

            return new Dictionary<string, string>
            {
                ["status"] = Fit(summary),
                ["pageLine"] = Fit(url, 40),
                ["codeLine"] = Fit(code),
                ["summaryLine"] = Fit(summary),
                ["boxesLine"] = Fit(boxCount == 1 ? "1 box discovered" : boxCount + " boxes discovered"),
                ["activitiesLine"] = Fit(activityCount == 1 ? "1 activity configured" : activityCount + " activities configured"),
                ["crestronLine"] = Fit(crestronConnected ? "Crestron API: linked" : "Crestron API: optional")
            };
        }

        // ---- Per-Box App Launcher Tile ---------------------------------------------------

        public static string BuildBoxLauncherUi(IList<ActivityDef> activities, bool showHome, bool showRoom)
        {
            int count = activities == null ? 0 : Math.Min(activities.Count, MaxBoxActivities);
            var sb = new StringBuilder(XmlHead)
                .Append("  <tile icon=\"#icRemoteRegular\" status=\"{status}\" navigation=\"show:main\" showinhomepage=\"")
                .Append(BoolLit(showHome)).Append("\" showinroompage=\"").Append(BoolLit(showRoom)).Append("\"/>\n")
                .Append("  <layouts>\n")
                .Append("    <layout id=\"main\" isdefaultlayout=\"#true\" title=\"^appLauncher\">\n")
                .Append("      <controls>\n")
                .Append("        <textdisplay id=\"boxInfo\" title=\"{boxTitle}\" line1label=\"{boxState}\" line2label=\"{lastAction}\"/>\n");

            if (count == 0)
            {
                sb.Append("        <textdisplay id=\"empty\" title=\"^noActivities\" line1label=\"^openWebHint\"/>\n");
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    string icon = AppCatalog.SafeIcon(activities[i].Icon);
                    sb.Append("        <button id=\"act").Append(i).Append("\" label=\"{actLabel").Append(i)
                      .Append("}\" icon=\"#").Append(icon).Append("\" action=\"command:launch").Append(i).Append("\"/>\n");
                }
            }

            sb.Append("      </controls>\n")
              .Append("    </layout>\n")
              .Append(XmlFoot);
            return sb.ToString();
        }

        public static Dictionary<string, string> DescribeBoxLauncher(BoxInfo box, IList<ActivityDef> activities, string lastLaunch)
        {
            var map = new Dictionary<string, string>();
            string title = box == null ? "Android TV" : box.DisplayName;
            string state = box == null ? "Offline" : box.StateLabel;
            if (box != null && box.Power == "on") state += " · On";
            else if (box != null && box.Power == "off") state += " · Standby";

            string currentAppName = (box != null && box.Online)
                ? AppCatalog.ResolveAppName(box.CurrentApp, activities)
                : "";

            string status;
            if (!string.IsNullOrEmpty(currentAppName))
                status = currentAppName;
            else if (!string.IsNullOrEmpty(lastLaunch))
                status = lastLaunch;
            else
                status = box != null && box.Online ? "Ready" : (box != null && box.Paired ? "Offline" : "Not paired");

            string thirdLine;
            if (!string.IsNullOrEmpty(currentAppName))
                thirdLine = "Now: " + currentAppName;
            else if (!string.IsNullOrEmpty(lastLaunch))
                thirdLine = "Last: " + lastLaunch;
            else
                thirdLine = box != null ? box.Ip : "";

            map["status"] = Fit(status);
            map["boxTitle"] = Fit(title);
            map["boxState"] = Fit(state);
            map["lastAction"] = Fit(thirdLine);

            int count = activities == null ? 0 : Math.Min(activities.Count, MaxBoxActivities);
            for (int i = 0; i < count; i++)
            {
                map["actLabel" + i] = Fit(activities[i].Name, 32);
            }
            return map;
        }

        // ---- Standalone Pinned Activity Tile ---------------------------------------------

        public static string BuildActivityTileUi(ActivityDef activity, bool showHome, bool showRoom)
        {
            string icon = AppCatalog.SafeIcon(activity?.Icon);
            return new StringBuilder(XmlHead)
                .Append("  <tile icon=\"#").Append(icon)
                .Append("\" status=\"{status}\" action=\"command:launch\" navigation=\"show:main\" showinhomepage=\"")
                .Append(BoolLit(showHome)).Append("\" showinroompage=\"").Append(BoolLit(showRoom)).Append("\"/>\n")
                .Append("  <layouts>\n")
                .Append("    <layout id=\"main\" isdefaultlayout=\"#true\" title=\"^appLauncher\">\n")
                .Append("      <controls>\n")
                .Append("        <textdisplay id=\"info\" title=\"{actTitle}\" line1label=\"{targetLine}\" line2label=\"{routeLine}\" line3label=\"{lastLine}\"/>\n")
                .Append("        <button id=\"launchBtn\" label=\"^launchNow\" icon=\"#").Append(icon).Append("\" action=\"command:launch\"/>\n")
                .Append("      </controls>\n")
                .Append("    </layout>\n")
                .Append(XmlFoot)
                .ToString();
        }

        public static Dictionary<string, string> DescribeActivityTile(ActivityDef activity, BoxInfo box, string lastLaunch)
        {
            bool active = box != null && box.Online && AppCatalog.ActivityMatchesPackage(activity, box.CurrentApp);
            string target = box != null ? box.DisplayName : (string.IsNullOrEmpty(activity?.BoxIp) ? "First available box" : activity.BoxIp);
            string route = activity != null && activity.SwitchSource && !string.IsNullOrEmpty(activity.MediaRoomName)
                ? activity.MediaRoomName + " -> " + (string.IsNullOrEmpty(activity.SourceName) ? activity.SourceId : activity.SourceName)
                : (activity != null && activity.LaunchMode == "adb" ? "Launch via ADB" : "Launch via AppLink");
            string status = active ? "Active" : (string.IsNullOrEmpty(lastLaunch) ? target : lastLaunch);
            string lastLine = active ? "Running now" : (string.IsNullOrEmpty(lastLaunch) ? "Tap tile to launch" : lastLaunch);

            return new Dictionary<string, string>
            {
                ["status"] = Fit(status),
                ["actTitle"] = Fit(activity?.Name ?? "Activity"),
                ["targetLine"] = Fit("Box: " + target),
                ["routeLine"] = Fit(route),
                ["lastLine"] = Fit(lastLine)
            };
        }
    }
}
