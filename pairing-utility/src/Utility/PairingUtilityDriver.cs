// ============================================================================
// Pairing Utility: an extension-device tile where the installer types the
// pairing code the Android TV displays. Talks to the Android TV Remote RAD
// driver(s) through the shared-folder file protocol in PairingRuntime.
// ============================================================================

using System;
using System.Collections.Generic;
using Crestron.RAD.Common.Enums;
using Crestron.RAD.Common.Interfaces;
using Crestron.RAD.Common.Interfaces.ExtensionDevice;
using Crestron.RAD.DeviceTypes.ExtensionDevice;
using Crestron.SimplSharp;
using AndroidTvRemote.Pairing;

namespace AndroidTvPairingUtility
{
    public class PairingUtilityDriver : AExtensionDevice, ICloudConnected
    {
        private readonly object _sync = new object();
        private PairingRuntime _runtime;
        private CTimer _timer;
        private bool _initialized;
        private volatile bool _disposed;

        private PropertyValue<string> _target, _ip, _status, _paired;
        private PropertyValue<bool> _canStart, _canPair, _canType, _noBoxes;
        private PropertyValue<string> _filterTelus, _filterAndroid, _filterAll;
        private const int StatusRows = 8;
        private readonly PropertyValue<string>[] _rowName = new PropertyValue<string>[StatusRows];
        private readonly PropertyValue<string>[] _rowIp = new PropertyValue<string>[StatusRows];
        private readonly PropertyValue<string>[] _rowStatus = new PropertyValue<string>[StatusRows];
        private readonly PropertyValue<bool>[] _rowVisible = new PropertyValue<bool>[StatusRows];
        private string _filter = "all";              // "telus" | "android" | "all"
        private bool _autoSelect = true;
        private ClassDefinition _itemDefinition;
        private ObjectList _list;
        private readonly List<ObjectValue> _items = new List<ObjectValue>();
        private string _listStamp = "";

        private List<Dictionary<string, string>> _boxes = new List<Dictionary<string, string>>();
        private string _selectedFolder;
        private string _localMessage;
        private int _localMessageUntil;
        private int _codeGeneration;
        private bool _showHome = true;
        private bool _showRoom = true;

        public PairingUtilityDriver()
        {
            RoutineLog("constructed");
            // Where the tile shows: both on by default.
            AddUserAttribute(UserAttributeType.Custom, "VisibleOnHomePage", "Show on Home Screen", "Show the Android TV Pairing Utility on the Home screen.", true, UserAttributeRequiredForConnectionType.After, UserAttributeDataType.Boolean, "true");
            AddUserAttribute(UserAttributeType.Custom, "VisibleInRoomPage", "Show in Room Page", "Show the Android TV Pairing Utility on this room's page.", true, UserAttributeRequiredForConnectionType.After, UserAttributeDataType.Boolean, "true");
            AddUserAttribute(UserAttributeType.MessageBox, "PairingInfo", "Android TV Pairing Utility", "Used to pair Android TV and TELUS TV remote drivers. Add those drivers first, then open this tile in the Crestron Home app, choose the box and press Start Pairing.", true, UserAttributeRequiredForConnectionType.None, UserAttributeDataType.String, "");

            // Property definitions only; no I/O here (platform builds a throwaway instance).
            _target = Text("Target");
            _ip = Text("CurrentIp");
            _status = Text("Status");
            _paired = Text("PairedState");
            _canStart = Bool("CanStart");
            _canPair = Bool("CanPair");
            _canType = Bool("CanType");
            _noBoxes = Bool("NoBoxes");
            _filterTelus = Text("FilterTelusLabel");
            _filterAndroid = Text("FilterAndroidLabel");
            _filterAll = Text("FilterAllLabel");
            for (int i = 0; i < StatusRows; i++)
            {
                _rowName[i] = Text("BoxName" + i);
                _rowIp[i] = Text("BoxIp" + i);
                _rowStatus[i] = Text("BoxStatus" + i);
                _rowVisible[i] = Bool("BoxVisible" + i);
            }

            _itemDefinition = CreateClassDefinition("discoveredBinding");
            _itemDefinition.AddProperty(new PropertyDefinition("Id", "Id", DevicePropertyType.String));
            _itemDefinition.AddProperty(new PropertyDefinition("Label", "Label", DevicePropertyType.String));
            _itemDefinition.AddProperty(new PropertyDefinition("ResetText", "ResetText", DevicePropertyType.String));
            _list = CreateList(new PropertyDefinition("DiscoveredBindings", "DiscoveredBindings", (DevicePropertyType)13, _itemDefinition));

            _target.Value = "Choose a device";
            _ip.Value = "";
            UpdateFilterLabels();
            _paired.Value = "Looking for Android TV drivers...";
            _status.Value = "Looking for Android TV drivers...";
            _noBoxes.Value = true;
            Commit();
        }

