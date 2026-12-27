# Android TV drivers for Crestron Home, v0.1.0

Control Android TV / Google TV streaming players and Android TV cable boxes from Crestron Home
over the Android TV Remote Protocol v2, with web-based pairing, App/Activity launcher tiles, live
current-app tracking, and live remote button remapping.

## Packages

| File | What it is | Bytes | SHA-256 |
|---|---|---|---|
| `AndroidTvHub.pkg` | Android TV Hub `0.1.4` (V2 Platform + web UI + tiles). **Required.** | 79594 | `18348d5f9f45f3c7accdf1d005c2e21409bfd6cc5c8f7ad059dd40da09586166` |
| `VideoServer_AndroidTV_IP_0.1.3.pkg` | Android TV Remote `0.1.3` (Video Server), for Android TV / Google TV players | 1599576 | `1ac709bef043bb62545554c62a26849c1dc47bf78f750ce4277ef82d03735bc4` |
| `CableBox_CableAndroidTV_IP_0.3.4.pkg` | Cable Android TV `0.3.4` (Cable Box + optional ADB), tested on a TELUS TV box | 1600572 | `eaf8985491cde8479afedf2e3f6aa014c07d2cea01ad7e3df22290ae8ef59660` |

To verify a download in PowerShell: `Get-FileHash .\<file>.pkg -Algorithm SHA256`.

All three are quiet release builds (routine logging compiled out, errors still logged, no debug
symbols or local paths embedded).

## What's included
- **Android TV Hub (`0.1.4`) + Web Setup UI (`/cws/androidtv/`):**
  - Studio Dark & Light web setup interface for TLS pairing, live online/power/current-app status,
    and built-in remote key testing.
  - Per-box **Apps** launcher tiles plus optional pinned standalone **Activity** tiles (App Link
    URIs or ADB package/activity launches), with optional wake and Crestron Home room source
    switching.
  - Live per-box remote button remapping (Android key tap, long-press hold, ADB key event, or
    configured activity) with no reboot required.
- **Android TV Remote (`0.1.3`)** & **Cable Android TV (`0.3.4`):**
  - D-pad, select, back, home, menu, media, power on/off, HDMI routing, and automatic reconnect
    with backoff.
  - Live current-app (IME) tracking (`Track Current App (IME)`) with programmable events
    (`Current App Changed`, `Activity Started`, `Activity Stopped`).
  - Optional ADB support (`Enable ADB`) for launching/scanning installed apps and sending ADB key
    events (including Guide and Last on cable boxes).
  - **Cable Android TV** is listed under **Google → Cable Android TV** (tested on a TELUS TV box,
    `TELUSTV-24S`).

Full installation, pairing, and troubleshooting steps are in the
[README](https://github.com/dumpdog/android-tv-crestron-home-driver#installation-from-github-releases).
Not affiliated with Google, TELUS, or Crestron.
