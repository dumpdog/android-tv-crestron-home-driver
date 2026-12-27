using Crestron.DeviceDrivers.EntityModel;
using Crestron.DeviceDrivers.SDK;
using Crestron.DeviceDrivers.SDK.EntityModel;

namespace AndroidTvHubDriver
{
    public sealed class EntryPoint : DriverAssemblyEntryPoint
    {
        public override DriverController CreateDriverControllerInstance(DriverControllerCreationArgs args)
        {
            var resources = DriverImplementationResources.FromCreationArgs(args, typeof(EntryPoint), "AndroidTvHub.AndroidTvHubDriver.json");
            var platform = new AndroidTvHubPlatform(args, resources);
            var root = new ConfigurableDriverEntity(platform.ControllerId, platform, platform.ConfigurationController);
            return new DispatchingDeviceController(root, args, new HubLocalization());
        }
    }
}
