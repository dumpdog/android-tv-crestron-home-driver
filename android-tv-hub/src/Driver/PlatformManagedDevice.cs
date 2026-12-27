using Crestron.DeviceDrivers.SDK.EntityModel.Attributes;

namespace AndroidTvHubDriver
{
    [EntityDataType(Id = "crestron:DeviceUxCategory")]
    public enum DeviceUxCategory
    {
        Other,
        Amplifier,
        Appliance,
        Area,
        AudioMixer,
        AudioProcessor,
        AudioSwitcher,
        AvReceiver,
        AvSwitcher,
        BlurayPlayer,
        CableBox,
        Camera,
        Display,
        Fan,
        Fireplace,
        GameConsole,
        GarageDoor,
        Group,
        Hvac,
        Intercom,
        IrrigationSystem,
        Light,
        Lock,
        NetworkRouter,
        NetworkSwitch,
        Outlet,
        Platform,
        Pool,
        PoolController,
        PowerController,
        Printer,
        Projector,
        ProjectorLift,
        ProjectorScreen,
        Room,
        Scanner,
        SecuritySystem,
        Sensor,
        Shade,
        Spa,
        Speaker,
        Vacuum,
        Vehicle,
        VideoConferenceCodec,
        VideoServer
    }

    [EntityDataType(Id = "platform:ManagedDevice")]
    public sealed class PlatformManagedDevice
    {
        [EntityProperty] public DeviceUxCategory UxCategory { get; private set; }
        [EntityProperty] public string Name { get; private set; }
        [EntityProperty] public string Manufacturer { get; private set; }
        [EntityProperty] public string Model { get; private set; }
        [EntityProperty] public string SerialNumber { get; private set; }

        public PlatformManagedDevice(DeviceUxCategory uxCategory, string name, string manufacturer, string model, string serialNumber)
        {
            UxCategory = uxCategory;
            Name = name;
            Manufacturer = manufacturer;
            Model = model;
            SerialNumber = serialNumber;
        }
    }
}
