# OnvifLib

<p align="center">
  <img src="docs/images/onviflib-banner.jpg" alt="OnvifLib — ONVIF Device Manager alternative" width="100%">
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/OnvifLib"><img src="https://img.shields.io/nuget/v/OnvifLib.svg?style=flat-square&label=NuGet" alt="NuGet"></a>
  <a href="https://www.nuget.org/packages/OnvifLib"><img src="https://img.shields.io/nuget/dt/OnvifLib.svg?style=flat-square" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg?style=flat-square" alt="MIT"></a>
  <a href="https://github.com/treealarm/OnvifLib/releases"><img src="https://img.shields.io/github/v/release/treealarm/OnvifLib?filter=gui-*&style=flat-square&label=GUI%20release" alt="GUI release"></a>
  <a href="https://github.com/sponsors/treealarm"><img src="https://img.shields.io/badge/sponsor-%E2%99%A5-ea4aaa?style=flat-square&logo=githubsponsors&logoColor=white" alt="Sponsor"></a>
</p>

**OnvifLib** is a modern .NET 10 library for ONVIF IP cameras — discovery, PTZ, media URIs, events, analytics, Profile G, and Device I/O.

**OnvifLib.Gui** is the desktop companion: a cross-platform **ONVIF Device Manager alternative** for Windows and Linux, with live **H.264 / HEVC** playback (bundled ffmpeg), multi-camera tabs, and a full service test bench.

<p align="center">
  <a href="https://github.com/treealarm/OnvifLib/releases"><b>Download GUI</b></a>
  ·
  <a href="samples/OnvifLib.Gui"><b>GUI docs</b></a>
  ·
  <a href="https://www.nuget.org/packages/OnvifLib"><b>NuGet</b></a>
</p>

---

## Why OnvifLib.Gui

