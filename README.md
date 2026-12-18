# highgardenHaptic: Haptic feedback for MX Master 4

English | [한국어](README.ko.md)

Choose how your Logitech MX Master 4 vibrates. highgardenHaptic is a Windows and macOS app that adds haptics to clicks and scrolling, and taps you through the mouse when Claude Code or Codex finishes or needs your approval.

- **Mouse input:** set a different haptic for clicks, the wheel, double-clicks, long presses, and drags.
- **Per-app profiles:** rules change with the app you are using, and mouse haptics can pause in fullscreen.
- **Agent alerts:** tell finished responses, questions, and approval requests from Claude Code and Codex apart by feel.
- **English and Korean:** switch instantly with the Eng/Kor toggle at the top of the window.
- **Reminders:** if an alert fires while you are away, you are reminded when you move the mouse again.

## Requirements

- Windows 10/11 x64, or macOS 11 or later (Apple silicon or Intel)
- Logitech MX Master 4
- [Logi Options+](https://www.logitech.com/software/logi-options-plus.html) (Logi Plugin Service 6.4 or later)

## Install

From the [latest release](../../releases/latest), download the plugin and the app for your computer.

### Windows

1. Double-click **`JwHaptic_1_0.lplug4`** to install the Logi plugin. It is required: it sends the haptics to the mouse.
2. Run **`highgardenHaptic_<version>_x64-setup.exe`** to install the app.
3. Open the app and check that **Home** shows Connected.

> The installer is not code-signed, so Windows may warn about an unknown publisher. To check that your download matches the original, compare it with `SHA256SUMS.txt` in the release.
>
> ```powershell
> Get-FileHash .\highgardenHaptic_*_x64-setup.exe -Algorithm SHA256
> ```

### macOS (beta)

> The macOS version has not been tested on a real Mac with an MX Master 4 yet. Please report problems in [Issues](../../issues).

1. Double-click **`JwHaptic_1_0.lplug4`** to install the Logi plugin.
2. Open **`highgardenHaptic_<version>_universal.dmg`** and move the app to Applications.
3. Open the app. It is not notarized by Apple, so macOS may block it the first time. If so, go to **System Settings → Privacy & Security** and click **Open Anyway**.
4. In the same place, allow `highgardenHaptic` under **Input Monitoring**, then reopen the app.

## Use

### Change mouse haptics

1. Try all 15 haptics in **Waveforms**.
2. Pick a haptic for each input in **Rules**, then save. You can also chain several into a sequence.
3. For different rules in one program, use **Rules → Add profile** and enter its process name, such as `Code.exe`.

Haptics for left click, right click, and the wheel are on by default.

### Get Claude Code / Codex alerts

1. In **Integrations**, click **Install hook** for your agent.
2. Review the preview and apply it. Your existing settings are backed up and other hooks are kept.
3. Start a new agent session. Codex may ask you to review and trust the hook in `/hooks`.
4. Click **Test** and check that you feel it.

### Turn off or quit

Closing the window keeps the app running in the tray (the menu bar on macOS). Use that menu to turn haptics on or off, or to **Quit**.

## Troubleshooting

| Problem | What to check |
|---|---|
| Not connected | Make sure Logi Options+ is running and the plugin is installed, then click **Settings → Reconnect**. |
| Not sure the plugin is running | Open `http://127.0.0.1:47800/health` in a browser. It should show `{"ok":true}`. |
| No agent alerts | Start a new session after installing the hook, then look for events in **Integrations → Diagnostics log**. |
| No haptics on click in macOS | Allow **Input Monitoring**, then reopen the app. |
| Haptics play twice | Quit the older C# app (JwHapticMapper) if it is also running. |

## Uninstall

1. Click **Remove hook** in **Integrations** first.
2. On Windows, remove `highgardenHaptic` from Installed apps. On macOS, delete it from Applications.
3. Remove the plugin in Logi Options+.

## Privacy

The app and plugin talk to each other only on your computer (`127.0.0.1`). Settings are stored here:

- Windows: `%APPDATA%\jwhaptic\JwHaptic\config\config.json`
- macOS: `~/Library/Application Support/dev.jwhaptic.JwHaptic/config.json`

## Development

| Folder | Contents |
|---|---|
| [`jwhaptic/`](jwhaptic/README.md) | The current app (Rust + Tauri), with build and test steps in its README (Korean) |
| `src/` | The Logi Options+ plugin (C#) |
| [`src/JwHapticMapper/`](JwHapticMapper.README.md) | The older app (C# WPF) |
| `docs/` | Behavior spec and test mapping (Korean) |

`JwHaptic` in the code, settings folder, and plugin file is the old name. It is kept so that existing settings and hooks keep working.

The macOS installer is made by running the `macOS build` workflow in GitHub Actions by hand.

Other programs can use the plugin's local HTTP API:

```powershell
curl.exe http://127.0.0.1:47800/waveforms
curl.exe http://127.0.0.1:47800/haptic/happy_alert
```

---

This is an unofficial project and is not affiliated with Logitech. Logitech, MX Master, and Logi Options+ are trademarks of Logitech.
