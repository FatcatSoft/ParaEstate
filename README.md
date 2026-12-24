# ParaEstate — Multi-Property, Apartments & Mixed-Use Lots for Paralives

<p align="center">
  <a href="https://github.com/FatcatSoft/ParaEstate/releases/latest"><img src="https://img.shields.io/github/v/release/FatcatSoft/ParaEstate?style=for-the-badge&label=Download&color=2ea44f&logo=github&logoColor=white" alt="Latest Release"></a>
  <a href="https://github.com/FatcatSoft/ParaEstate/releases"><img src="https://img.shields.io/github/downloads/FatcatSoft/ParaEstate/total?style=for-the-badge&label=Downloads&color=2ea44f&logo=github&logoColor=white" alt="Total Downloads"></a>
  <a href="https://github.com/FatcatSoft/ParaEstate/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/FatcatSoft/ParaEstate/ci.yml?style=for-the-badge&label=CI&logo=githubactions&logoColor=white" alt="CI Status"></a>
  <a href="https://store.steampowered.com/app/1118520/Paralives/"><img src="https://img.shields.io/badge/Paralives-0.1.10b.20685-1b2838?style=for-the-badge&logo=steam&logoColor=white" alt="Target Paralives Version"></a>
  <img src="https://img.shields.io/badge/BepInEx-5.x-0b7285?style=for-the-badge" alt="BepInEx 5">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue?style=for-the-badge" alt="License: GPL-3.0"></a>
  <a href="https://ko-fi.com/fatcatsoft"><img src="https://img.shields.io/badge/Ko--fi-Support%20Me-FF5E5B?style=for-the-badge&logo=kofi&logoColor=white" alt="Support on Ko-fi"></a>
</p>

**ParaEstate** is an open-source **BepInEx 5** mod for **Paralives** that lets you divide any single lot into **multiple independent property units** — residential apartments, shared common areas, and commercial venues — complete with ownership, privacy, room darkening, rental leases, Build Mode protections, and Steam Workshop blueprint support.

> **Save-safe by design:** ParaEstate never modifies Paralives' native `.lot` or `.household` files. You can try it on existing saves and remove it at any time without corrupting your game.

---

## Screenshots

| Native Lot Info Panel | Build Mode Property Unit Divider |
| :---: | :---: |
| ![Native Lot Info Panel](assets/screenshots/lot-info-panel.png)<br>*Inspect apartments, ownership, leases, and common areas directly from Town View.* | ![Build Mode Property Unit Divider](assets/screenshots/build-property-divider.png)<br>*Divide any lot into units with 3D room outlines and one-click floor assignment.* |

| Property & Lease Management | Inaccessible Room Darkening |
| :---: | :---: |
| ![Property & Lease Management](assets/screenshots/property-lease-management.png)<br>*Manage owned lots, set rent & deposits, check required amenities, and lease to NPCs.* | ![Inaccessible Room Darkening](assets/screenshots/room-darkening-blackout.png)<br>*Locked neighbor apartments smoothly black out while shared hallways and doors stay visible.* |

<details>
<summary><strong>Main Menu Compatibility & Update Status Card</strong></summary>

![Main Menu Status Card](assets/screenshots/main-menu-status.png)
*Non-intrusive corner widget confirming game build compatibility and update status on startup.*

</details>

---

## Key Features

- **Multi-Unit Lots (Apartments, Condos & Rowhouses):** Split any lot into **Common Areas** (Public lobbies/courtyards or Residents-Only hallways/stairwells), **Residential Units** (private apartments), and **Commercial Units** (shops, cafés, offices, and rabbit-hole workplaces).
- **Mixed-Use Buildings:** Run a café, shop, or company on the ground floor with private apartments upstairs — each unit has its own schedule, access rules, and lot type.
- **Privacy, Guests & Access Control:** Residents and visitors automatically respect unit boundaries. Knock/visit neighbors via apartment doors, invite guests into common hallways and apartments, and keep NPCs out of private spaces they don't belong to.
- **Inaccessible Room Darkening:** Closed indoor rooms you don't have access to smoothly darken in Live Mode (configurable between **Full Blackout** for maximum clarity and FPS, **Silhouette**, or **Off**), hiding interior furniture, lights, sunbeams, and NPCs inside locked neighbor apartments.
- **Smart Build Mode Protections:** Owners and tenants can decorate and renovate inside their own apartment without accidentally deleting shared structural walls, neighboring units, or common areas. Side-aware wall rules let you paint/decorate your side of a shared wall while blocking structural demolition unless you own both sides.
- **Real Estate & Rental Leases:** Buy, sell, or rent out units to NPC households with configurable billing cycles, security deposits, rent fairness evaluation, periodic rent collection, overdue warnings, and automatic evictions.
- **Native In-Game UI:** Integrated directly into Paralives' **Build Mode** (Property Divider tool), **Lot Info** panel, and **Property Management** modal — plus an optional **Debug/Sandbox Unit Editor** (`F8`).
- **Steam Workshop & Library Blueprints:** Saving a multi-unit lot to your Library or uploading it to Steam Workshop embeds a compact `ParaEstateBlueprint` tag in `.lot.meta`. Downloading and placing it automatically restores all units (even when moved or rotated) and is **100% harmless for vanilla players**.
- **Early Access Safe Mode & Update Checker:** Separates core and optional Harmony patches — if a Paralives update breaks a core hook, ParaEstate automatically enters **Safe Mode** (unpatching itself to protect your saves) and shows a clear notice on the main menu.
- **Localization:** Available in **English** and **Italian** (follows your game language; community translations welcome!).

