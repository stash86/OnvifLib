# OnvifLib security review

Reviewed commit `8eb740eaa89bf3e2d81d9385ce85232dd69f9f52` on December 10, 2026.

The source review found no evidence of a deliberate backdoor. At the reviewed commit, the most urgent risks were sending a camera password to the wrong device and writing past a native bitmap buffer when video playback restarted. Fixes are recorded under FIND-001 through FIND-013.

## Highest priority findings

### FIND-001 Discovery copies passwords to newly discovered devices

**Fixed after the reviewed commit.** New WS-Discovery entries start with empty credentials and Remember disabled. Rediscovery preserves the device’s own login. Selecting a result from an explicit credentialed range scan uses the account associated with that result or the device’s existing login. Older settings do not record how credentials were entered. Review any previously discovered entries that may already contain a copied password. [Regression coverage](tests/OnvifLib.Tests/DiscoveryCredentialTests.cs)

The GUI copies the current camera editor’s credentials into each new discovery result. Selecting a result starts authentication immediately. When nothing is selected, the GUI selects the first result automatically. If the editor holds an existing camera’s password, an unrelated LAN device that requests Basic authentication can receive it. Create newly discovered entries with empty credentials and **Remember password** off. Associate credentials with the device the user approves. [Discovery handling](samples/OnvifLib.Gui/ViewModels/DeviceListViewModel.cs#L348) · [Selection and automatic connection](samples/OnvifLib.Gui/ViewModels/DeviceListViewModel.cs#L91)

### FIND-002 Camera supplied URLs can send credentials to another host

**Fixed after the reviewed commit.** Snapshots and thumbnails check the destination before each request, including redirects. Live video, replay, external playback and copying a stream URI check the originating camera’s policy before adding its login. Operators can approve a separate media server for one camera by scheme, host and port under **Media & service access…**. [Snapshot tests](tests/OnvifLib.Tests/SnapshotCredentialTests.cs) · [Playback tests](tests/OnvifLib.Tests/RtspCredentialTests.cs) · [Approval tests](tests/OnvifLib.Tests/DeviceMediaAccessTests.cs)

The snapshot downloader uses the camera’s credentials at the URL supplied in its response. The video player likewise inserts the camera’s credentials into an advertised stream URL without checking who owns the destination. Automatic thumbnails and default live playback reach these paths. A modified camera response can direct authentication to a separate server. Restrict credential reuse to approved destinations and protocols, with explicit authorization for installations that use a separate media server. [Snapshot request](ServicesImp/MediaService.cs#L317) · [HTTP credentials](ServicesImp/MediaService.cs#L287) · [Live playback](samples/OnvifLib.Gui/ViewModels/MainWindowViewModel.cs#L242)

### FIND-003 Switching cameras during replay can mix their credentials

**Fixed after the reviewed commit.** Archive playback uses the login and media policy of the session that requested the replay URL. Switching cameras, disconnecting, or shutting down invalidates a pending lookup before it can update the displayed URI or start the player. Returning to the same camera requires a fresh lookup. [Replay regression tests](tests/OnvifLib.Tests/ReplaySessionTests.cs)

The GUI requests a replay URL from camera A. When that asynchronous request finishes, it takes credentials from whichever camera is then selected. Switching to camera B during the lookup can send B’s password to A, even when both devices return legitimate URLs. Capture the originating session and discard the result if that session changes before playback starts. [Replay lookup and playback](samples/OnvifLib.Gui/ViewModels/RecordingViewModel.cs#L303) · [Credential selection](samples/OnvifLib.Gui/ViewModels/MediaViewModel.cs#L262)

### FIND-004 Restarting playback can write past the native bitmap

**Fixed after the reviewed commit.** Each decoder run owns its frame dimensions and pending UI callbacks. Stopping or replacing a run discards late frames, even if the next run uses the same dimensions. Before writing pixels, the player verifies the packed BGRA byte count against the locked bitmap’s dimensions, format and row stride. [Playback restart tests](tests/OnvifLib.Tests/VideoPlaybackTests.cs) · [Bitmap copy tests](tests/OnvifLib.Tests/VideoFrameCopyTests.cs)

At the reviewed commit, the previous frame reader could still publish a larger frame after playback restarted at a smaller resolution. The GUI paired those bytes with the new dimensions and copied the old frame’s full length into the smaller native allocation for a tightly packed bitmap. The race was traced in source. [Original frame delivery](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/samples/OnvifLib.Gui/Infrastructure/FfmpegVideoSource.cs#L297) · [Original bitmap copy](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/samples/OnvifLib.Gui/ViewModels/VideoPlayerViewModel.cs#L230)

### FIND-005 Debug SOAP logs can expose plaintext account passwords

**Fixed after the reviewed commit.** The SOAP inspector redacts password fields, WS-Security headers and credentials in URLs before sending a capture to the logger. It strips URL query strings and fragments, and reports SOAP faults by code so a camera cannot echo a submitted password in the fault reason or detail. The GUI's **Copy all** and **Save** actions use the same redacted entries. [SOAP capture tests](tests/OnvifLib.Tests/SoapLogRedactionTests.cs) · [URL tests](tests/OnvifLib.Tests/DiagnosticUrlTests.cs) · [Account error tests](tests/OnvifLib.Tests/AccountOperationLoggingTests.cs)

At the reviewed commit, creating a camera user or changing its password with Debug capture enabled recorded the new password in the log. If you shared a log from an affected build after either operation, rotate the password it contained. [Original SOAP inspector](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/Behaviour/CustomMessageInspector.cs#L44) · [Log export](samples/OnvifLib.Gui/Views/LogView.axaml.cs)

## Other findings

### FIND-006 SOAP uses an HTTP-only transport

**Fixed after the reviewed commit.** SOAP uses the transport specified by each endpoint URL, including advertised services and event pull points. Basic authentication over HTTP requires an explicit opt-in for the selected HTTP host and port, even if a previous connection used Basic there. [Connection examples](README.md#quick-start) · [SOAP transport tests](tests/OnvifLib.Tests/SoapTransportTests.cs)

At the reviewed commit, the library accepted HTTPS addresses but constructed an HTTP binding, preventing TLS connections. On HTTP, an authentication challenge could trigger a Basic retry and expose the reusable camera password to a network observer. [Original binding construction](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/CustomBindingProvider.cs#L98) · [Original authentication retry](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/Camera.cs#L486)

### FIND-007 Automatic thumbnails can exhaust client memory

**Fixed after the reviewed commit.** The downloader enforces a 16 MiB limit as it reads and skips HTTP error and redirect bodies. The GUI checks the image dimensions before decoding thumbnails or previews. Each side may be at most 8,192 pixels and the image may contain at most 33,554,432 pixels. [Download tests](tests/OnvifLib.Tests/SnapshotCredentialTests.cs) · [Image dimension tests](tests/OnvifLib.Tests/SnapshotBitmapTests.cs)

At the reviewed commit, an oversized response or an image that expanded to a large bitmap could exhaust memory during automatic thumbnail polling, even with the Snapshot tab closed. [Original downloader](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/ServicesImp/MediaService.cs#L295) · [Original thumbnail decoder](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/samples/OnvifLib.Gui/ViewModels/DeviceListViewModel.cs#L510)

### FIND-008 The CLI can save a non-image as a snapshot

**Fixed after the reviewed commit.** With `--save-snapshot`, the probe checks the source dimensions and decodes the snapshot pixels before creating a file. It selects a fixed extension for the detected raster format. A valid JPEG is saved as `.jpeg` even when the camera sends an incorrect or missing MIME type. [Snapshot writer](samples/OnvifLib.Probe/SnapshotFile.cs) · [Regression tests](tests/OnvifLib.Tests/SnapshotFileTests.cs)

At the reviewed commit, the camera's `Content-Type` supplied the filename extension. A non-image response could be saved with an executable extension and later launched by the user. [Original snapshot file write](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/samples/OnvifLib.Probe/Steps/MediaSteps.cs#L175)

### FIND-009 Removing the last remembered camera can preserve its password

**Fixed after the reviewed commit.** Removing a camera saves the updated device list immediately. Removing the last camera also clears its connection defaults and turns off **Remember password**. If another camera remains, the defaults come from the newly selected camera. A failed save is reported in the device list. [Device removal](samples/OnvifLib.Gui/ViewModels/DeviceListViewModel.cs) · [Regression tests](tests/OnvifLib.Tests/DeviceRemovalTests.cs)

At the reviewed commit, removing the final camera left its credentials in the editor. Closing the app could then save its password as an encrypted connection default and restore it on the next launch. [Original removal](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/samples/OnvifLib.Gui/ViewModels/DeviceListViewModel.cs#L318) · [Clearing older saved defaults](PRIVACY.md#local-storage-and-deletion)

### FIND-010 The pinned FFmpeg build predates an RTSP security fix

**Fixed after the reviewed commit.** Windows and Linux builds pin the static LGPL archives for FFmpeg `n8.1.3-1018-g945159fc5b` by SHA-256. This revision includes the 8.1 branch backport for CVE-2026-135705. Windows publish and MSI builds also check the executable’s SHA-256 before reusing it and replace stale copies from the verified archive. [Upstream fix ancestry](https://github.com/FFmpeg/FFmpeg/compare/e600aca961e1837708236a48e1815f9801cb2c3f...945159fc5b) · [Release pins](.github/workflows/release-gui.yml#L79) · [Windows pins](samples/OnvifLib.Gui/ffmpeg.props) · [Packaging tests](tests/bundle-ffmpeg.ps1)

At the reviewed commit, packages used FFmpeg commit `46d899d7a0`, which could read past a buffer and crash playback while opening an H.264 camera stream. Local Windows builds also reused any existing `ffmpeg.exe` in the publish directory. [Original release pins](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/.github/workflows/release-gui.yml#L80) · [CVE record](https://security-tracker.debian.org/tracker/CVE-2026-135705)

### FIND-011 A manual release can publish binaries from the wrong commit

**Fixed after the reviewed commit.** The release workflow resolves the existing tag to a commit before building. The ZIP, MSI and Snap jobs check out that commit, and the ZIPs use its FFmpeg archive pins. Both publishers verify the remote tag again immediately before publishing. A manual branch build with an empty tag produces workflow artifacts only. [Release workflow](.github/workflows/release-gui.yml) · [Offline regression tests](tests/release-gui.sh)

At the reviewed commit, the selected workflow ref supplied the source while a separate input named the release tag. [Original workflow](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/.github/workflows/release-gui.yml#L38)

### FIND-012 The manual release tag is inserted directly into shell code

**Fixed with FIND-011.** The resolver receives the manual tag through an environment variable, validates the fully qualified Git ref and uses it as a quoted argument. At the reviewed commit, three release steps interpolated the free-text tag directly into shell scripts. [Resolver](.github/workflows/release-gui.yml#L33) · [Original release script](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/.github/workflows/release-gui.yml#L133)

### FIND-013 SOAP authentication reuses nonces across requests

**Fixed after the reviewed commit.** Every outgoing SOAP UsernameToken gets a fresh 20-byte cryptographic nonce and a timestamp based on the camera's clock. The nonce, timestamp and password digest stay together when WCF buffers or serializes the same request again. Typed clients and the raw Device I/O fallback use the same send path. [Client factory](OnvifClientFactory.cs) · [Regression tests](tests/OnvifLib.Tests/UsernameTokenTests.cs)

At the reviewed commit, clients reused the cached token's nonce across requests. Cameras enforcing replay protection could reject subsequent legitimate calls. [Original header serialization](https://github.com/treealarm/OnvifLib/blob/8eb740eaa89bf3e2d81d9385ce85232dd69f9f52/Security/DigestSecurityHeader.cs#L45) · [WS-Security UsernameToken profile](https://docs.oasis-open.org/wss-m/wss/v1.1.1/os/wss-UsernameTokenProfile-v1.1.1-os.html)

## Validation scope

The static review covered the tracked source, generated service clients, scripts, installer configuration, and release workflows. The repository contained no tracked `.exe` or `.dll` files. The review did not execute repository code, contact cameras, compare published binaries with source, or verify the full transitive dependency graph.
