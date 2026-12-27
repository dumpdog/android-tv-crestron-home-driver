using System.Runtime.InteropServices;
using Crestron.DeviceDrivers.EntityModel;

[assembly: ComVisible(false)]
[assembly: DriverAssemblyEntryPoint(typeof(AndroidTvHubDriver.EntryPoint))]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Driver.Tests")]
