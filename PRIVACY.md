# Privacy policy — OnvifLib.Gui

Applies to **OnvifLib.Gui**, the desktop ONVIF camera manager published from this repository
(GitHub Releases, the WiX MSI, the winget package `treealarm.OnvifLib.Gui` and the snap
`onviflib-gui`), and to the **OnvifLib** .NET library it is built on.

Last updated December 12, 2026.

## Summary

- OnvifLib.Gui has **no telemetry, no analytics, no crash reporting, no accounts and no update
  check**. The developers never receive any data from the app.
- The app contacts cameras and their advertised service and media addresses. You can approve
  separate SOAP and media servers to receive a camera’s login. [Network communication](#network-communication)
- Everything it keeps is stored **locally, on your computer, under your user profile**. Camera
  passwords are kept only if you ask for it, and then only in encrypted form.

## What the app handles

| Data | Where it comes from | What happens to it |
|---|---|---|
| Camera addresses (IP, port, ONVIF service URL), display names | You type them in, or WS-Discovery finds them on your local network | Held in memory while the app runs; saved to `settings.json` so the device list survives a restart |
| Camera usernames | You type them in | Held in memory; saved to `settings.json` with the device list |
| Camera passwords | You type them in | Used for ONVIF service authentication and authorized media destinations. Written to settings **only if you tick "Remember password"**, and then **encrypted** |
| Additional approved SOAP and media servers | You enter them under **Media & service access…** | Separate lists of schemes, hosts and ports are saved with that camera in `settings.json` |
| Permission to use HTTP Basic for SOAP | You enable **Allow unencrypted SOAP password (HTTP Basic)** for a camera | Saved with the camera in `settings.json`. Changing its service origin clears the permission |
| Live video | RTSP stream from the camera | Decoded in memory for display. **Never recorded or written to disk** |
| Snapshots (JPEG) | The camera's snapshot URL | Shown in the window. Written to disk only when you click **Save…** on the Snapshot tab and choose a file |
| Archived recordings (ONVIF Profile G) | The camera or NVR | Search results and replay are streamed and displayed only. **Nothing is downloaded or copied** to your computer |
| Events and analytics (motion, rules, metadata) | The camera's event and analytics services | Displayed in memory while the app runs. **Not stored** |
| SOAP log | The app's own requests and the camera's replies | The Log tab keeps redacted captures in memory. **Copy all** copies the log to the clipboard. **Save…** writes it to a file you choose |
| App preferences (theme, video size, ffmpeg path, timeout) | Your choices | Saved to `settings.json` |

## Camera passwords

The app uses a camera’s login for ONVIF SOAP requests through WS-Security or HTTP authentication.
Enter the camera’s full HTTPS service URL in **XAddr** to protect SOAP traffic with TLS.
For a legacy camera that requires Basic authentication over HTTP, enabling **Allow unencrypted
SOAP password (HTTP Basic)** lets the app send a reusable password to that camera’s HTTP host
and port. Anyone observing the connection can recover it. The setting is off by default.

Before opening a non-media SOAP service or event pull point with your login, the app checks
the advertised scheme, host and port against the camera’s origin and its approved SOAP servers.

For snapshots it supplies the login only at the camera’s configured HTTP(S) origin or a media
origin you approved for that camera. It checks each redirect and blocks redirects from HTTPS to HTTP.
Other HTTP(S) destinations may receive an anonymous request, including any signature in the image URL.

For live video and replay, the app can add the login on the camera host’s standard RTSP(S) port or
its configured service port. A camera configured with HTTPS needs explicit approval for plain RTSP.
You can approve a separate scheme, host and port under **Media & service access…**. If a camera issues a
stream URL with its own embedded credentials, the player can use those credentials.

SOAP captures remove account passwords and WS-Security credentials before they enter the log.
HTTP(S) and RTSP(S) addresses in those captures omit embedded credentials, query strings and
fragments. Logs can still identify cameras, account names and network paths. Older log files
may contain plaintext passwords from account creation or password changes.

**If you do not tick "Remember password"** (the default), the password exists only in memory and
is gone when the app closes.

**If you tick "Remember password"**, the password is encrypted before it is written to
`settings.json`. It is never written in clear text:

- **Windows:** encrypted with the Windows Data Protection API (DPAPI), current-user scope. Only
  your Windows account on the same computer can decrypt it.
- **Linux:** encrypted with AES-256-GCM. The key is random, is created on first use and is stored in
  your desktop keyring (Secret Service — GNOME Keyring, KWallet and similar), which the app reaches
  over the session D-Bus. Nothing extra needs to be installed. In the snap, the keyring is
  reachable only after `sudo snap connect onviflib-gui:password-manager-service`; until then the
  option is disabled.
- **If no such secure store is available** (for example in a session without a keyring daemon), the
  "Remember password" option is disabled and passwords are never saved.

Versions up to and including 1.2.0 saved remembered passwords in clear text. Newer versions
encrypt any such password, or remove it if encryption is not available, and rewrite the file the
first time they start.

Please be aware of the following limits, which come from how cameras work rather than from the app:

- Many cameras accept only plain `http://` and `rtsp://`. Credentials sent with HTTP Basic
  authentication, and video, then cross the network unencrypted. Use HTTPS on the camera where it is
  supported.
- To play video, the app starts `ffmpeg` (or, if you choose, VLC / mpv / ffplay) with the
  RTSP address, including any stream credentials, as a command-line argument. Other programs
  running under your account, and administrators of your computer, can see the command lines of
  running processes.
- **Copy URI** on the Media tab puts the full playback address, including any credentials or
  signed query parameters it contains, on the clipboard.

## Local storage and deletion

| What | Location |
|---|---|
| Settings and device list | Windows: `%APPDATA%\OnvifLib.Gui\settings.json` · Linux: `~/.config/OnvifLib.Gui/settings.json` · Linux snap: `~/snap/onviflib-gui/current/.config/OnvifLib.Gui/settings.json` |
| ffmpeg downloaded by versions up to 1.3.1 (only if you used their **Download ffmpeg** button) | Windows: `%LOCALAPPDATA%\OnvifLib.Gui\ffmpeg\` · Linux: `~/.local/share/OnvifLib.Gui/ffmpeg/` · Linux snap: `~/snap/onviflib-gui/current/.local/share/OnvifLib.Gui/ffmpeg/` |
| Linux keyring entry | Secret Service item labelled "OnvifLib.Gui settings encryption key" |
| Saved snapshots and logs | Only where you chose to save them |

To delete your data:

- **One camera.** Select it and click **Remove**. The app saves the updated device list immediately.
  Removing the last camera also clears the connection fields and turns off **Remember password**.
  If the save fails, the device list shows a warning and the earlier settings may still be on disk.
- **A camera removed in an older version.** If the list is empty but the connection fields still
  show the old camera, clear the address, username and password, untick **Remember password**, and
  close the app to save the cleared defaults.
- **One remembered password:** untick **Remember password** for that camera.
- **Everything:** close the app and delete the `OnvifLib.Gui` folder(s) listed above. On Linux,
  also remove the keyring entry listed above with your keyring manager (Passwords and Keys,
  KWalletManager) or with `secret-tool clear service OnvifLib.Gui key settings-encryption`.

Uninstalling the app (MSI, winget, or deleting the portable folder) removes the program but, like
most Windows and Linux desktop apps, leaves your per-user settings in place. Delete them as above.
`sudo snap remove onviflib-gui` also removes `~/snap/onviflib-gui/`, but snapd keeps a snapshot of
it for 31 days unless you add `--purge`; the keyring entry stays either way.

## Network communication

The app makes these connections, and no others:

1. **WS-Discovery** — when you click **Discover**, a UDP multicast probe on port 3702 is sent to
   your local network, and cameras reply.
2. **Cameras you add or discover** — ONVIF SOAP over HTTP/HTTPS, RTSP video, and JPEG snapshots,
   sent to the address you entered or the camera advertised. Events are fetched by polling
   (pull-point); the app does not open a listening port.

**Does data leave the local network?** It can. If a camera or a service or media address it returns
is reachable over the internet or a VPN, traffic to that address crosses those networks. Versions up to 1.3.1
also had an optional **Download ffmpeg** button that fetched ffmpeg from `github.com`; it was removed
because every package already includes ffmpeg.

## The OnvifLib library

The library does what the application asks: it sends SOAP and HTTP requests to the camera
addresses and credentials its caller supplies. It stores nothing on disk, and it has no
telemetry and makes no network connections of its own.

## Children

The app is a tool for managing IP cameras and is not directed at children.

## Changes

Changes to this policy are made in this file and can be seen in its
[commit history](https://github.com/treealarm/OnvifLib/commits/main/PRIVACY.md).

## Contact

Questions or concerns: open an issue at <https://github.com/treealarm/OnvifLib/issues>.

Security problems, such as a password leak: please report them privately as described in
[SECURITY.md](SECURITY.md), not in a public issue.
