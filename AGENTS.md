# Running Crew: instructions for coding agents

**Goal:** get Crew built, installed and running on this Windows PC, connected to Relay, then hand the user the first-run settings. Do the steps in order and check each one before moving on. Stop and report if a check fails.

## Rules

- **Secrets stay with the user.** Never print, log, or write to files the Jira API token or the Relay key. The user types them into Crew's Settings.
- **Ask before admin or large installs.** Trusting the certificate needs an admin PowerShell: give the user the command, don't elevate yourself. Ask before installing the MSVC build tools (large).
- **Don't edit code to make an install pass.** Report the error instead.

## Steps

1. **Relay (required, first).**
   Check: `& "$env:LOCALAPPDATA\Relay\bin\relay.exe" --version` prints a version.
   If missing: clone https://github.com/arafeh94/relay and follow its README section **"Installing with a coding agent"** until `relay key list` works and at least one provider passes `relay test <name>`.

2. **Prerequisites.** All must pass:
   - `dotnet --list-sdks` shows `8.x`
   - `dotnet --list-runtimes` shows `Microsoft.WindowsDesktop.App 8.x`
   - `Get-AppxPackage Microsoft.WindowsAppRuntime.1.8` returns a package

   Install what's missing: `winget install Microsoft.DotNet.SDK.8`, `winget install Microsoft.DotNet.DesktopRuntime.8`, `winget install Microsoft.WindowsAppRuntime.1.8`.

3. **Clone and test.**
   ```powershell
   git clone https://github.com/arafeh94/Crew.git
   cd Crew
   dotnet test tests\Crew.Core.Tests
   ```
   Check: all tests pass.

4. **Signing certificate.**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\make-cert.ps1
   ```
   It prints an `Import-Certificate …` command. Ask the user to run it in an **admin** PowerShell and wait for them to confirm.

5. **Relay route and key.** Ask the user to run this in **their own** terminal (it prints Crew's Relay key once):
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\relay-route.ps1
   ```

6. **Build and install.**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install
   ```
   Check: it ends with `Installed.`

7. **Start and verify.**
   ```powershell
   Start-Process "shell:AppsFolder\$((Get-AppxPackage Crew).PackageFamilyName)!App"
   Invoke-RestMethod http://127.0.0.1:4792/api/health
   ```
   Check: the health call answers. Status `not-configured` is expected at this point.

8. **Hand over to the user.** Crew opens Settings in a tab. Tell them to:
   - **Jira:** enter their Atlassian email and API token (id.atlassian.com → Security → **Create API token**, not "with scopes") → **Test**.
   - **Team:** **Load team** → tick people → check the "in progress" status names.
   - **AI analysis:** paste the Relay key from step 5 → add models → **Test**.
   - **Save.** `/api/health` then reports `ok` after the next poll.

## If something fails

- Build or test errors: report the first error line.
- Crew won't start or misbehaves: read `crew.log` in `%LOCALAPPDATA%\Packages\Crew_<id>\LocalState` and report it.
- Update later: `git pull`, then step 6 again.

More detail: [README.md](README.md).