        private PropertyValue<string> Text(string name)
        {
            return CreateProperty<string>(new PropertyDefinition(name, name, DevicePropertyType.String));
        }

        private PropertyValue<bool> Bool(string name)
        {
            return CreateProperty<bool>(new PropertyDefinition(name, name, DevicePropertyType.Boolean));
        }

        public void Initialize()
        {
            lock (_sync)
            {
                if (_disposed) return;
                try
                {
                    if (!_initialized)
                    {
                        ConnectionTransport = new UtilityTransport();
                        DeviceProtocol = new UtilityProtocol(ConnectionTransport, Id, SetVisibility);
                        DeviceProtocol.Initialize(DriverData);
                        _runtime = new PairingRuntime(SharedPairingPaths.BaseDirectory);
                        _initialized = true;
                    }

                    _timer?.Stop();
                    _timer?.Dispose();
                    _timer = new CTimer(_ => Poll(), null, 1000, 1000);
                    RoutineLog("initialized, polling");
                }
                catch (Exception ex)
                {
                    ErrorLog.Exception("AndroidTV-Pairing: Initialize FAILED", ex);
                }
            }
        }

        public override void Connect()
        {
            Connected = true;
        }

        protected override ReadOnlyDictionary<string, string> GetLanguageTranslations(string translationsFolderPath, string culture)
        {
            return base.GetLanguageTranslations(translationsFolderPath, string.IsNullOrEmpty(culture) ? "en-US" : culture);
        }

        // The code text entry keeps its typed value for the life of its control id;
        // rotating the id (and the "$PairingCode" binding) after each submit
        // gives the installer a blank field.
        protected override string GetUiDefinition(string uiFolderPath)
        {
            string xml = base.GetUiDefinition(uiFolderPath);
            if (xml == null) return null;
            bool home, room;
            lock (_sync) { home = _showHome; room = _showRoom; }
            xml = xml.Replace("showinhomepage=\"#true\"", "showinhomepage=\"" + (home ? "#true" : "#false") + "\"")
                     .Replace("showinroompage=\"#true\"", "showinroompage=\"" + (room ? "#true" : "#false") + "\"");
            int gen = _codeGeneration;
            return xml.Replace("$PairingCode", "$PairingCode" + gen)
                      .Replace("id=\"PairingCode\"", "id=\"PairingCode" + gen + "\"")
                      .Replace("command:submitCode", "command:submitCode" + gen);
        }

        private void SetVisibility(string id, bool value)
        {
            lock (_sync)
            {
                if (_disposed) return;
                if (id == "VisibleOnHomePage") { if (_showHome == value) return; _showHome = value; }
                else if (id == "VisibleInRoomPage") { if (_showRoom == value) return; _showRoom = value; }
                else return;
            }
            RaiseUiDefinitionChangedEvent();
        }

        protected override IOperationResult SetDriverPropertyValue<T>(string propertyKey, T value)
        {
            return new OperationResult(OperationResultCode.Error, "Type the code on this screen, then press Pair.");
        }

        protected override IOperationResult SetDriverPropertyValue<T>(string objectId, string propertyKey, T value)
        {
            return new OperationResult(OperationResultCode.Error, "Choose an Android TV from the list.");
        }

