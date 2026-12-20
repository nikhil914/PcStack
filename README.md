# DeskPanel

Wireless-only local desk panel and touch control deck. A Windows desktop agent, a native Android client, and a browser layout editor share one versioned JSON protocol. Traffic stays on the LAN or a personal VPN such as Tailscale. Pairing and daily use do not require USB, ADB, or Android Developer Options.

This repository is a clean-room implementation inspired by the desk-panel idea. It does not reuse PhoneBox sources.

## What you get

| Path | Role |
|---|---|
| `/protocol` | Versioned JSON Schema, OpenAPI, WebSocket events, examples, and contract tests |
| `/agent` | Desktop agent (.NET 10) with tray icon, loopback settings server, and LAN TLS server |
| `/editor` | Visual layout editor (TypeScript, Vite, React), served at `http://127.0.0.1:8765/editor` |
| `/android` | Native client (Kotlin, Jetpack Compose, min SDK 26) |

## Requirements

- Windows 10/11
- .NET SDK 10
- Node.js 22+
- JDK 17 or 21
- Android SDK with platform 37 and build-tools 36.x
- Phone and PC on the same Wi-Fi, or reachable over Tailscale

On this machine, `ANDROID_HOME` can be `%LOCALAPPDATA%\Android\Sdk`.

## Build

```powershell
.\scripts\build.ps1
.\scripts\test.ps1
.\scripts\publish-release.ps1
```

The release script builds the editor, publishes a self-contained Windows x64 agent, builds a signed release APK, and compiles the Inno Setup installer.

The release number lives in the `VERSION` file at the repository root. The agent, the installer and the phone app all read it, so bump it there only.

Outputs:

- Installer: `artifacts\installer\DeskPanel-Setup-<version>.exe`
- Self-contained agent: `artifacts\publish\win-x64\DeskPanel.Agent.exe`
- Phone app: `artifacts\android\app-release.apk`

The installer does not require a separate .NET runtime. It can add the Windows Firewall rule for port 8766, start DeskPanel when you sign in, and create a desktop shortcut. DeskPanel starts as your normal user, not as the installer's administrator. Uninstalling asks whether to also delete your settings, layout and paired phones.

### Signing the phone app

Release APKs are shrunk with R8 and signed with your own key. Create `android/keystore.properties` (it is git-ignored):

```properties
storeFile=../release.jks
storePassword=...
keyAlias=deskpanel
keyPassword=...
```

or set `DESKPANEL_KEYSTORE_FILE`, `DESKPANEL_KEYSTORE_PASSWORD`, `DESKPANEL_KEY_ALIAS` and `DESKPANEL_KEY_PASSWORD`. Without a key the release build falls back to the debug key and prints a warning. Keep the same key for every release, or phones cannot install the update over the old app.

### GitHub releases

Pushing a tag such as `v0.1.0` (it must match `VERSION`) runs the Release workflow on Ubuntu. It runs the tests, publishes the Windows agent as a zip, builds the APK and attaches both to a GitHub release. To sign that APK, add the repository secrets `DESKPANEL_KEYSTORE_BASE64` (the `.jks` file, base64-encoded), `DESKPANEL_KEYSTORE_PASSWORD`, `DESKPANEL_KEY_ALIAS` and `DESKPANEL_KEY_PASSWORD`. The Inno Setup installer still needs Windows, so build it locally with `publish-release.ps1`.

## Run the desktop agent

```powershell
dotnet run --project agent/src/DeskPanel.Agent
```

Or start the Release binary from its output folder so the copied schemas and default layout stay next to the executable.

On first launch the agent:

1. Creates a persistent ECDSA P-256 TLS certificate under `%LOCALAPPDATA%\DeskPanel`
2. Listens on `http://127.0.0.1:8765` for settings and the editor
3. Listens on `https://0.0.0.0:8766` for phones
4. Advertises `_deskpanel._tcp.local` over mDNS

