# Windows x64 friend-test bundle (online runtime)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Distribution/Build-WindowsBundle.ps1
dotnet run --project tools/Distribution/Smoke/Smoke.csproj
```

The default preset source is `%APPDATA%\JwHapticMapper\config.json`; `-PresetPath` accepts another valid v2, v3, v4, v5 or v6 preset. Existing v2/v3/v4/v5 presets migrate to v6 in the Mapper. Fresh outputs go beneath `artifacts` without deleting existing builds. Agent hook installation remains an explicit preview/confirmation action in the Mapper; bundles never install hooks automatically.

The ZIP excludes .NET. Double-click `START-JwHaptic.cmd`, which invokes the included Windows PowerShell bootstrap. It detects the x64 .NET 8 core and desktop shared frameworks. If absent, it fetches the latest stable .NET 8 Desktop Runtime x64 EXE using Microsoft's HTTPS release metadata, verifies the SHA512 and Microsoft Authenticode signature, and starts the installer (`/install /passive /norestart`, UAC if needed). The temporary installer is removed afterward. Existing installations skip the network entirely. PowerShell execution policy is changed only for this bootstrap process.

After runtime setup, `Setup/Start-JwHaptic.exe` validates the bundle/preset, creates the config atomically only if none exists, checks plugin readiness, opens the included `.lplug4` with Logi's registered installer if needed, and starts `App/JwHapticMapper.exe`. Both EXEs are framework-dependent. Logi Options+/Plugin Service 6.4+ and MX Master 4 remain prerequisites. No proprietary installer or developer SDK tools are redistributed.

The separate PluginBuild project compiles unchanged sources without writing development `.link` files or reloading the local plugin. Package validation uses `logiplugintool verify`. The bundle includes preset, instructions, WPF-UI licenses, a hash manifest and ZIP SHA256 sidecar.

Bootstrap validation helpers (no installation):

```powershell
powershell -NoProfile -File tools/Distribution/Bootstrap.ps1 -CheckOnly
powershell -NoProfile -File tools/Distribution/Bootstrap.ps1 -DownloadOnly
```

`-DownloadOnly` validates an actual Microsoft installer then removes it without running it. `-FunctionsOnly` exposes the runtime detection helpers for isolated tests. Installer/UAC execution on a clean PC still requires physical testing; it is deliberately not forced on a development machine that already has the runtime.

Microsoft references: https://learn.microsoft.com/en-us/dotnet/core/install/windows and https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json
