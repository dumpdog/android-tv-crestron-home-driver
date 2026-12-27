# Android TV drivers for Crestron Home

Classic-RAD drivers that control Android TV / Google TV streaming players and Android TV cable
boxes from Crestron Home over the Android TV Remote Protocol v2 (pairing on port 6467, control on
port 6466).

| Folder | Crestron driver | Type | Package |
|---|---|---|---|
| `android-tv-hub/` | Android TV Hub | V2 Platform | `AndroidTvHub.pkg` |
| `android-tv-remote/` | Android TV Remote | Video Server | `VideoServer_AndroidTV_IP_<version>.pkg` |
| `cable-android-tv/` | Cable Android TV | Cable Box | `CableBox_CableAndroidTV_IP_<version>.pkg` |
| `telus-tv-remote/` | Legacy cable driver without ADB (source only) | Cable Box (source only) | — |
| `pairing-utility/` | Android TV Pairing Utility | V1 Extension (legacy) | `CompanionExtension_AndroidTV_<version>.pkg` |

**Android TV Hub** hosts a web setup page at
`https://<processor>/cws/androidtv/` (sharing the CrestronTools login and Crestron Home REST API
connection with Nest, Scheduler, Pushover and Tile Studio), handles pairing, creates per-box
**App Launcher** tiles plus optional pinned standalone **Activity** tiles (with optional Crestron
Home room source switching), and customizes remote button mappings for every box. All drivers talk
through `/user/Data/ThirdParty/AndroidTvRemote` on the processor.

## Installation (from GitHub Releases)
Download the packages from this repository's **Releases** page. There is nothing to compile.

| Package | Use it for |
|---|---|
| `AndroidTvHub.pkg` (`0.1.4`) | **Required.** Android TV Hub platform driver: hosts `/cws/androidtv/` web setup UI, pairing, App/Activity launcher tiles, optional Crestron Home source switching, and button remapping |
| `VideoServer_AndroidTV_IP_0.1.3.pkg` | Android TV / Google TV streaming players (NVIDIA Shield, Chromecast with Google TV, Sony/Philips TVs, etc.) |
| `CableBox_CableAndroidTV_IP_0.3.4.pkg` | Cable Android TV boxes — or any Android TV / Google TV box where you want **Channel Up/Down** (plus Guide, Last, Replay, and optional ADB; tested on a TELUS TV box) |

> **Tip:** Use the **Cable Android TV** (`CableBox`) driver if you want the **Channel Up / Channel
> Down** buttons to work on your Crestron remote (Crestron Home's Video Server remote does not
> include Channel Up/Down). If your box expects standard Android channel keycodes (`166`/`167`),
> you can remap Channel Up/Down per box in **Android TV Hub → Button Remap**.

`telus-tv-remote/` (legacy cable build without ADB) and `pairing-utility/` (legacy standalone
pairing tile) are kept here as source only. SHA-256 checksums are in
[docs/RELEASE-NOTES-v0.1.0.md](docs/RELEASE-NOTES-v0.1.0.md).

### Install
1. Copy `AndroidTvHub.pkg` and the remote driver package(s) you need into the processor's
   `/user/ThirdPartyDrivers/Import` folder.
2. Scan for new drivers; if they do not appear, reboot the processor.
3. In Crestron Home Setup / Configure Pro, add **Android TV Hub** once (**Drivers → Platform → Android TV**).
4. Add **Android TV Remote** (or **Cable Android TV**) under **Google** and enter the device's IP
   address (port `6466`). **Device Name** is an optional friendly name (for example `Living Room Shield`)
   shown in Android TV Hub and on its Apps launcher tile.
5. Under **Managed Platforms → Android TV Hub**, add the **Android TV Setup** tile (optional) and
   the per-box **Apps** launcher tile(s) (plus any pinned standalone Activity tiles you create).

Give every box a fixed (reserved) IP address: pairing is tied to it.

### Web Setup, Pairing, Activities & Button Remap
1. Open `https://<processor>/cws/androidtv/` in a browser on the same network.
   - First-time sign-in uses the one-time setup code shown on the **Android TV Setup** tile (or
     shares your existing password if you already use Nest, Scheduler, Pushover, or Tile Studio).
2. **Pairing & Boxes:** Every running Android TV / Cable Android TV remote driver appears
   automatically. Turn on the TV/box, click **Start pairing**, type the 6-character hex code shown
   on screen, and click **Pair device**. Live online/power status, foreground app name, and a
   built-in key tester are shown on the same page.
