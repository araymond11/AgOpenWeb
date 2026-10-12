# Android external location (GNSS Master)

For the receiver's actual RTK fixed/float status and NMEA metadata, use the second
integration documented in [GNSS_MASTER_TCP.md](GNSS_MASTER_TCP.md). It bypasses mock
location and explicitly excludes this input while local TCP is selected.

The Android head can consume positions published by an external receiver through
Android's mock-location API. No USB driver or NMEA-to-UDP bridge is needed in
AgOpenWeb for this path. GNSS Master continues to own the receiver and corrections.

Security review: see [ANDROID_SECURITY_REVIEW.md](ANDROID_SECURITY_REVIEW.md).
The mock-location flag does not authenticate GNSS Master or a particular receiver.
The app trusts whichever mock-location provider the operator selected in Android.
The existing LAN server and GPS UDP input are not authenticated; this feature
does not make those network interfaces secure.

## Setup

1. Install an APK built with this feature.
2. In Android developer options, select GNSS Master as the mock location app.
3. Connect the receiver in GNSS Master and enable its mock-location output. Enable
   Android's system Location switch as well.
4. Open AgOpenWeb and grant **Precise location / While using the app**. If previously
   denied, enable it in Android Settings → Apps → AgOpenWeb → Permissions → Location,
   then return to AgOpenWeb. Approximate location alone is insufficient.
5. The GPS detail card shows `ANDROID MOCK ±… m` when a fresh external location is
   received. SIM switches off automatically. Coordinates come from the receiver;
   the app does not replay Android's last-known location.

Notification permission is independent of location permission. The existing host
service adds the `location` foreground-service type after permission is granted
while the Activity is visible. Reception continues when switching apps. After a
background process restart, reopen AgOpenWeb to resume location access; no
background-location permission is requested.

## Data and source selection

- Only mock locations are accepted. The tablet's internal GPS/network position is
  ignored, including when GNSS Master stops. GPS and passive providers are observed
  and duplicate, out-of-order, invalid and older-than-two-second fixes are rejected.
- Live NMEA input over the existing network path has priority. Android positions
  resume if NMEA has been silent for two seconds. The simulator cannot overwrite a
  live external fix, including its final stationary frame when stopping.
- Latitude, longitude, speed (m/s), course (degrees) and horizontal accuracy (metres)
  are retained. Course is not dual-antenna heading; the shared heading fusion still
  uses its normal single-antenna path. Mean-sea-level altitude is used on Android 14+
  only when the provider supplies it; otherwise altitude is unknown. Android's
  ellipsoidal altitude is not mislabeled as mean-sea-level altitude.
- Android Location does **not** establish RTK fixed/float, satellite count, HDOP or
  correction age. Fix quality is GPS (1), accuracy is separate from HDOP, and missing
  HDOP/correction age display as `—`. The configured minimum fix quality remains in
  force (the default RTK requirement is not bypassed). Use the NMEA network path if
  full receiver/RTK metadata is required.
- A requested 100 ms update interval does not force the receiver to deliver 10 Hz.
  The Android connection indicator tolerates a 1 Hz source and expires after 1.5 s
  without a new accepted location. No synthetic fixes are emitted between updates.

## Build

Requires .NET 10 with the Android workload, Android SDK and JDK:

```sh
dotnet build Platforms/AgOpenWeb.Android/AgOpenWeb.Android.csproj -p:DesktopOnly=true
```

`DesktopOnly=true` here disables the unrelated iOS target in shared projects on
macOS; it does not change the Android target. Install the generated signed APK.
An APK signed with a different key cannot update an existing installation in place;
back up fields/settings before replacing such an installation.

## Device acceptance checks

- Fresh install: precise grant starts reception; denial/approximate-only grant keeps
  network guidance usable. Grant later in Settings and return without restarting.
- Start GNSS Master before and after AgOpenWeb. Check receiver coordinates and the
  source/accuracy label. Toggle Android Location off/on and verify recovery.
- Start with SIM active; the first external fix stops SIM without a jump back to its
  default coordinates. SIM cannot be re-enabled while external fixes are live.
- Feed network NMEA concurrently; it wins. Stop NMEA; external positions resume.
- Stop GNSS Master; no internal-GPS fallback or cached-position replay occurs and
  the existing GPS-loss indication eventually appears. Restart it and verify recovery.
- Switch to GNSS Master or turn the screen off: reception continues. Exit AgOpenWeb:
  the listener is removed. Reopen: it registers once. After an OS process kill, reopen
  the Activity before expecting location reception.
- Exercise Android 12+ approximate/precise and Android 14+ foreground restrictions.
