# GNSS Master → local TCP → AgOpenWeb

This second integration reads the receiver's NMEA stream rather than Android's
mock location. GNSS Master owns USB and delivers corrections to the ZED-F9P;
AgOpenWeb receives position and receiver status over a **receive-only TCP client**
connected to `127.0.0.1` on the same device. It does not implement direct USB access.

Implementation is in Shared and registered on Android, Desktop and iOS. On Android,
the existing foreground backend owns its lifetime. Android location permission
is not required for this TCP input. The separate mock-location input still requests
that permission, but denial does not prevent TCP reception.

## Receiver/output setup (after security review and authorized testing)

1. Connect the ZED-F9P to GNSS Master and configure its corrections as usual.
2. Configure the receiver's connected output interface to send **GGA and RMC at the
   same navigation rate**, preferably 10 Hz if supported by the receiver's selected
   constellation/firmware configuration. GP and GN talkers are supported, as are
   GL/GA/GB. Both sentences must carry the same UTC epoch.
3. Enable the receiver's **high-precision NMEA mode** (`CFG-NMEA-HIGHPREC`) to avoid
   truncating coordinates at the receiver. u-blox documents that compatibility mode
   and the 82-character limit must be disabled with this setting. AgOpenWeb accepts
   sentences up to 256 bytes. It never rounds coordinate decimals before guidance.
4. In GNSS Master, set **Data Output → TCP Server** and select an unused port, for
   example `10110`. This is an example, not an assumption about GNSS Master's default.
5. In AgOpenWeb → **Network IO → Local receiver TCP**, enter that port, enable
   **Use local TCP GPS**, and select **Apply GPS source**. The browser must hold
   control; autosteer must be off and displayed speed at most 0.5 km/h. The setting
   persists in AppSettings independently of vehicle profiles.
6. Check the TCP status, rate and receiver delay, and the GPS card's **TCP NMEA**
   source, **RTK Fixed / RTK Float**, satellites, HDOP and correction age.

Keep the tablet's clock synchronized to UTC. Fixes more than one second old or
more than 250 ms in the future relative to the tablet are rejected. The displayed
receiver delay includes clock error; it is not a measurement of radio/USB latency
alone. An incorrect tablet clock can prevent reception.

## Data and behavior

- GGA supplies full-decimal coordinates, mean-sea-level altitude, fix quality,
  satellites, HDOP and correction age. RMC supplies dated UTC, validity, speed and
  course. Only pairs from the same epoch are published. No speed is reused from an
  earlier epoch. RMC knots are converted to m/s.
- Fix quality 4 means RTK fixed; 5 means RTK float. The quality validator now orders
  these categories correctly: a float does not satisfy a fixed-only requirement.
  Quality 6–8 (estimated/manual/simulator) is not accepted as a live receiver fix.
  Explicit RMC fixed/float indicators that contradict GGA invalidate the epoch.
- A missing GGA correction age remains unknown (`NaN`, displayed as `—`), not zero.
  The existing maximum-age check can only evaluate a reported age; a receiver's
  fixed status does not establish an independently verified correction age.
- Checksums are mandatory. Partial/multiple TCP reads are framed correctly;
  pending epochs, sentence size, read chunks and traffic rate are bounded. UBX and
  RTCM frames are skipped by their framing lengths. **UBX-only input is not decoded**:
  enable NMEA GGA/RMC on the receiver. This path does not send receiver configuration.
- TCP is explicitly exclusive. While selected, network NMEA, mock locations and SIM
  cannot drive the pipeline, including during disconnect/reconnect. Selecting TCP
  stops SIM. Returning to the previous sources requires disabling TCP explicitly.
- A no-fix report invalidates the source without moving the vehicle to empty/zero
  coordinates. A disconnected peer is retried after two seconds. Connection and
  read attempts time out after three seconds; half-epochs are cleared on reconnect.
  The last accepted UTC timestamp is retained across reconnects to prevent replay
  of a previously received epoch.
- The shared 300 ms GPS freshness indicator and existing debounced GPS-loss action
  remain in use. At 1 Hz the indicator will go stale between fixes: configure the
  receiver for guidance rate. No synthetic fixes keep the connection green.
- RTK fixed → float reaches the existing RTK-loss alarm and configured stop action.
  The code does not change the user's alarm/stop preferences or auto-engage steering.
- Course is direction of travel, not an IMU/dual-antenna heading. NMEA GGA/RMC cannot
  replace missing roll/IMU or dual-heading hardware in a PC installation.

## Security boundary

Disabled by default. Destination is hard-coded to IPv4 loopback; no hostname/DNS,
remote IP, credentials, outbound receiver commands, new listener or new dependency
is added. Ports below 1024 and AgOpenWeb's own port 5174 are rejected. The app opens
one receive session, bounds input at 256 KiB per second, and cancels replaced sessions
before accepting their publications. A checksum detects corruption, not forgery.

Loopback does not authenticate GNSS Master: another local app listening on the chosen
port can supply data. Also, GNSS Master's documentation allows remote clients to its
TCP server; using `127.0.0.1` as our destination does **not** restrict its listener.
Check its bind/firewall behavior and keep the device off untrusted networks during
initial isolated validation. The existing AgOpenWeb HTTP/WebSocket and UDP security
findings in [ANDROID_SECURITY_REVIEW.md](ANDROID_SECURITY_REVIEW.md) still apply.
Control ownership on the new settings command is not operator authentication.

## Validation status

On 2026-10-10, after the supply-chain review and explicit authorization to compile,
the Android debug APK built successfully (zero errors) with verified Microsoft
OpenJDK 17.0.20.1. Its v1/v2/v3 signatures and archive integrity were verified.
**68 targeted GPS tests passed**, including in-process TCP reconnect tests. They ran
on the Mac, not on Android hardware. See [ANDROID_TEST_BUILD.md](ANDROID_TEST_BUILD.md).

The executed tests cover fragmented/reordered/coalesced messages, high-precision coordinates,
checksum failures, malformed dates/coordinates, stale/future/duplicate epochs,
midnight, binary payload isolation, fixed/float/void fixes, source exclusion,
and local TCP disconnect/reconnect. The configuration-persistence tests are written
but were not part of this isolated test run.
`LoopbackIntegration` tests create an in-process local peer only, never real hardware.

Before claiming PC-equivalent guidance performance, validate the actual tablet and
receiver at rest, then in a controlled environment with steering/sections disconnected:
compare coordinates against the receiver output, inspect measured rate/delay, remove
corrections to observe fixed→float→GPS, stop GNSS Master, switch apps and suspend/resume
the tablet. Keep receiver, antenna, base/reference frame and corrections identical
for a meaningful comparison.

References:
- [GNSS Master TCP Server output](https://docs.gnssmaster.com/#tcp-server)
- [u-blox ZED-F9P interface description, NMEA and configuration](https://cdn.sparkfun.com/assets/learn_tutorials/8/5/6/ZED-F9P_UBX_NMEA_and_RTCM_protocols.pdf)
