# GitHub Traffic Tray

Windows tray tool. Once a day it collects the traffic data of all repositories of a GitHub account (default: `unikum-sol`, changeable)
(clones, unique cloners, views, unique visitors, top referrers, popular paths) and stores it permanently on the local machine.

## Building
1. Requirement: .NET 10 **SDK** (a runtime alone is not sufficient). Check with: `dotnet --list-sdks`
2. Double-click `build.bat`
3. Output: `publish\GitHubTrafficTray.exe` (single file; the .NET 10 Desktop Runtime is required to run it)

## Creating a release (GitHub Actions)
1. Increase `<Version>` in `GitHubTrafficTray.csproj` (e.g. `1.4`) and push to `main`
2. GitHub → **Actions** → **Release** → **Run workflow** (branch `main`)
   - optional: description and "Nur als Entwurf anlegen" (create as draft only)
3. The workflow builds on Windows and creates the release: title `GitHub Traffic Tray V<Version>`,
   tag `GitHubTrafficTrayV<Version>`, file always `GitHubTrafficTray.exe` (without version, so it is easy to replace;
   the SHA-256 is in the description).
   If the tag already exists, it stops.

## Creating the token (fine-grained)
GitHub → Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token
- **Resource owner:** the tracked account (default `unikum-sol`)
- **Repository access:** *All repositories*, so that new repositories are picked up automatically
  (with *Only select repositories* the tool only sees the selected repositories)
- **Repository permissions → Administration:** *Read-only* (Metadata: Read-only is set automatically)
- If the account is an organization, it must allow fine-grained tokens or approve the token.

The token is requested on the first start. With the **"Token merken"** (remember token) checkbox (checked by default) it is
stored encrypted with Windows DPAPI. Only your Windows user account on this PC can decrypt it.
On later starts (e.g. via autostart) the stored token is checked and used without asking.
If it is invalid (401) or cannot be checked (e.g. no network), the token dialog appears with the stored token pre-filled.
Without the checkbox the token is only kept in memory and a previously stored token is deleted.
Each account has its own stored token.

## Usage
- **Left-click** the tray icon: open the overview
- **Right-click**: detailed status, error list, "Jetzt abrufen" (fetch now), "Webserver" (web server), "Konto ändern …" (change account), "Gespeicherten Token löschen" (delete stored token), "Beenden" (exit)
- **X** in the window: the window is only hidden, the program keeps running in the tray
- **"Täglicher Abruf um"** (daily fetch at): selectable from 01:00 to 23:00 (default 08:00)
- **"Alles außer den letzten 30 Tagen löschen"** (delete everything except the last 30 days): removes older daily values and referrer/path snapshots (asks for confirmation first)
- **"Konto ändern …"** (change account; top of the overview or right-click menu): track a different GitHub account (user or organization).
  Steps: enter the name → confirmation → token of the new account (a stored one is checked and used without a dialog,
  otherwise the token dialog appears). Only then are **all stored traffic data deleted** and the new account's data
  fetched right away. If you cancel, nothing changes. Not possible while a fetch is running.

## Web server (local network)
The overview can also be shown in a browser on the local network, e.g. on a smartphone.
- Turn on: right-click the tray icon → **Webserver → Aktiv** (active; off by default, the setting is saved)
- Change the port: **Webserver → Port …** (default **44000**)
- Open: `http://<PC name or IP>:44000/`. The exact address is shown in the right-click menu under "Webserver: läuft – …" (running).
- When it is turned on for the first time, Windows asks whether the program may be reachable on the network. Allow it for "Private networks" on a home network.
  This permission applies to the path and file name of the exe. With a new exe (e.g. a different name) Windows asks again.
- **"Jetzt abrufen"** (fetch now) starts a fetch. Afterwards the button is locked for 5 minutes (also after a fetch started in the program).
- Deleting and settings are not possible via the web. There is no password protection:
  anyone on the local network who knows the address can view the data (including private repositories).
- JSON API: `GET /api/data` returns `Status` (fetch status) and `Data` (all stored data, same structure as `traffic-data.json`).
  `POST /api/fetch` with header `X-GitHubTrafficTray: 1` starts a fetch (response 202; 409 if one is already running; 429 while locked).
- The page refreshes itself every minute, every 3 seconds while a fetch is running.

## Behavior
- Data is fetched once a day at the configured hour. If the PC is not running at that time, the fetch is performed after the program starts.
- If the scheduled fetch fails, it is retried after 30 minutes.
- GitHub always returns the last 14 days. Daily values are stored per date (UTC) and updated on every fetch.
  Older days are kept permanently. If fetching fails for a few days (fewer than 14), no data is lost.
- GitHub only provides top referrers and popular paths as a 14-day total and only the top 10, with no daily values.
  The tool stores one snapshot per fetch day. For the selected time range it adds up snapshots 14 days apart
  (the most recent one, the one 14 days before, and so on), so nothing is counted twice. Counting is done in
  14-day blocks: 14 days = 1 block, 30 days = 2 (28 days), 90 days = 6, 365 days = 26, whole period = all.
  The heading shows the period actually counted. If a fetch is missing on a day, the next older snapshot in the same
  block is used; some days are then missing. Unique values are added up.
- New repositories are added automatically on the next fetch. Deleted or renamed repositories keep their data and are marked as "nicht mehr gefunden" (no longer found).
- Unique values: for a single repository with "Letzte 14 Tage" (last 14 days), the heading shows the actual 14-day value from GitHub.
  In all other cases it is the sum of the daily unique values, i.e. not a count of distinct people.

## Data location
`%LOCALAPPDATA%\GitHubTrafficTray\`
- `traffic-data.json` – all collected data
- `settings.json` – account, fetch hour, last fetch, web server on/off and port
- `token-<account>.bin` – stored token per account (DPAPI-encrypted), only if "Token merken" was checked.
  A `token.bin` from V1.2/V1.3 is automatically taken over as the token of `unikum-sol`.
