# Install Crew

Crew is a Windows 11 app that watches your team's Jira: who is working on what, a toast for every change, and AI suggestions on what to follow up. This guide takes about 20–30 minutes.

> **Prefer to let an AI agent do it?** Open Claude Code (or a similar agent) in an empty folder and say:
> *"Install Crew by following https://github.com/arafeh94/Crew/blob/main/AGENTS.md"*.
> It will ask you for the few steps only you can do.

## What you need

- Windows 11
- A Jira Cloud account
- About 5 GB of free disk space (build tools)

## 1. Install the tools

Open **PowerShell** and run:

```powershell
winget install Git.Git
winget install Microsoft.DotNet.SDK.8
winget install Microsoft.DotNet.DesktopRuntime.8
winget install Microsoft.WindowsAppRuntime.1.8
winget install Rustlang.Rustup
winget install OpenJS.NodeJS.LTS
```

Close and reopen PowerShell afterwards so the new tools are found.

## 2. Install Relay (Crew's AI helper)

Crew needs **Relay** installed and running first. Relay runs AI models on your PC for Crew.

```powershell
git clone https://github.com/arafeh94/relay.git
cd relay
cargo build --release
.\target\release\relay.exe install
cd ..
```

If the build complains about `link.exe`, install the C++ build tools and try again:
`winget install Microsoft.VisualStudio.2022.BuildTools --override "--quiet --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"`

Then install at least one AI tool for Relay to use. The simplest:

```powershell
npm install -g opencode-ai
```

OpenCode's free models work without an account. More options are in [Relay's README](https://github.com/arafeh94/relay#requirements).

## 3. Get Crew

```powershell
git clone https://github.com/arafeh94/Crew.git
cd Crew
```

## 4. Create Crew's certificate

Windows only installs apps signed by a trusted certificate. Create one:

```powershell
powershell -ExecutionPolicy Bypass -File build\make-cert.ps1
```

It prints a command starting with `Import-Certificate`. Open **PowerShell as administrator** (right-click → Run as administrator), paste that command and run it. You only do this once.

## 5. Connect Crew to Relay

```powershell
powershell -ExecutionPolicy Bypass -File build\relay-route.ps1
```

It prints a key starting with `rk_`. **Copy it somewhere safe for a minute**: you'll paste it into Crew in step 7, and it's shown only once.

## 6. Build and install Crew

```powershell
powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install
```

Wait for `Installed.` Then open **Crew** from the Start menu.

## 7. Set up Crew

Crew opens on the **Settings** tab.

1. **Jira:** your Jira site, your Atlassian email, and an **API token**.
   To get one: https://id.atlassian.com/manage-profile/security/api-tokens → **Create API token** (not "with scopes") → copy it.
   Click **Test**. You should see *Connected as …*.
2. **Team:** click **Load team**, tick the people you want to watch.
3. **AI analysis:** paste the `rk_…` key from step 5, search and add a model (for example one marked *free*), click **Test**.
4. Click **Save**.

That's it. Crew lives in the system tray, starts with Windows, and shows your team's work within a minute.

## Updating

```powershell
cd Crew
git pull
powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install
```

## Something went wrong?

- **Jira says the token was rejected:** create a new token with plain **Create API token**, and check the email matches your Atlassian account.
- **No AI suggestions:** check Relay is running (`relay key list`) and that a model passes **Test** in Settings.
- **Crew won't start:** look at `crew.log` in `%LOCALAPPDATA%\Packages\Crew_…\LocalState`.

More details in the [README](README.md).