        protected override IOperationResult DoCommand(string command, string[] parameters)
        {
            try
            {
                string p0 = parameters != null && parameters.Length > 0 ? parameters[0] : "";
                if (command == "selectBox")
                {
                    lock (_sync) { _selectedFolder = p0; _autoSelect = true; }
                }
                else if (command == "filterTelus" || command == "filterAndroid" || command == "filterAll")
                {
                    lock (_sync)
                    {
                        _filter = command == "filterTelus" ? "telus" : command == "filterAndroid" ? "android" : "all";
                        _selectedFolder = null;
                        _autoSelect = true;
                        UpdateFilterLabels();
                    }
                }
                else if (command == "refreshBoxes")
                {
                    Say("Refreshed.");
                }
                else if (command == "startOver")
                {
                    lock (_sync) { _selectedFolder = p0; _autoSelect = true; }
                    var target = Selected();
                    if (target != null)
                    {
                        _runtime.Send(PairingPacket.Value(target, "folder"), "start_pairing", PairingPacket.NewId(), "");
                        Say("Starting over: asking the TV for a new code...");
                    }
                }
                else if (command == "startPairing")
                {
                    var box = Selected();
                    if (box != null)
                    {
                        _runtime.Send(PairingPacket.Value(box, "folder"), "start_pairing", PairingPacket.NewId(), "");
                        Say("Asking the TV for a code...");
                    }
                }
                else if (command == "cancelPairing")
                {
                    var box = Selected();
                    string attempt = PairingPacket.Value(box, "attempt");
                    if (box != null && attempt != "")
                    {
                        _runtime.Cancel(PairingPacket.Value(box, "folder"), attempt);
                        Say("Cancelled.");
                    }
                }
                else if (command.StartsWith("submitCode"))
                {
                    Submit(p0);
                }
            }
            catch (PairingRuntime.BusyException)
            {
                Say("Busy - try again.");
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-Pairing: DoCommand FAILED", ex);
                Say(ex.Message);
            }

            Poll();
            return new OperationResult(OperationResultCode.Success);
        }

        private void Submit(string raw)
        {
            var box = Selected();
            if (!PairingLogic.CanSubmit(box, box != null && _runtime.IsFresh(box)))
            {
                Say("No code is being requested. Press Start Pairing first.");
                return;
            }
            if (!PairingLogic.TryNormalizeCode(raw, out string code))
            {
                Say("The code is 6 characters (0-9, A-F). Check the TV and try again.");
                return;
            }
            _runtime.Send(PairingPacket.Value(box, "folder"), "submit_code", PairingPacket.Value(box, "attempt"), code);
            Say("Code sent...");
            _codeGeneration++;
            RaiseUiDefinitionChangedEvent();
        }

        private void Say(string message)
        {
            lock (_sync)
            {
                _localMessage = message;
                _localMessageUntil = Environment.TickCount + 6000;
            }
        }

        private Dictionary<string, string> Selected()
        {
            lock (_sync)
            {
                foreach (var box in _boxes)
                    if (PairingPacket.Value(box, "folder") == _selectedFolder) return box;
                return null;
            }
        }

        private void Poll()
        {
            if (_disposed || _runtime == null) return;
            try
            {
                var live = new List<Dictionary<string, string>>();
                var all = new List<Dictionary<string, string>>();
                foreach (var box in _runtime.Discover())
                    if (_runtime.IsFresh(box)) all.Add(box);

                lock (_sync)
                {
                    foreach (var box in all)
                        if (Matches(box)) live.Add(box);
                    _boxes = live;
                    // Auto-select when exactly one device matches the filter.
                    bool found = false;
                    foreach (var b in live)
                        if (PairingPacket.Value(b, "folder") == _selectedFolder) found = true;
                    if (!found) _selectedFolder = (_autoSelect && live.Count == 1) ? PairingPacket.Value(live[0], "folder") : null;
                }

                Refresh(live, all);
            }
            catch (PairingRuntime.BusyException)
            {
                // Retry next tick.
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-Pairing: Poll FAILED", ex);
            }
        }