3. **Activities:** Create app launchers from the built-in catalog (Netflix, YouTube, Plex, Disney+,
   etc.) or custom App Link URIs / ADB package targets. Choose whether each activity appears on the
   box's **Apps** tile, pins as its own one-tap Crestron Home tile, wakes the box first, and
   optionally switches a Crestron Home media room/source (link the Crestron Home Web API token under
   **Connection**).
4. **Button Remap:** Override any Crestron Home remote button (per box or default) to send any
   Android key tap, long-press hold, ADB key event, or configured activity—applies live without
   rebooting.

### Live Current-App Tracking (IME)
Enabled by default via **Track Current App (IME)** in each remote driver's settings. Reports the
active app name on the tile status line and web UI, and fires programmable events (`Current App
Changed`, `Activity Started`, `Activity Stopped`). Turn it off if a TV hides its on-screen keyboard
when an IME client is connected.

### Optional ADB (Android TV & Cable Android TV)
ADB is off by default on both remote drivers. Turn on **Enable ADB (Optional)** (Android TV) or
**Enable ADB (Guide, Last & Apps)** (Cable Android TV) to enable launching installed apps by
package/activity name, scanning installed apps from the web UI, or sending ADB key events
(including Guide/Last on cable boxes whose remote service drops them):
1. On the box, turn on network debugging (ADB).
2. Enable the ADB toggle in the device's settings in Crestron Home.
3. When the TV shows "Allow USB debugging?", tick **Always allow** and press **Allow**. The box
   card in Android TV Hub then shows `ADB: ready`.

### Troubleshooting
- **Box not listed in Android TV Hub:** confirm the remote driver is added and running, then press
  **Refresh**.
- **Pairing error (e.g. `No route to host` / timeout):** check the exact error shown on the box
  card, verify the TV is awake, and confirm the processor can reach the box IP on TCP `6466`/`6467`.
  Existing pairing flags are preserved if a re-pair attempt cannot reach the box.
- **Renaming an already-added tile:** Crestron Home stores a tile's grid title once added—rename it
  in Configure Pro / Crestron Home Setup under **About → Device Name**.
- **Guide or Last do nothing on a Cable Android TV box:** verify the ADB setting, TV debugging
  prompt, and `ADB: ready` (or remap those buttons in Android TV Hub).
- **Unexpected behaviour after installing a driver:** reboot the processor.
- **More detail needed:** release packages are quiet builds (errors only). Build from source without
  `-p:RoutineLogging=false` for routine logging.

## Connection behaviour
- A device is Online while its driver runs (so it can be set up before pairing), then follows
  the control connection once the box is paired.
- Reconnects with backoff (1 s up to 30 s). A paired box that is off when the processor starts
  is retried until it answers.
- Connect, TLS and pairing steps time out (30 s / 60 s / 30 s). A box that drops off the
  network without closing the connection is detected after 30 s without its pings.
- Key presses that arrive while the box is not connected are dropped, not queued.

## Build
Needs the .NET 8+ SDK and Crestron's `ManifestUtil` (`dotnet tool install -g Crestron.DeviceDrivers.ManifestUtil.Tool --version 29.0.10`).

```powershell
# Android TV Hub (V2 Platform + web page + tests):
cd android-tv-hub
.\build-pkg.ps1

# Local PC preview of the web UI without a processor:
dotnet run --project tools\DevHost -- --port 8097

# Classic-RAD remote drivers (set -p:RoutineLogging=false for quiet builds):
cd android-tv-remote      # or cable-android-tv
.\build-pkg.ps1 -ManifestUtil <path>\ManifestUtil.dll
```

Output is `pkg-out\<name>_<DriverVersion>.pkg`. Bump `DriverVersion` in the manifest JSON for every
deployment, or the processor will not replace the installed driver.

## Cable Android TV hardware notes (tested on TELUSTV-24S, Android 12)
- Many Android TV cable boxes replay remote service keys through a virtual keyboard that omits
  Channel Up/Down (`166`/`167`), Guide, DVR, and Last.
- By default, **Cable Android TV** maps Channel Up/Down to Media Next (`87`) / Media Previous
  (`88`), Info to a 1.5 s hold of Center, and Guide/Last over optional ADB (`172`/`229`). Any
  button can be remapped per box in **Android TV Hub → Button Remap** if your cable box expects
  standard Android keycodes instead.
- The ADB key is stored on the processor in `/user/Data/ThirdParty/AndroidTvRemote/adb_key.der`.

## Status
Tested on NVIDIA Shield TV and a TELUS TV Android TV cable box (`TELUSTV-24S`), with multiple boxes
paired on one processor.

## Credits
The protocol code is based on [androidtvremote2](https://github.com/tronikos/androidtvremote2)
(Apache-2.0). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Not affiliated with Google,
TELUS or Crestron.

## License
MIT, see [LICENSE](LICENSE).