Open [http://127.0.0.1:8765](http://127.0.0.1:8765).

If Windows Firewall blocks the phone, use **Add Windows Firewall rule for port 8766** on the settings page and approve the elevation prompt.

## Pair a phone

1. Install `android\app\build\outputs\apk\debug\app-debug.apk` on the phone. Sideloading is enough; Developer Options and ADB are not required.
2. Put the phone and PC on the same Wi-Fi.
3. Open DeskPanel on the phone.
4. Tap **Pair**. The camera stays closed until that tap.
5. Allow camera access and scan the QR code on the PC settings page. Use Torch if the desk is dim.
6. Confirm the same 6-digit code on the phone and on the PC settings page.
7. If the camera cannot scan, paste the QR payload or use **Paste from clipboard**.
8. After pairing, the dashboard shows connection status. **Settings > Forget this PC** clears the pairing.

The phone pins the agent certificate SHA-256 from the QR payload. A mismatched certificate is rejected before any bearer token is sent.

After pairing, the phone reconnects by device ID over mDNS when the PC changes IP. If discovery is blocked on your network, open **Settings** on the phone and enter the PC's address and port. The app does not scan the subnet.

The QR lists the PC's Wi-Fi and Ethernet addresses first, then Tailscale; Hyper-V, WSL, Docker and other virtual adapters are left out. The phone tries every listed address and keeps the one that answers.

The PC settings page lists paired phones. **Rename** changes the name shown there; **Revoke** disconnects the phone at once and removes its access. On the phone, **Settings > Forget this PC** clears the pairing so you can scan again, for example after reinstalling the agent.

## The phone dashboard

- Swipe left or right to change pages; the phone only asks the PC for the metrics on the page you are looking at.
- Tiles format values by kind (percent, bytes, speeds, temperatures, uptime), gauges show a bar, sparklines draw the recent history, and media, microphone and brightness tiles have their own controls.
- If a control fails on the PC, or the phone is offline, a short message says why.
- The layout's `theme` (`dark`, `light` or `auto`) and its `oled` block set the colours, pure black, pixel shift, idle dimming, the night clock and how long the screen stays on after the PC disconnects.
- The dashboard runs full screen; swipe from an edge to show the system bars.
- Updates come from installing a new build of the app; the in-app updater and its install permission were removed.

## Layout editor

Open [http://127.0.0.1:8765/editor](http://127.0.0.1:8765/editor).

![DeskPanel layout editor](docs/screenshots/editor.png)

The editor loads the shared 12×6 layout JSON, lets you add widgets, nudge them on the grid, switch Dark/Light/Auto theme, and save. Saving pushes the new layout to connected phones.

## Ports and security

| Port | Bind | Purpose |
|---|---|---|
| `8765` | `127.0.0.1` | Settings, pairing QR, layout editor, AI hooks |
| `8766` | `0.0.0.0` | Phone HTTPS and WebSocket with certificate pinning |

- No accounts, cloud relays, or telemetry
- Pairing QR contains a one-time token, never the long-lived bearer token. The token expires after 5 minutes and changes after every pairing attempt; only one phone can wait for confirmation at a time, and the settings page shows its name and code
- The loopback server only answers `Host: 127.0.0.1` or `localhost`, rejects writes from other sites' pages, and API writes must send `application/json`
- Phones connect only from private, link-local or Tailscale addresses; the firewall rule covers private networks only
- On Windows the agent certificate's private key is stored with DPAPI; the PC keeps only hashes of phone tokens, and the phone keeps its token encrypted with an Android Keystore key
- Phone actions send opaque `actionId` values only; command lines stay on the PC
- Collectors run only while a visible widget subscribes to their metrics
- AI approval hooks fail open if no phone has heartbeated in the last 5 seconds, or if the prompt times out
- The phone WebSocket is only served on the LAN port behind the phone's token, so a web page cannot open it through 127.0.0.1

## Useful local endpoints

```powershell
# Health
Invoke-RestMethod http://127.0.0.1:8765/api/v1/health

# Pairing QR payload
Invoke-RestMethod http://127.0.0.1:8765/api/v1/pair/qr

# Push a webhook tile from a local script
Invoke-RestMethod http://127.0.0.1:8765/api/v1/webhook/ci -Method Post -ContentType "application/json" -Body '{"tileValue":"green"}'
```

Webhook ids are 1 to 32 lowercase letters or digits, and the agent keeps up to 64 of them. A `webhook.tile` widget with `"config": { "webhookId": "ci" }` shows the latest value; phones get it as soon as the page opens and again on every post.

## PC controls

| Action | What it does on Windows |
| --- | --- |
| `media.playPause`, `media.next`, `media.previous` | Media keys, so whatever app owns the media session reacts |
| `volume.up`, `volume.down` | Volume keys, with the Windows volume flyout |
| `volume.mute`, `volume.set` | Default speaker mute (toggle, or `args.muted`) and level (`args.level` 0 to 1) |
| `mic.mute` | Default microphone mute (toggle, or `args.muted`) |
| `display.brightness`, `display.brightnessUp`, `display.brightnessDown` | Built-in display brightness through WMI (`args.brightness` 0 to 100 or `args.delta`) |

Metrics that go with them: `audio.volume`, `audio.muted`, `mic.muted`, `display.brightness`, and `media.session`, `media.playing`, `media.title`, `media.artist` from the Windows media session. Disks report `disk.percent` for the system drive plus `disk.<letter>.percent` for each fixed drive. Every action answers `ok: false` with a reason when the PC cannot do it, so the phone can say so.

## AI tool approvals on the phone

When a paired phone is connected, DeskPanel shows an AI coding tool's command on the phone with **Allow**, **Deny** and, for Claude Code and Cursor, **Always allow this exact command**. If no phone has sent a heartbeat in the last 5 seconds, or nobody answers within 30 seconds, the hook returns no decision and the tool shows its usual prompt. Only `allow`, `deny` and `alwaysAllow` count as answers; anything else is ignored. "Always allow" lasts until the agent restarts.

**Claude Code** sends its hook JSON straight to the agent. Add this to `~/.claude/settings.json` (or the project's `.claude/settings.json`):

```json
{
  "hooks": {
    "PreToolUse": [
      {
        "matcher": "Bash",
        "hooks": [
          { "type": "http", "url": "http://127.0.0.1:8765/api/v1/hooks/claude-code", "timeout": 35 }
        ]
      }
    ]
  }
}
```

Widen the matcher (for example `"Bash|Edit|Write"`) to approve file edits from the phone too.

**Cursor** runs a script. Copy `scripts/hooks/cursor-hook.ps1` somewhere stable and add to `~/.cursor/hooks.json`:

```json
{
  "version": 1,
  "hooks": {
    "beforeShellExecution": [
      { "command": "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\Tools\\DeskPanel\\cursor-hook.ps1" }
    ]
  }
}
```

**OpenCode** uses a plugin. Copy `scripts/hooks/opencode-deskpanel.js` to `.opencode/plugin/` in a project or to `~/.config/opencode/plugin/`.

## Windows notes

The PowerShell scripts set `NODE_OPTIONS=--use-system-ca` so Node can trust the local certificate store when antivirus software inspects TLS.

If Gradle cannot download packages, reuse the existing Gradle cache or point Java at the Windows root certificate store.

## Current limits

- Phone pairing starts from a Pair button; the camera scanner opens after that, with torch, scan feedback, paste and clipboard paste
- Brightness works on built-in laptop panels only; external monitors over DDC/CI are not supported yet
- Volume is the default speaker only; per-app volume (the `mixer.apps` widget) is not implemented yet
- The editor edits tile titles, size, position, pages and webhook ids; metric and action lists per tile still come from the palette presets
