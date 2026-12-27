using System;
using System.Collections.Generic;
using System.Linq;
using Crestron.DeviceDrivers.EntityModel;
using Crestron.DeviceDrivers.EntityModel.Data;
using Crestron.DeviceDrivers.SDK;
using Crestron.DeviceDrivers.SDK.EntityModel;

namespace AndroidTvHubDriver
{
    internal static class EntityTools
    {
        public const string UiDefinitionName = "extension:uiDefinition";
        public const string SetPropertyName = "extension:setPropertyValue";

        public static CachedPropertyInstance StringProp(string label, string initialValue)
        {
            var def = DriverEntityPropertyDefinition.Create(
                DriverEntityValueType.String,
                name: new DriverEntityLocalizedString(label, null));
            return new CachedPropertyInstance(def, new DriverEntityPropertyMetadata(false, true))
            {
                Value = new DriverEntityValue(initialValue ?? "")
            };
        }

        public static CachedPropertyInstance BoolProp(string label, bool initialValue)
        {
            var def = DriverEntityPropertyDefinition.Create(
                DriverEntityValueType.Boolean,
                name: new DriverEntityLocalizedString(label, null));
            return new CachedPropertyInstance(def, new DriverEntityPropertyMetadata(false, true))
            {
                Value = new DriverEntityValue(initialValue)
            };
        }

        public static CachedPropertyInstance UiDefinition(string xml)
        {
            var def = DriverEntityPropertyDefinition.Create(
                DriverEntityValueType.String,
                name: new DriverEntityLocalizedString("UI definition", null));
            return new CachedPropertyInstance(def, new DriverEntityPropertyMetadata(false, false))
            {
                Value = new DriverEntityValue(xml ?? "")
            };
        }

        public static DelegateCommandInstance Command(string name, string label, bool programmable, Action run, Action<string> log)
        {
            var parameters = new Dictionary<string, DriverEntityParameterDefinition>();
            var def = new DriverEntityCommandDefinition(parameters, null, null, new DriverEntityLocalizedString(label, null));
            return new DelegateCommandInstance(
                name,
                def,
                new DriverEntityCommandMetadata(programmable, false),
                (id, instance, args, lookup, callback) =>
                {
                    bool ok = true;
                    try { run(); }
                    catch (Exception ex)
                    {
                        ok = false;
                        log?.Invoke("Command " + name + " failed: " + ex.GetType().Name + " " + ex.Message);
                    }
                    callback?.Invoke(ok ? DriverEntityCommandResult.Completed : DriverEntityCommandResult.Failure);
                },
                new string[0]);
        }

        public static ManuallyRaisedEventInstance Event(string id, string label)
        {
            var def = new DriverEntityEventDefinition(
                new Dictionary<string, DriverEntityPropertyDefinition>(),
                new DriverEntityLocalizedString(label, null));
            return new ManuallyRaisedEventInstance(id, def, new DriverEntityEventMetadata(true, new List<string>()));
        }

        public static ConfigurationStepsDefinition Page(params ConfigurationItemDefinition[] items)
        {
            return new ConfigurationStepsDefinition
            {
                Items = items.ToList(),
                FirstStep = "Options",
                IsNotOfflineConfigurable = false,
                Steps = new List<ConfigurationStepDefinition>
                {
                    new ConfigurationStepDefinition
                    {
                        StepId = "Options",
                        Items = items.Select(i => i.Id).ToList()
                    }
                }
            };
        }

        public static ConfigurationItemDefinition Flag(string id, string title, string description, bool value)
        {
            return new ConfigurationItemDefinition
            {
                Id = id,
                Title = title,
                Description = description,
                Availability = "Always",
                ValueType = "Boolean",
                UsageContext = "Generic.Prompt",
                DefaultValue = value ? "true" : "false",
                Required = false,
                Persistent = true,
                Masked = false
            };
        }

        public static ConfigurationItemDefinition TextItem(string id, string title, string description, string defaultValue)
        {
            return new ConfigurationItemDefinition
            {
                Id = id,
                Title = title,
                Description = description,
                Availability = "Always",
                ValueType = "String",
                UsageContext = "Generic.Prompt",
                DefaultValue = defaultValue ?? "",
                Required = false,
                Persistent = true,
                Masked = false
            };
        }

        public static Dictionary<string, object> Raw(IDictionary<string, DriverEntityValue?> values)
        {
            var raw = new Dictionary<string, object>();
            if (values == null) return raw;
            foreach (var kv in values)
            {
                if (!kv.Value.HasValue) { raw[kv.Key] = null; continue; }
                var x = kv.Value.Value;
                bool b; double d; long l; string s;
                if (x.TryGetValue(out b)) raw[kv.Key] = b;
                else if (x.TryGetValue(out d)) raw[kv.Key] = d;
                else if (x.TryGetValue(out l)) raw[kv.Key] = (double)l;
                else if (x.TryGetValue(out s)) raw[kv.Key] = s;
                else raw[kv.Key] = null;
            }
            return raw;
        }

        public static bool TryReadBool(IDictionary<string, object> raw, string id, out bool value)
        {
            value = false;
            object o;
            if (raw == null || !raw.TryGetValue(id, out o) || o == null) return false;
            if (o is bool b) { value = b; return true; }
            if (o is string s) return bool.TryParse(s, out value);
            return false;
        }
    }
}
