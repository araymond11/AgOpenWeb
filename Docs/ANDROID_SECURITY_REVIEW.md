# Static security review: Android external location

**Update 2026-10-10:** the subsequent [supply-chain review](SUPPLY_CHAIN_REVIEW.md)
compares installed tools, NuGet payloads and embedded binaries against official
distributions and checks published advisories. It supersedes the outstanding
integrity checks listed in the preliminary review below. It found an authentic but
outdated/vulnerable JDK and an out-of-support SkiaSharp branch. No compilation or
application execution was performed during that follow-up.

Reviewed the Android location changes and their immediate network entry points.
This is a source review, not a security certification or a penetration test.
No application, test, downloaded SDK or installer was executed during this review.
The SDK had already been installed and compilation performed before the user's
instruction to pause execution for security review.

## Clarified review scope (2026-10-10)

The user clarified that the concern is malicious code in the cloned repository and
supply-chain compromise, not remote access on the tablet's private phone hotspot.
The network observations below remain documented but are not a user-imposed blocker
for this deployment. A private hotspot does not establish dependency integrity.

Initial read-only supply-chain triage found:

- Git remotes point to the user's fork and `AgOpenGPS-Official/AgOpenWeb`. The local
  HEAD is `bcaff635`, an ancestor of the locally cached `upstream/develop` reference
  (41 commits behind). This is a local ancestry check, not verification of GitHub's
  current contents or a cryptographic endorsement of the commit.
- The Android project, its five Shared project files and `Directory.Build.props`
  declare package/project references and build properties, without custom `Exec`,
  `UsingTask` or additional explicit imports. NuGet/SDK imports still execute build
  logic, including analyzers and source generators.
- The existing Android restore assets list `https://api.nuget.org/v3/index.json`
  as the package source. Cached generated imports name ILLink, SkiaSharp,
  Microsoft.Extensions and CommunityToolkit build assets. Signature files and
  SHA-512 metadata are present for cached packages; their presence alone is not
  cryptographic verification against a trusted publisher.
- Targeted searches in first-party Shared/Android source found no matches for the
  examined process-launch, dynamic assembly loading, shell-download, Base64 decode
  or JavaScript eval patterns. Vendored code and generated build outputs were
  excluded from that search. This is triage, not an exhaustive malware analysis.

No malicious behavior was identified in this limited examination. Outstanding
checks include package/tool authenticity, current dependency advisories, and the
provenance of bundled CanvasKit JavaScript/WASM and native libraries. No application,
compiler, package restore or tests were executed for this follow-up review.

## Network findings (existing code; informational for the stated deployment)

1. **Unauthenticated LAN access and control.** `SimpleWebServer.StartAsync` binds
   `IPAddress.Any` on TCP 5174. `ServeConnectionAsync` accepts HTTP and WebSocket
   requests without authentication. `WebSocketHub.HandleAsync` automatically
   acquires control for the first connected client. `ControlAuthority` coordinates
   clients and expires stale control; it does not authenticate an operator.
   A reachable untrusted client can read the published state, send unrestricted
   commands, and acquire actuation authority when free. An active holder prevents
   another client from acquiring control, but is not an authentication boundary.
2. **No WebSocket Origin validation or TLS.** `UpgradeWebSocketAsync` checks the
   handshake key but not the requesting page's Origin. A hostile page could attempt
   a connection to the reachable host; browser local-network and mixed-content
   restrictions affect exploitability and are not server-side protection. Network
   traffic is unencrypted. Authentication, explicit origin/host validation and a
   protected transport are needed before exposing remote control to untrusted peers.
3. **Unauthenticated GPS UDP.** `UdpCommunicationService` binds UDP 9999 and forwards
   incoming NMEA to `ProcessGpsBuffer` without cryptographic source authentication.
   Reachable peers can attempt to inject GPS data. This also matters for the new
   input: network NMEA takes priority over Android locations.

These findings predate the Android location patch and are not silently repaired
here: pairing/authentication and remote-access policy require coordinated changes
to all hosts and clients. Do not expose these ports to the Internet or treat an
ordinary shared LAN as a trusted control network. A future local-only mode must
also address UDP and browser-origin access; binding only HTTP to loopback is not
a complete fix.

## Android change review

- Added only coarse/fine location and the location foreground-service permission.
  No background-location, accessibility, device-administrator, package-install,
  shell, or root permission was introduced.
- `BackendService` remains non-exported. Listening starts after precise permission
  and a visible-Activity request, and the listener is removed on shutdown.
- The new adapter adds no HTTP endpoint, remote download, dynamic code execution,
  shell invocation or direct network upload. Positions enter the existing shared
  pipeline, so existing LAN streaming, diagnostics and configured NTRIP features
  can still expose or transmit them.
- The mock flag indicates a mock provider, **not** GNSS Master identity or receiver
  authenticity. The selected Android provider is a trust boundary. Its reported
  accuracy is also a claim, not proof of RTK or physical location.
- Coordinates and accuracy are validated; stale, duplicate, future-monotonic and
  non-mock samples are rejected. This review additionally bounded timestamps before
  subtraction and Unix-time conversion to prevent a malformed provider timestamp
  from throwing or poisoning the duplicate filter. This correction is not compiled
  or runtime-tested after the execution pause.
- No new NuGet package reference was introduced. This does not establish that the
  existing direct/transitive dependencies are vulnerability-free.

## Before executing again

The subsequent [local TCP integration](GNSS_MASTER_TCP.md) is opt-in, receive-only
and hard-coded to `127.0.0.1`. While it is selected, UDP NMEA cannot replace its fixes.
This narrows that input's attack surface but does not fix the existing web server
or authenticate the local GNSS Master process. GNSS Master's own listener may still
accept LAN clients. The TCP integration has not been compiled or executed.

- Review build imports, package build targets and the resolved dependency inventory;
  check current security advisories and verify downloaded tool integrity against
  trusted publisher metadata. An official HTTPS download alone is not a complete
  supply-chain audit. No complete dependency/advisory or tool-integrity audit was
  performed in this static review.
- Run initial validation in an isolated environment, without secrets, untrusted
  network access or connected steering/section-control hardware.
- Account for the documented network exposure in the chosen deployment. The user
  plans a private phone hotspot and does not require network hardening for this task.
  Tests and device validation remain outstanding; compilation alone does not prove
  cybersecurity or machinery safety.

References:
- [Android Location API](https://developer.android.com/reference/android/location/Location#isMock())
- [OWASP WebSocket Security](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html)
