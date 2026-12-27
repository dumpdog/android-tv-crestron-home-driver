# Third-party notices

## androidtvremote2
The Android TV Remote Protocol v2 code in `*/src/Protocol`, `*/src/Transport` and
`*/src/AndroidTvRemoteClient.cs` is a C# port based on
[androidtvremote2](https://github.com/tronikos/androidtvremote2) by tronikos,
licensed under the Apache License, Version 2.0
(https://www.apache.org/licenses/LICENSE-2.0). The port was rewritten for the Crestron
sandbox (hand-written protobuf framing, TLS client, pairing and reconnect handling).

## Bundled in the packages
- **Portable.BouncyCastle** 1.9.0 (MIT-style license, https://www.bouncycastle.org/licence.html):
  certificate and key generation. It is embedded in the driver DLL with Costura.
- **Costura.Fody** (MIT): build-time only; it embeds the BouncyCastle assembly.

## Not included
The Crestron SDK assemblies (`Crestron.DeviceDrivers.*`, `Crestron.SimplSharp.*`) are referenced
from NuGet at build time and are not part of this repository or the packages.

"Android TV" and "Google TV" are trademarks of Google LLC. "TELUS" is a trademark of
TELUS Corporation. "Crestron" and "Crestron Home" are trademarks of Crestron Electronics, Inc.
This project is not affiliated with or endorsed by any of them.