Classic [ONVIF Device Manager](https://sourceforge.net/projects/onvifdm/) is Windows-only and often stalls on modern codecs. This stack is different:

| | ODM | OnvifLib.Gui |
|---|---|---|
| Platforms | Windows | **Windows + Linux** |
| Live video | Limited (HEVC often missing) | **H.264 / HEVC** via ffmpeg |
| Install | Aging installer | **WiX MSI**, **Snap**, portable zip |
| Profiles | Weak G/M on many builds | Profile G archive + Profile M / analytics |
| Stack | Legacy player era | .NET 10 + Avalonia |

Windows: prefer the MSI from [Releases](https://github.com/treealarm/OnvifLib/releases) (Program Files, no Mark-of-the-Web). Linux: `sudo snap install onviflib-gui` ([Snap Store](https://snapcraft.io/onviflib-gui)); the zip on Releases is the portable variant. "Remember password" in the snap needs `sudo snap connect onviflib-gui:password-manager-service` until auto-connect is approved. After winget merges: `winget install treealarm.OnvifLib.Gui`.

---

## Library features

- Device discovery (WS-Discovery) and device information; GetCapabilities fallback for ONVIF 1.x/2.0 cameras  
- Device administration: users, date/time mode and time zone, network interfaces, DNS, NTP, hostname, protocols, gateway, discovery scopes  
- Media profiles, RTSP / snapshot URIs, video source configurations and OSD  
- PTZ continuous, relative, absolute, presets, home position, nodes and auxiliary commands  
- Imaging: picture, day/night (IR cut), exposure, white balance, WDR, BLC, focus configuration and focus moves  
- Events (PullPoint): topic list, topic filters, synchronization point  
- Analytics (ver20) and metadata configuration (Profile M)  
- Profile G: search (recordings and events), replay, recordings, tracks and recording jobs  
- Geolocation: where the camera says it is, with each optional coordinate kept absent rather than zero  
- Device I/O: relays and digital inputs, and their live state from `Device/Trigger` property events  
- WS-Security UsernameToken  
- Target: **.NET 10**

---

## Install (library)

```bash
dotnet add package OnvifLib
```

---

## Quick start

```csharp
using OnvifLib;

// Create returns immediately and discovers the camera's services in the background.
var camera = Camera.Create("camera.example.test", 443, "admin", "your-camera-password",
    xaddr: "https://camera.example.test/onvif/device_service");
await camera.InitTask;

// A null service list means unreachable or unauthorized — Create itself never throws.
if (await camera.GetServicesAsync() is null)
    throw new InvalidOperationException("could not reach the camera");

var info = await camera.GetDeviceInformationAsync();
Console.WriteLine($"{info.Manufacturer} {info.Model}, firmware {info.FirmwareVersion}");

// Every Get*Service() returns null when the camera does not offer that service.
if (await camera.GetMediaService() is { } media)
{
    foreach (var profile in media.GetProfiles())
    {
        var uri = await media.GetStreamUri(profile.Token);
        Console.WriteLine($"{profile.Name} {profile.Width}x{profile.Height} {profile.Encoding} → {uri}");
    }

    // Snapshot bytes, or null (the failure is logged rather than thrown).
    if (await media.GetImage() is { } image)
        await File.WriteAllBytesAsync("snapshot.jpg", image.Data);
}

if (await camera.GetPtzService() is { } ptz)
{
    var profile = (await camera.GetProfiles())!.First();
    await ptz.ContinuousMoveAsync(profile.Token, panTiltX: 0.5f, panTiltY: 0f);
    await Task.Delay(500);
    await ptz.StopAsync(profile.Token);
}
```

The `xaddr` scheme selects the SOAP transport. For HTTPS, the address must match the
camera's TLS certificate and the client must trust it. Without an `xaddr`,
the library uses HTTP. Anonymous access, HTTP Digest and WS-Security UsernameToken work with
the default settings. Basic authentication is available by default over HTTPS.

If a legacy camera requires HTTP Basic and cannot use HTTPS, enable it when connecting to
that camera. Anyone who can observe this connection can recover the password.

```csharp
var camera = Camera.Create("192.168.1.64", 80, "admin", "your-camera-password", allowPlaintextBasic: true);
```

This permits plaintext Basic for SOAP requests to the selected HTTP host and port, including
service and event pull-point paths there. IP range scans keep plaintext Basic disabled.

For authenticated PTZ, imaging, events and other non-media SOAP services, the advertised
address must match the selected camera's scheme, host and port or an explicitly approved
origin. Each event subscription address is checked too. For installations with a separate
event server, approve its origin before requesting the service.

```csharp
camera.SoapCredentials.ApproveOrigin(new Uri("https://events.example.test:8443"));
var events = await camera.GetEventService();
```

SOAP and media approvals are independent. In the desktop app, use **Media & service access…**.
In the probe, repeat `--soap-origin` for each additional service origin.

Stream URIs come back as the camera reported them. Before passing the camera login to a player,
check `camera.MediaCredentials.AllowsStream(uri)` with the parsed destination. By default, the
camera host can receive stream credentials on the standard RTSP(S) port or its configured service
port. A camera configured with HTTPS requires explicit approval for plain RTSP.

For a separate media server, approve each exact scheme, host and port before connecting. For example,
this allows authenticated snapshots and playback on two specific relay ports:

```csharp
var policy = new MediaCredentialPolicy(Camera.CreateUrl("192.168.1.64", 80));
policy.ApproveOrigin(new Uri("https://media.example.test:8443"));
policy.ApproveOrigin(new Uri("rtsp://media.example.test:8554"));
var camera = Camera.Create("192.168.1.64", 80, "admin", "secret", 15, null, null, policy);
```

`media.GetImage()` applies this policy to the snapshot URL and every HTTP redirect. For a
camera-supplied snapshot URL that you fetch yourself, pass the policy to
`MediaService.DownloadImageAsync(url, camera.User, camera.Password, camera.MediaCredentials, logger: null)`.
The overload without a policy treats the initial URL as a destination you explicitly chose.
Snapshot downloads accept up to 16 MiB. For larger responses, `DownloadImageAsync` throws
`HttpRequestException` and `GetImage()` logs the failure and returns `null`.

To find cameras rather than address one directly:

```csharp
var result = await WsDiscovery.ProbeAsync(TimeSpan.FromSeconds(4), CancellationToken.None);

// ScanOk distinguishes "scanned, found nothing" from "could not scan at all".
if (!result.ScanOk)
    Console.WriteLine("no interface could join the multicast group — check the firewall");

foreach (var device in result.Devices)
    Console.WriteLine($"{device.Name} at {device.Ip}:{device.Port}");
```

### Geolocation

`GetGeoLocationAsync` reports where the camera says it is on the Earth. The ONVIF schema makes each
coordinate optional, and the library keeps that: a value the camera did not send is `null`, not `0`.

```csharp
foreach (var place in await camera.GetGeoLocationAsync())
    Console.WriteLine($"{place.Entity} {place.Token}: " +
                      $"{place.Location?.Latitude}, {place.Location?.Longitude} at {place.Location?.ElevationMeters} m");

// Move a fixed camera. A vehicle-mounted one refuses (ActionNotSupported) — its place is the
// vehicle's, and GetGeoLocationAsync reports it.
await camera.SetGeoLocationAsync(new OnvifLocationEntity(
    "Device", "cam1", new OnvifGeoLocation(38.9923, -76.9378, 12.5)));
```

### Live relay and input state

ONVIF has no getter for the live state of a relay output or a digital input: it travels as
`Device/Trigger` property events. `DeviceIoStateWatcher` opens a topic-filtered pull point, keeps a
snapshot, and raises `StateChanged`. Subscribing replays the current state as `Initialized`, so the
snapshot is filled without waiting for anything to move.

```csharp
if (await camera.GetEventService() is { } events)
{
    // The watcher takes the event service's subscription over — give it one nothing else uses.
    await using var io = await DeviceIoStateWatcher.CreateAsync(events);

    await Task.Delay(1000);   // the Initialized snapshot arrives with the first pull

    if (io.TryGetState(DeviceIoKind.Relay, "relay1", out var relay))
        Console.WriteLine($"relay1 energised: {relay.LogicalState}, contact closed: {relay.ContactClosed}");
    if (io.TryGetState(DeviceIoKind.DigitalInput, "input1", out var input))
        Console.WriteLine($"input1: {input.LogicalState}");
}
```

---

## Samples

| | |
|---|---|
| [**OnvifLib.Probe**](samples/OnvifLib.Probe) | Console harness over the public API — OK/FAIL/SKIP, exit code, optional `--allow-writes`. |
| [**OnvifLib.Gui**](samples/OnvifLib.Gui) | Desktop ODM alternative: discovery, live video, PTZ, imaging, events, analytics, Profile G, Device I/O, SOAP log. [Releases](https://github.com/treealarm/OnvifLib/releases) · [WiX setup](samples/OnvifLib.Gui.Setup). |

```bash
dotnet run --project samples/OnvifLib.Probe -- --discovery
dotnet run --project samples/OnvifLib.Gui
```

In VS Code, press **F5** and pick a configuration. In Visual Studio, set either sample as startup.

> **Note:** do not enable trimming or NativeAOT in a consuming application.
> `System.ServiceModel.*` builds channels, serializers and proxies by reflection with no trim
> annotations — a trimmed build launches and then fails on the first SOAP call.

## Running tests

Run `dotnet test OnvifLib.sln --configuration Release` with the .NET 10 SDK.
If VSTest reports a missing `VSTEST_ARTIFACTS_DIRECTORY` in a sandbox or container,
give the SDK a writable base directory before starting the command. The SDK creates
a private subdirectory for each run. [Microsoft’s VSTest guidance](https://learn.microsoft.com/en-us/dotnet/core/compatibility/containers/11/vstest-artifacts-base-directory)

```powershell
$env:VSTEST_ARTIFACTS_BASE_DIRECTORY = [IO.Path]::GetTempPath()
dotnet test OnvifLib.sln --configuration Release
```

```bash
VSTEST_ARTIFACTS_BASE_DIRECTORY=/tmp dotnet test OnvifLib.sln --configuration Release
```

## Releasing the library

A push to `main` only builds. To publish to nuget.org, bump `<Version>` in
`OnvifLib.csproj`, commit, and push a tag naming it:

```bash
git tag v1.2.2 && git push origin v1.2.2
```

The release fails if the tag and `<Version>` disagree, or if that version is already on
nuget.org. The GUI is released separately, by `gui-*` tags.