---

## Requirements

- **Paralives** (Steam — Windows, macOS, or Linux / Steam Deck)
- **[BepInEx 5.x](https://github.com/BepInEx/BepInEx/releases)** for your OS (`win_x64`, `macos_x64`, or `linux_x64`) installed in your Paralives game folder
- *(Optional)* **[BepInEx ConfigurationManager](https://github.com/BepInEx/BepInEx.ConfigurationManager/releases)** to edit settings in-game with `F1`

---

## Installation

> The same **ParaEstate** `.zip` works on **Windows, macOS, and Linux / Steam Deck**.

1. Install **BepInEx 5** for your OS into your Paralives folder and launch the game once so BepInEx initializes:
   - **Windows:** extract `BepInEx_win_x64` into `<Paralives>` (typically `C:\Program Files (x86)\Steam\steamapps\common\Paralives`).
   - **macOS / Native Linux:** extract `BepInEx_macos_x64` or `BepInEx_linux_x64` into `<Paralives>` and set Steam Launch Options to `./run_bepinex.sh %command%`.
   - **Linux / Steam Deck (Proton):** extract `BepInEx_win_x64` into `<Paralives>` and set Steam Launch Options to `WINEDLLOVERRIDES="winhttp=n,b" %command%`.
2. Download the latest `ParaEstate-vX.Y.Z.zip` from **[GitHub Releases](https://github.com/FatcatSoft/ParaEstate/releases/latest)**.
3. Extract the `.zip` directly into your `<Paralives>` game folder so the layout looks like this:
   ```text
   <Paralives>/BepInEx/plugins/ParaEstate/
   ├── ParaEstate.dll
   ├── Assets/
   │   └── ParaEstate_icon.png
   ├── Localization/
   │   ├── en.json
   │   └── it.json
   ├── LICENSE
   └── README.md
   ```
4. Launch Paralives. A compact status card in the corner of the main menu confirms that ParaEstate loaded cleanly.

---

## Quick Start

1. **Divide a Lot (Build Mode):** Open Build Mode on any lot and click the **Units** button in the top-right Build bar to enable multi-property mode, create units (*Common*, *Residential*, *Commercial*), and assign rooms by clicking their 3D badges or floors.
2. **Buy, Sell & Rent (Town / Live Mode):** Click any multi-property lot to inspect its units in the **Lot Info** panel, buy or rent an apartment, set your **Primary Home**, or open the **Property Management** dashboard to list units for rent and accept NPC tenant applications.
3. **Visit Neighbors:** Click a neighbor's apartment door to **Visit** or **End Visit** — the apartment illuminates automatically while you're visiting.
4. **Debug / Sandbox Editor (`F8`):** Press `F8` at any time (configurable or disableable in settings) to open the advanced Unit Editor, toggle **Sandbox: Build Anywhere**, or export New Game lot presets.

---

## Configuration

Settings are stored in:
```text
<Paralives>/BepInEx/config/com.paraestate.mod.cfg
```
Edit the file with any text editor, or press **`F1`** in-game if you have **BepInEx ConfigurationManager** installed.

| Section | Option | Default | Description |
|---|---|---|---|
| `General` | `Enabled` | `true` | Enable or disable the entire mod (requires restart). |
| `Visuals` | `RoomDarkeningMode` | `FullBlackout` | How inaccessible indoor rooms are obscured: `FullBlackout` (pitch-black + hides interior furniture for best FPS), `Silhouette` (dark room with faint outlines), or `Off`. |
| `Visuals` | `SilhouetteDarkness` | `0.93` | Darkness intensity (`0.50`–`0.99`) when `RoomDarkeningMode` is set to `Silhouette`. |
| `Debug & Sandbox` | `EnableDebugEditor` | `true` | Enable/disable the `F8` Debug/Sandbox Unit Editor overlay. |
| `Debug & Sandbox` | `DebugEditorHotkey` | `F8` | Hotkey to toggle the Debug/Sandbox Unit Editor. |
| `Debug & Sandbox` | `VerboseLogging` | `false` | Log normally-suppressed defensive exceptions to BepInEx debug output for troubleshooting. |
| `New Game` | `EnableNewGamePresets` | `true` | Apply JSON lot presets from `Presets/` when starting a New Game (never alters existing saves). |
| `Economy & Leases` | `DefaultLeasePeriodDays` | `7` | Default rent billing cycle length (`1`–`30` in-game days). |
| `Economy & Leases` | `SuggestedRentWeeklyPercent` | `5.0` | Base suggested weekly rent as % of unit value (`0.5`–`50%`). |
| `Economy & Leases` | `MaxMissedPaymentsBeforeEviction` | `2` | Consecutive missed rent payments before automatic eviction (`1`–`10`). |
| `Updates` | `CheckForUpdates` | `true` | Check GitHub Releases asynchronously on startup for newer versions. |
| `Updates` | `ShowMainMenuStatus` | `true` | Show the compact ParaEstate status and update card in the corner of the main menu. |

---

## Safe Uninstallation

ParaEstate stores all multi-property data in separate JSON sidecar files outside Paralives' native save format:
- **Windows:** `%USERPROFILE%\AppData\LocalLow\Paralives\Paralives\ModData\ParaEstate\`
- **macOS:** `~/Library/Application Support/Paralives/Paralives/ModData/ParaEstate/`
- **Linux (native):** `~/.config/unity3d/Paralives/Paralives/ModData/ParaEstate/`

To uninstall safely at any time:
1. Delete `<Paralives>/BepInEx/plugins/ParaEstate/`.
2. *(Optional)* Delete the `ModData/ParaEstate/` folder above if you also want to remove saved unit layouts.
3. Your vanilla saves will continue to load normally.

---

## Troubleshooting & Bug Reports

If something doesn't work as expected:
1. Check the main menu status card to confirm ParaEstate isn't running in **Safe Mode** after a Paralives game update.
2. Open `<Paralives>/BepInEx/LogOutput.log` and search for `[ParaEstate]` (you can enable `VerboseLogging = true` in `com.paraestate.mod.cfg` for detailed diagnostics).
3. Open a **[GitHub Issue](https://github.com/FatcatSoft/ParaEstate/issues)** and include:
   - Your **ParaEstate version** and **Paralives build version**
   - Steps to reproduce the issue
   - Relevant lines from `BepInEx/LogOutput.log` (or attach the log file)

---

## FAQ

- **Will this break my existing saves?**
  No. Existing saves remain untouched until you explicitly enable multi-property mode on a lot. New Game presets only run when starting a brand-new game.
- **What happens when Paralives receives an Early Access update?**
  ParaEstate verifies all Harmony hooks on startup. If a game update changes a core method, ParaEstate enters **Safe Mode** (unpatching itself so your saves stay safe) and notifies you in-game.
- **Can I share my apartment buildings on Steam Workshop?**
  Yes! Save your lot to the Library and upload it normally. Players with ParaEstate get all units restored automatically; vanilla players can still place and play the lot without errors.
- **Is this compatible with other BepInEx mods?**
  ParaEstate uses non-destructive Harmony patches and sidecar JSON storage, so it is broadly compatible with UI, performance, and gameplay mods that don't override the same lot-ownership or build-permission hooks.

---

## Planned Features

- **Curated New Game Town Presets:** Ready-to-play multi-unit apartments and mixed-use buildings pre-configured on select town lots when starting a New Game (leaving existing saves untouched).
- **Commercial Leasing to Companies & Venues:** Rent out commercial units to in-game companies (tiered offices) or public venues (cafés, restaurants, gyms) with automatic furniture/equipment checklists and recurring commercial rent.

---

## Contributing & Translations

Pull requests are welcome! Especially for **new languages**:
1. Copy [`src/ParaEstate/Localization/en.json`](src/ParaEstate/Localization/en.json) to `<lang>.json` (for example `fr.json`, `de.json`, `es.json`, `pt.json`).
2. Translate the values while keeping all keys and `{0}`/`{1}` format placeholders intact.
3. Run `.\scripts\validate_repo.ps1` (also run automatically by GitHub Actions CI) to verify valid JSON syntax and 100% key parity with `en.json`.

<details>
<summary><strong>Building & Packaging from Source (Developers)</strong></summary>

Requires **.NET 8 SDK** and a local Paralives + BepInEx 5 installation:

```powershell
# Compile in Release (auto-deploys to your local BepInEx/plugins/ParaEstate folder)
dotnet build ParaEstate.sln -c Release

# Validate metadata/localization, build Release, and generate dist/ParaEstate-vX.Y.Z.zip
.\scripts\package_release.ps1
```

If Paralives is not installed in `C:\Program Files (x86)\Steam\steamapps\common\Paralives`, create a `LocalPaths.user.props` file in the repository root (already gitignored):

```xml
<Project>
  <PropertyGroup>
    <ParalivesDir>D:\SteamLibrary\steamapps\common\Paralives</ParalivesDir>
  </PropertyGroup>
</Project>
```

</details>

---

## Support

If you're enjoying **ParaEstate** and would like to support its ongoing development, consider buying me a coffee on Ko-fi — every contribution is greatly appreciated, though the mod will always remain free and open-source!

[![Support on Ko-fi](https://img.shields.io/badge/Ko--fi-Buy%20Me%20a%20Coffee-FF5E5B?style=for-the-badge&logo=kofi&logoColor=white)](https://ko-fi.com/fatcatsoft)

---

## License & Disclaimer

ParaEstate is free and open-source software licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](LICENSE) for details.

*ParaEstate is an unofficial, fan-made community mod and is not affiliated with, endorsed by, or sponsored by Paralives Studio.*

*Disclosure: AI-assisted development tools were used during the writing and refactoring of this mod's source code.*
