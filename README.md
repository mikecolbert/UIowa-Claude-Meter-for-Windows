# Claude Meter

A small always-on-top Windows widget that shows how much of your Claude plan's usage limits you've used: the **5-hour session limit**, the **weekly limit**, and any per-model weekly limits. It shows the percentage used and when each limit resets.

It works with any Claude subscription that has these limits, including Pro, Max, Team, Enterprise, and Claude for Education. It runs as your normal Windows user, so **no admin rights are needed**.

```
┌───────────────────────────────────────┐
│ Claude · enterprise     updated 2:41 PM│
│ 5-hour session                    29% │
│ ███████░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░ │
│ resets in 3h 19m · Sat 11:39 PM        │
│ Weekly · all models                4% │
│ █░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░ │
│ resets in 3d 16h · Wed 1:00 PM         │
└───────────────────────────────────────┘
```

> **Not an official Anthropic tool.** Claude Meter reads the same usage endpoint that Claude Code's `/usage` command uses. That endpoint is undocumented, so a future change on Anthropic's side could break the meter.

## Download

Download **`ClaudeMeter.exe`** from the [latest release](https://github.com/mikecolbert/UIowa-Claude-Meter-for-Windows/releases/latest). That one file is all you need to run the meter.

| File | What it is |
|---|---|
| `ClaudeMeter.exe` | The app, attached to each [release](https://github.com/mikecolbert/UIowa-Claude-Meter-for-Windows/releases). |
| `ClaudeMeter.cs` | The full source code, if you want to review it or build it yourself. |
| `README.md` | This file. |
| `LICENSE` | MIT license. |

## Requirements

- Windows 10 or 11. The .NET Framework it uses comes with Windows, so there's nothing else to install.
- A Claude subscription that has usage limits.
- **Claude Code** (the command-line tool), installed and signed in with that account. The meter uses Claude Code's sign-in to read your usage. The Claude desktop app's sign-in doesn't count; you need the command-line tool.

## Install

### 1. Install Claude Code and sign in

Open PowerShell and run:

```powershell
irm https://claude.ai/install.ps1 | iex
```

This installs to `%USERPROFILE%\.local\bin`, so it doesn't need admin. If the installer warns that this folder **is not in your PATH**, add it to your user PATH. This also doesn't need admin:

```powershell
[Environment]::SetEnvironmentVariable("Path", [Environment]::GetEnvironmentVariable("Path","User") + ";$env:USERPROFILE\.local\bin", "User")
```

Close PowerShell, open a new window, and run:

```powershell
claude
```

When it asks how to log in, choose **Claude account with subscription**. Sign in in the browser window that opens, using your organization's sign-in if you have one, and click **Authorize**. Back in the terminal, type `/usage` to confirm you can see your limits, then `/exit` to quit.

### 2. Put the meter in a permanent folder

Copy `ClaudeMeter.exe` to a folder you can write to that won't move. The recommended location is:

```
%LOCALAPPDATA%\Programs\ClaudeMeter\
```

These commands create that folder and copy the .exe into it. Run them from the folder where you downloaded `ClaudeMeter.exe` (usually `Downloads`):

```powershell
New-Item -ItemType Directory -Force "$env:LOCALAPPDATA\Programs\ClaudeMeter" | Out-Null
Copy-Item .\ClaudeMeter.exe "$env:LOCALAPPDATA\Programs\ClaudeMeter\"
```

### 3. Run it

```powershell
& "$env:LOCALAPPDATA\Programs\ClaudeMeter\ClaudeMeter.exe"
```

Or double-click `ClaudeMeter.exe` in File Explorer.

The .exe isn't digitally signed, so the first time you run it Windows may show **"Windows protected your PC."** Click **More info → Run anyway**.

### 4. Start it at login (optional)

Right-click the meter, or its tray icon, and choose **Start at login**. Choose it again to turn it off.

This saves the .exe's current location, so do step 2 first. If you move the .exe later, turn **Start at login** off and back on.

## Using it

- **Window:** sits in the bottom-right corner, above the taskbar. Drag it anywhere and it remembers the position.
- **Tray icon:** shows your 5-hour percentage. Left-click it to hide or show the window, and hover over it for a summary.
- **Colors:** bars are green under 70%, amber at 70–89%, and red at 90% and above.
- **Updates:** the meter checks every 3 minutes, and **Refresh now** checks immediately.
- **Right-click menu:** Refresh now · Hide/Show meter · Start at login · Reset position · Exit.

## Troubleshooting

| Message | Fix |
|---|---|
| *Claude Code isn't signed in on this PC* | Install Claude Code and run `claude` to sign in (step 1). |
| *Couldn't renew the Claude Code sign-in automatically* / *Sign-in rejected* | The meter renews Claude Code's 8-hour sign-in by itself, but that only works while your Claude Code login is still valid (about 4 weeks). Run `claude` in a terminal and sign in again if asked. |
| *Usage endpoint returned HTTP …* | Anthropic may have changed the endpoint. Check for an updated version. |
| `claude` is "not recognized" | Claude Code's folder isn't on your PATH. See step 1, then open a new terminal. |
| The window is off-screen | Right-click the tray icon and choose **Reset position**. |

## Where things are stored

| What | Where |
|---|---|
| The app | Wherever you put it (recommended: `%LOCALAPPDATA%\Programs\ClaudeMeter\`) |
| Meter settings (position, hidden or shown) | `%APPDATA%\ClaudeMeter\config.txt` |
| Start-at-login entry | Registry: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ClaudeMeter` |
| Sign-in it reads (owned by Claude Code) | `%USERPROFILE%\.claude\.credentials.json` |

The meter never stores, changes, or sends your sign-in anywhere except to `api.anthropic.com`, to request your usage. When the sign-in has expired, the meter doesn't renew it itself: it runs Claude Code (`claude -p "/usage"`) in the background, and Claude Code renews it.

## Uninstall

1. If **Start at login** is on, right-click the meter and turn it off.
2. Right-click the meter and choose **Exit**.
3. Delete the app folder and the meter's settings:

```powershell
Remove-Item -Recurse "$env:LOCALAPPDATA\Programs\ClaudeMeter", "$env:APPDATA\ClaudeMeter"
```

## Build from source

The source is a single C# file. It builds with the C# compiler that ships with Windows, so you don't need Visual Studio or admin rights:

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:ClaudeMeter.exe /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ClaudeMeter.cs
```

## How it works

Every 3 minutes, Claude Meter:

1. Reads the access token from Claude Code's sign-in file, `%USERPROFILE%\.claude\.credentials.json`. If `CLAUDE_CONFIG_DIR` is set, it reads the file from that folder instead.
2. Calls `GET https://api.anthropic.com/api/oauth/usage` with that token. This is the same request Claude Code makes for `/usage`.
3. Shows each limit in the response (`five_hour`, `seven_day`, `seven_day_opus`, …) with its utilization and reset time.

It doesn't use claude.ai browser cookies. claude.ai answers apps like this one with a Cloudflare bot check, so the meter reads Claude Code's sign-in instead.

## License

Released under the [MIT License](LICENSE). "Claude" is a trademark of Anthropic; this project is not affiliated with or endorsed by Anthropic.