        private void Refresh(List<Dictionary<string, string>> live, List<Dictionary<string, string>> all)
        {
            lock (_sync)
            {
                var current = Selected();
                var stamp = new System.Text.StringBuilder();
                foreach (var b in live)
                    stamp.Append(PairingPacket.Value(b, "folder")).Append(PairingLogic.Label(b)).Append('\n');

                if (stamp.ToString() != _listStamp)
                {
                    _listStamp = stamp.ToString();
                    _list.Clear();
                    foreach (var item in _items) DeleteProperty(item);
                    _items.Clear();
                    foreach (var b in live)
                    {
                        ObjectValue obj = CreateObject(_itemDefinition);
                        obj.GetValue<string>("Id").Value = PairingPacket.Value(b, "folder");
                        obj.GetValue<string>("Label").Value = PairingLogic.Label(b);
                        obj.GetValue<string>("ResetText").Value = "Start over for " + PairingLogic.Name(b) + "? This asks for a new pairing code.";
                        _list.AddObject(obj);
                        _items.Add(obj);
                    }
                }

                _noBoxes.Value = all.Count == 0;
                _target.Value = current == null ? "Choose a device" : KindName(current) + (PairingPacket.Value(current, "id") == PairingPacket.Value(current, "ip") ? "" : " " + PairingPacket.Value(current, "id"));
                for (int i = 0; i < StatusRows; i++)
                {
                    bool has = i < all.Count;
                    _rowVisible[i].Value = has;
                    _rowName[i].Value = has ? KindName(all[i]) : "";
                    _rowIp[i].Value = has ? PairingPacket.Value(all[i], "ip") : "";
                    _rowStatus[i].Value = has ? PairingLogic.DetailText(all[i]) : "";
                }
                _ip.Value = PairingPacket.Value(current, "ip");
                _paired.Value = current == null ? (live.Count == 0 ? "No devices found" : "Choose a device") : PairingLogic.DetailText(current);

                bool canSubmit = PairingLogic.CanSubmit(current, current != null);
                _canType.Value = canSubmit;
                _canPair.Value = canSubmit;
                _canStart.Value = PairingLogic.CanStart(current, current != null);

                if (_localMessage != null && Environment.TickCount < _localMessageUntil)
                    _status.Value = _localMessage;
                else if (current == null)
                    _status.Value = live.Count == 0 ? "No devices in this filter. Add a driver, then press Refresh Boxes." : "Tap here to choose a device.";
                else if (canSubmit)
                    _status.Value = "Type the code shown on the TV, then press Pair.";
                else
                    _status.Value = PairingLogic.StateText(current);

                Commit();
            }
        }

        // A box's kind comes from its driver's status ("telus" = Cable Box driver);
        // anything else (including older drivers with no kind) is an Android TV.
        private static string KindOf(Dictionary<string, string> box)
        {
            return PairingPacket.Value(box, "kind") == "telus" ? "telus" : "android";
        }

        private static string KindName(Dictionary<string, string> box)
        {
            return KindOf(box) == "telus" ? "TELUS TV" : "Android TV";
        }

        private bool Matches(Dictionary<string, string> box)
        {
            return _filter == "all" || KindOf(box) == _filter;
        }

        private void UpdateFilterLabels()
        {
            _filterTelus.Value = (_filter == "telus" ? "\u2022" : "") + "TELUS TV";
            _filterAndroid.Value = (_filter == "android" ? "\u2022" : "") + "Android";
            _filterAll.Value = (_filter == "all" ? "\u2022" : "") + "All";
        }

        private static void RoutineLog(string message)
        {
#if ROUTINE_LOGGING
            ErrorLog.Notice("AndroidTV-Pairing: " + message);
#endif
        }

        public override void Dispose()
        {
            if (_disposed) { base.Dispose(); return; }
            _disposed = true;
            _timer?.Stop();
            _timer?.Dispose();
            _timer = null;
            base.Dispose();
        }
    }
}
