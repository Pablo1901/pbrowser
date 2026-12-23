# PBrowser

PBrowser is a Chromium-based desktop web browser for Windows. It has a native WinUI 3 interface with Windows 11 Mica, a built-in password manager, and extension support through the WebView2 engine (Microsoft Edge / Chromium).

The UI is written in C# with WinUI 3 (no XAML files). The reusable browser logic is in `PBrowser.Core`, a platform-neutral .NET library with xUnit tests.

## Features

- **Tabs:** create, close, duplicate, reopen closed tab, middle-click (`wheel click`) close, tab context menu, and an Edge-style strip with flat inactive tabs, a rounded active tab chip, site favicons, an inline new-tab button, Ctrl+Tab and Ctrl+1..9. Drag a tab along the strip to reorder it. Drag a tab over another PBrowser window and release it to move it into that window's tab strip at the gap marked by a small insertion line; drag a tab over another window and back into this strip to cancel the move. Drag a tab out of the strip (down below it or sideways out of the window, not over another PBrowser window) and release it to open it in a new window at the pointer; when it was the only tab, the old window closes. The tab strip keeps its hit regions in step with the layout, so a newly opened or shifted tab answers clicks and wheel-click close at once. A click on a tab activates it on release when no drag started. New tabs animate in with Fluent entrance and reposition transitions.
- **Omnibox:** URL and search input, suggestions from history and bookmarks with the site's favicon, search engine selection, a clickable security lock icon, and a bookmark toggle. Typing keeps focus in the address bar while suggestions are open.
- **Built-in addresses:** `pbbrowser://newtab`, `pbbrowser://settings` (with an optional category, for example `/privacy` or `/onstartup`), `pbbrowser://flags`, `pbbrowser://history`, `pbbrowser://downloads`, `pbbrowser://bookmarks`, `pbbrowser://passwords`, and `pbbrowser://extensions`. The short forms `pbrowser://flags` and `://settings` work too. Suggestions recognize these addresses, and the address bar shows the built-in address of the Settings tab, the Flags tab, and the open hub page.
- **Navigation:** icon-only toolbar buttons (no background, only the icon), back, forward, reload/stop, home, full screen, zoom, print, find on page, and developer tools. Zoom is remembered for each site, so a site opens at the zoom you last used there.
- **Toolbar and sidebar customization:** open **Customize toolbar and sidebar** from the main menu or **Settings → Appearance → Toolbar and sidebar buttons**. Each optional button (New tab, Home, Bookmarks, History, Downloads, Passwords, Extensions, Settings) can be shown on the toolbar, in the sidebar, on both, or hidden. Pinned extensions add their own toolbar or sidebar buttons from the Extensions page. The sidebar can be shown or hidden, moved to the left or right side (the page keeps the remaining width), and holds pinned web apps (pin the current page or add a name and address; right-click a pinned app to remove it).
- **New tab page:** centered, responsive layout (quick links use 4 columns on a wide window and switch to 2 or 1 columns when the page is narrow; text wraps instead of being cut off), a persistent search box that keeps focus while typing, quick links, and recent history. Quick links and recent history show the site's real favicon (falling back to a letter tile). When weather is on, a small weather widget sits in the top-left corner of the page; the gear button stays in the top-right corner.
  - **Customize:** the gear button at the top right of the new tab page opens **Customize new tab page**. Turn **Quick links**, **Recent history**, **Weather**, and **News** on or off; a section that is off is removed from the page.
  - **Quick links:** choose **Quick links layout**: **1 row of 4** or **2 rows of 8**. Add up to 8 links with a name and address, add the current page, reorder them with the arrow buttons, or remove them. A custom list replaces the automatic links; leave the list empty to fill quick links from bookmarks, recent history, and suggested sites. A custom list is saved in `settings.json` along with the layout.
  - **Weather:** off by default. Enter a city and PBrowser looks up its coordinates once, then reads current conditions and today's high and low from Open-Meteo (free, no API key). The small top-left widget shows the icon, temperature, condition, and city with high and low; hover it for wind speed. News is off by default and reads top headlines from the Google News RSS feed when turned on. Weather data is cached for 30 minutes and news for 15 minutes.
  - **Wallpaper:** off by default, so the page stays on the window's Mica background. Turn **Use a wallpaper** on and choose an image (JPG, PNG, BMP, GIF, or WebP); the image is copied to `%LOCALAPPDATA%\PBrowser\Wallpapers` and shown with a theme-aware scrim behind the page content. **Use Mica background** turns it off again. Private windows always stay on Mica.
- **Hub pages** (sidebar or toolbar buttons): Bookmarks, History, Downloads, Passwords, and Extensions.
- **Settings tab:** opens in its own tab (like `chrome://settings`) with a category list on the left and options on the right: **Profiles**, **Autofill and passwords**, **Privacy and security**, **Performance**, **Appearance**, **Search engines**, **On startup**, **Languages**, **About**, and **Flags**. Open it from the menu, the sidebar or toolbar gear button, `Ctrl+,`, or by typing `pbbrowser://settings` in the address bar. The tab shows the gear icon, and only one Settings tab is kept per window. Settings saved in one window apply to every open window.
  - **Profiles:** add, rename, delete, and switch local profiles (up to 8). The active profile avatar shows on the toolbar; its menu switches profiles, adds one, or opens the Profiles page. Each profile has its own cookies, site data, and sign-ins through a separate WebView2 profile; switching reloads open web tabs in all normal windows. Bookmarks, history, saved passwords, and settings are shared, and the default **Personal** profile keeps existing cookies. Extensions are installed in the active local profile; install them again after you switch profiles. InPrivate windows use a private session instead.
  - **Autofill and passwords:** turn the save-password prompt on or off, choose the vault auto-lock time, and open the password manager.
  - **Import from browsers** (also **Import from another browser** in the main menu, or `pbbrowser://settings/import`): PBrowser scans this PC for Chrome, Microsoft Edge, Brave, Opera, Opera GX, Vivaldi, Chromium, and Firefox profile folders that hold local data. Each browser card shows its profiles in a list and has checkboxes for **Bookmarks and favorites**, **Browsing history**, and **Saved passwords**, so you choose the browser, the profile, and the data to copy. Existing PBrowser items are kept and duplicates are skipped. Saved passwords are read only from Chromium browsers on Windows (the key in the browser's `Local State` is unlocked with Windows DPAPI; recent app-bound `v20` logins cannot be read) and are added to the unlocked PBrowser vault. Firefox passwords use NSS encryption and cannot be imported. Data is read from temporary copies in memory without starting the other browser; nothing is uploaded.
  - **Privacy and security:** turn history saving on or off, clear browsing data, and read notes about private windows and vault encryption.
  - **Performance:** Memory Saver suspends background tabs (the WebView resumes when the tab is shown again), and automatic Chromium engine updates can be turned on or off.
  - **Appearance:** theme, Mica backdrop with the active material, **Rounded page frame** (on by default), bookmarks bar (its divider line sits below the bar), sidebar visibility and side, and the toolbar/sidebar customization dialog.
  - **Rounded page frame:** web pages appear in a thin frame with rounded corners and a small gap from the window edge, like other Chromium browsers. The page surface, including WebView2, is clipped to the rounded inner corners with a composition clip. Turn **Settings → Appearance → Rounded page frame** off to let the page fill the window with square corners. Full screen always fills the window.
  - **Search engines:** pick the engine used for address bar, new tab page, and Home searches.
  - **On startup:** open the New Tab page, continue where you left off (web pages from all normal windows, up to 30, saved in `session.json` while you browse and when a window closes), or open one specific page. Restored background tabs create their WebView only when you first open them. Private windows always start on the New Tab page; an address passed on the command line still opens.
  - **Languages:** pick the language WebView2 sends in `Accept-Language` and uses for its menus and dialogs. It applies after a restart. The PBrowser interface stays in English.
  - **About:** PBrowser version, Chromium engine (WebView2 Runtime) version and update status with a **Check for updates** button, Windows version, .NET runtime, architecture, active window material, and the data folder with an **Open folder** button.
  - **Flags** (also `pbbrowser://flags`): **Dark color scheme for websites** asks pages to use their dark theme (`prefers-color-scheme: dark`); pages without a dark theme stay light. **Disable hardware acceleration** starts the WebView2 engine with `--disable-gpu` for software rendering and takes effect after a restart. Other settings do not use GPU flags.
- **Import from other browsers:** the **Settings → Import from browsers** page detects other browsers with local profile data on this PC and lets you pick which browser, profile, and items (bookmarks, history, saved passwords) to copy. PBrowser reads Chromium `Bookmarks` JSON files, Chromium `History` and `Login Data` SQLite files, and Firefox `places.sqlite` (bookmarks and history). It includes its own small read-only SQLite reader (with committed WAL frames and overflow pages), so no SQLite library is needed. Existing items are kept and duplicates are skipped.
- **History and bookmarks:** stored locally, searchable, editable from the hub. Bookmarks, the bookmarks bar, and new tab quick links show the site's favicon. The page's own favicon is saved from WebView2 when you visit a site; for other sites the icon is fetched from `icons.duckduckgo.com` and cached for up to 512 KB per site in `%LOCALAPPDATA%\PBrowser\Favicons`. Ctrl+click or middle-click a bookmark on the bookmarks bar to open it in a background tab.
- **Site information panel:** click the lock (or warning) icon in the address bar to open a panel for the current site. It shows whether the connection is secure (HTTPS) or not secure (HTTP), the site host, the number of cookies stored for the site with **Clear cookies for this site**, and on/off switches for Camera, Microphone, Location, Notifications, Clipboard, Motion sensors, and Automatic downloads. Allowed or blocked choices apply the next time the site asks, and **Reset permissions for this site** clears them. The choices are kept in memory for the session.
- **Media control:** when a page plays audio or video, a small media icon appears in the toolbar instead of a wide control. Click the icon to expand a flyout with the cover art, title, artist, album, playback time, previous, play/pause, and next buttons, and **Show tab** to go to the playing tab. The cover comes from the page's Media Session artwork (an HTTP(S) image, or a `blob:`/inline image fetched through the page); a music-note tile shows when no image is available. The media control reads the page's Media Session metadata and `<video>`/`<audio>` elements. The same title, artist, playback state, and buttons are sent to Windows through the System Media Transport Controls, so the Windows media overlay and media keys know what is playing and can control it.
- **Downloads:** live progress, pause, resume, cancel, remove, and a saved download list. Closing a tab does not stop its running downloads: the tab's WebView stays hidden until the download completes or is cancelled. Records that were running when PBrowser closed or crashed are marked **Interrupted** on the next start and offer only remove. Progress updates are throttled so the Downloads page stays light.
- **InPrivate windows:** use a separate WebView2 InPrivate profile; browsing history and password capture are disabled. Downloads still go to disk.
- **Password manager:** encrypted local vault, master password, save prompt on sign-in form submit (can be turned off in **Settings → Autofill and passwords**), toolbar fill button for matching sites, password generator, master password change, auto-lock, and vault reset.
- **Extensions:** install extensions from the Chrome Web Store or Microsoft Edge Add-ons by pasting a store link or a 32-letter extension ID, from a store page, or load an unpacked Manifest V2/V3 extension folder. Enable, disable, pin to the toolbar or sidebar, or remove them on the Extensions page. A pinned extension button opens the extension's popup page, or its options page when it has no popup, in a new tab. Extensions are installed in the active profile. Store packages up to 1 GB are downloaded and up to 2 GB are unpacked.
- **Chromium engine updates:** PBrowser uses the Evergreen WebView2 Runtime, which Microsoft Edge Update keeps current. PBrowser also checks the latest published runtime version at startup (at most once a day) and when you choose **Check for Chromium updates** in the main menu or **Settings → About → Check for updates**. If the runtime is missing or older, PBrowser runs Microsoft's official Evergreen Bootstrapper silently. A new engine version applies after PBrowser restarts, and PBrowser shows a notice when one is ready. Automatic checks can be turned off in **Settings → Performance**.
- **Window placement:** normal windows open maximized. Restored ("window mode") size is 90% of the work area on every display, with a minimum of 1200 x 800 pixels, and a saved window position is kept while the size never restores below that standard size. Torn-off tab windows open restored at the pointer. InPrivate windows follow the normal opening rule.
- **Windows design and Mica:** Windows 11 Mica backdrop with fallback to Desktop Acrylic and then a solid color. Theme (System/Light/Dark), accent color, rounded controls, Segoe Fluent Icons, and a custom title bar. The tab strip is the window's title-bar element, so the empty parts of the strip (the gaps between tabs, the space after the last tab, and the 48 DIP grip before the caption buttons) use the standard Windows window behavior: drag to move the window, double-click to maximize or restore, Snap, the system menu, and restore under the pointer when a maximized window is dragged. Tabs and the "+" button stay normal app controls and do not start a window move. The caption reserve follows the display scale.
- **Menu and shortcuts:** main menu, InPrivate badge, notifications, and standard browser keyboard shortcuts, including `Ctrl+Shift+W` (close window), `Ctrl+Shift+B` (bookmarks bar), `Ctrl+Shift+J` (developer tools), and `Ctrl+K` / `Ctrl+E` (focus the address bar to search). Tabs and the "+" button are registered as title-bar passthrough regions, so tab clicks, tab drag and reorder, tab context menus, and wheel-click close keep normal pointer input while the rest of the strip moves the window.
- **Installer:** modern WPF installer with Windows 11 Mica, per-user install, Start menu and optional desktop shortcuts, an Apps & Features entry, and a Mica uninstaller window. The installer EXE, installer window, browser EXE, browser window, shortcuts, and uninstaller use the PBrowser icon files in `src/PBrowser/Assets` (`PBrowser.ico`, `PBrowserIcon64.png`, `PBrowserLogo.png`). The install script deletes old `obj` folders before publishing so the app EXE is rebuilt with the current icon, checks that `Assets\PBrowser.ico` is in the published payload, and the installer tells Windows Shell (`SHChangeNotify`) that the icon changed so cached taskbar and shortcut icons refresh. PBrowser also embeds the icon in the EXE and writes it to `%LOCALAPPDATA%\PBrowser\PBrowser.ico` when the `Assets` folder is missing.

## Requirements

- Windows 10 version 1809 (build 17763) or later, x64. Windows 11 is recommended for Mica.
- Microsoft Edge WebView2 Runtime (Evergreen). It is preinstalled on most Windows 10 and Windows 11 PCs. If it is missing, PBrowser installs it on the first start; you can also install it from <https://aka.ms/webview2>.
- .NET 10 SDK and the Windows App SDK / Windows SDK build tools (restored from NuGet).

## Build and run

Build and run PBrowser on Windows:

```powershell
dotnet test tests/PBrowser.Core.Tests/PBrowser.Core.Tests.csproj
dotnet build src/PBrowser/PBrowser.csproj -c Release -p:Platform=x64
dotnet run --project src/PBrowser/PBrowser.csproj -c Debug -p:Platform=x64
```

The app project is unpackaged (`WindowsPackageType=None`), x64, self-contained .NET, and carries the Windows App SDK runtime. The Release executable is written to:

```
src/PBrowser/bin/x64/Release/net10.0-windows10.0.26100.0/win-x64/PBrowser.exe
```

You can also open `PBrowser.sln` in Visual Studio, select the `PBrowser` project with platform `x64`, and run it. A web address passed on the command line opens in the first tab.

### Compile check on non-Windows machines

On Linux, the WinUI packaging tools (`MakePri.exe`, `mt.exe`) cannot run. The C# source still compiles against the real WinUI 3 and WebView2 assemblies with packaging disabled:

```bash
dotnet build src/PBrowser/PBrowser.csproj -c Debug -p:Platform=x64 \
  -p:SelfContained=false -p:WindowsAppSDKSelfContained=false \
  -p:AppxGeneratePriEnabled=false -p:AppxGeneratePrisForPortableLibrariesEnabled=false \
  -p:ShouldComputeInputPris=false
```

That command checks compilation only. It does not produce a runnable Windows build.

## Installer

`PBrowserSetup` is a modern Windows installer for PBrowser. It is a WPF app with the built-in Fluent theme, so it follows the Windows light/dark setting, and it gets the Windows 11 Mica window backdrop automatically on Windows 11 22H2 and later (solid fallback on older Windows versions).

### Build the installer (Windows)

Run from the repository root on Windows:

```powershell
.\build-installer.ps1
```

The output is a single self-contained `artifacts\PBrowserSetup-win-x64.exe`. The script prints the file size and SHA-256 hash. Use `-Version 1.1.0` to stamp a version (the file becomes `PBrowserSetup-1.1.0-win-x64.exe`), `-Configuration Debug` for a debug build, or `-SkipTests` to skip the `PBrowser.Core` tests.

The script:

1. Runs the `PBrowser.Core` tests (unless `-SkipTests`).
2. Removes old `obj` folders so the browser and installer EXEs are rebuilt with the current icon files in `src/PBrowser/Assets`.
3. Publishes `PBrowser` for Windows x64, self-contained.
4. Zips the published files and embeds the zip in the installer.
5. Publishes `PBrowserSetup` as a single self-contained EXE and copies it to `artifacts\`.

The script needs the .NET 10 SDK and Windows, because publishing PBrowser uses the WinUI 3 build tools.

### Installer behavior

- **Welcome page:** install folder (default `%LOCALAPPDATA%\Programs\PBrowser`), **Browse**, **Create desktop shortcut** and **Launch PBrowser** check boxes, and **Install**. If PBrowser is already installed, the button changes to **Update** and the existing installation is replaced.
- **Progress page:** extraction and setup progress with a **Cancel** button.
- **Done page:** confirmation, install path, non-fatal warnings (for example, a shortcut that could not be created), and **Finish**.
- **Error page:** a message and a **Back** button.
- The window has a custom title bar with the PBrowser logo, the title **PBrowser Setup**, and a close button. Drag the title bar to move the window. Closing the window or pressing Esc during setup cancels it.

Installation is per user and does not need administrator rights. The installer:

- Extracts the payload into a staging folder next to the install folder, checks the zip paths, and then swaps the folder into place. A failed update keeps the previous installation.
- Creates a Start menu shortcut and, if selected, a desktop shortcut.
- Registers PBrowser in Settings → Apps → Installed apps (and the classic Apps & Features list) under `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PBrowser`.
- Writes `.pbrowser-install.json` into the install folder.
- Calls `SHChangeNotify` for the installed `PBrowser.exe` and shell associations so Windows refreshes cached taskbar, Start menu, and desktop icons. If a pinned taskbar icon still shows an old image after the update, unpin PBrowser and pin it again from the Start menu; Windows keeps the old image for some pinned shortcuts.

### Uninstall

Use **Settings → Apps → Installed apps → PBrowser → Uninstall** (or **Apps & Features**). This runs:

```powershell
"%LOCALAPPDATA%\Programs\PBrowser\PBrowser.exe" --uninstall
```

The browser opens a Mica-styled **Uninstall PBrowser** window instead of a browser window. It removes the shortcuts, the uninstall registry entry, and the install folder. **Also remove my bookmarks, history, passwords, and settings** deletes `%LOCALAPPDATA%\PBrowser` as well; without it, your browsing data stays. The install folder is deleted after the uninstaller window closes. Uninstall is blocked while other PBrowser windows are open.

### Installer limitations

- The installer is per user only. All-users installation (Program Files) is not implemented.
- It does not install the WebView2 Runtime itself. PBrowser uses the Evergreen WebView2 Runtime, which is already present on most Windows 10 and Windows 11 PCs. If it is missing, PBrowser downloads and installs it on the first start.
- The installer EXE is not code signed, so Microsoft Defender SmartScreen may show a warning until you sign it with your own certificate.
- There is no automatic update check. Run a newer `PBrowserSetup` to update.
- On Windows 10, or if Mica is off, the installer window uses a solid fallback background.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+T` | New tab |
| `Ctrl+W` | Close active tab |
| `Ctrl+Shift+T` | Reopen closed tab |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / previous tab |
| `Ctrl+1` .. `Ctrl+8` | Switch to tab 1..8 |
| `Ctrl+9` | Switch to last tab |
| `Ctrl+N` / `Ctrl+Shift+N` | New window / new InPrivate window |
| `Ctrl+Shift+W` | Close window |
| `Ctrl+L` / `Ctrl+K` / `Ctrl+E` | Focus address bar |
| `Ctrl+Shift+B` | Show or hide the bookmarks bar |
| `Ctrl+Shift+J` | Developer tools |
| `Ctrl+D` | Bookmark or unbookmark current page |
| `Ctrl+H` | History |
| `Ctrl+J` | Downloads |
| `Ctrl+Shift+O` | Bookmarks |
| `Ctrl+F` | Find on page (`Enter` next, `Shift+Enter` previous, `Esc` close) |
| `Ctrl+P` | Print |
| `Ctrl+R` / `F5` | Reload (reload/stop while loading) |
| `Ctrl++` / `Ctrl+-` / `Ctrl+0` | Zoom in / out / reset |
| `Ctrl+,` | Open the Settings tab |
| `Ctrl+Shift+Delete` | Open Settings → Privacy and security (clear browsing data) |
| `F11` | Full screen |
| `F12` | Developer tools |
| `Alt+Left` / `Alt+Right` | Back / forward |
| `Esc` | Close find bar or exit full screen |

## Password manager and security

- The vault is stored at `%LOCALAPPDATA%\PBrowser\passwords.vault`.
- Encryption: AES-256-GCM with a fresh random salt and nonce. The key is derived from the master password with PBKDF2-SHA256 (600,000 iterations by default).
- The master password and derived key are never written to disk. The key exists in memory only while the vault is unlocked.
- Vault writes are atomic (temporary file plus replace). The vault locks when the last window closes and can lock after idle time (5, 15, 30, or 60 minutes).
- The save prompt appears after a login form is submitted on an `http`/`https` page when **Offer to save passwords** is on. The toolbar key button fills a saved username and password when the page host matches the saved entry.
- Password capture and filling use injected page scripts and heuristics. Multi-step logins, passkeys, browser-managed sign-in pages, and unusual forms may not be detected. Review saved entries in the Passwords page.
- The vault has no cloud sync, breach checking, or independent security audit. Treat it as a convenient local vault, not a replacement for a dedicated audited password manager.

Other data in `%LOCALAPPDATA%\PBrowser`: `history.json`, `bookmarks.json`, `downloads.json`, `settings.json`, `session.json` (web pages for **Continue where you left off**), `chromium-update.json` (last engine update check), the `Extensions` folder for extensions installed from stores, and the `WebView2` folder with its profiles. Each PBrowser profile uses its own WebView2 profile inside that folder; the default **Personal** profile uses the unnamed default profile. **Clear browsing data** clears cookies and cached files for the profile of the active web tab (or the default profile when no web tab is open).

## Extensions

WebView2 supports Chromium extensions through its profile API. PBrowser enables browser extensions in the WebView2 environment and exposes them on the **Extensions** hub page.

### Install from the Chrome Web Store or Microsoft Edge Add-ons

WebView2 cannot install from a store by itself, so PBrowser does the store step:

1. Open **Extensions** in the left rail.
2. Paste the extension's store link (for example `https://chromewebstore.google.com/detail/.../<id>` or `https://microsoftedge.microsoft.com/addons/detail/.../<id>`), or its 32-letter ID. A link selects its store; for a bare ID, pick **Chrome Web Store** or **Microsoft Edge Add-ons** in the list.
3. Select **Install** (or press Enter).

PBrowser sends a request to the official store update service (`clients2.google.com/service/update2/crx` for Chrome, `edge.microsoft.com/extensionwebstorebase/v1/crx` for Edge), receives a CRX package, checks that its extension ID matches the link, unpacks the ZIP payload into `%LOCALAPPDATA%\PBrowser\Extensions\<store>-<id>`, and loads it with `AddBrowserExtensionAsync`. PBrowser writes the CRX public key into the unpacked `manifest.json` as the `key` field, so the extension keeps its store ID.

You can also install from a store page. On a Chrome Web Store or Microsoft Edge Add-ons detail page, PBrowser replaces the text of the store's own **Add to Chrome**, **Add extension**, or **Get** button with **Install in PBrowser** and keeps that label in place while the store re-renders. Select that button to install. If the page has no store install button that PBrowser can find, a floating **Install in PBrowser** button is shown at the bottom right of the page instead. PBrowser installs the extension with its own store installer, shows the download progress in a notice, and reports the result. If a store button starts a CRX download, PBrowser cancels that download and installs the package through the same store installer. WebView2 cannot install an extension from a store page by itself, so the CRX file is not saved to the Downloads folder.

- Installing the same extension again downloads the current version, removes the old registration, and loads the new files. There is no background update check; use the same Install step to update.
- Store downloads have no fixed total timeout. Each request and each read has a 45-second idle timeout. A busy store (HTTP 408, 425, 429, 5xx) or a dropped, early-ending, or stalled connection is retried up to four times. When bytes already arrived, the next attempt resumes with an HTTP `Range` request to the delivery host; when a signed Edge delivery link expires (for example HTTP 403) or the range is rejected (for example HTTP 416), PBrowser starts the download again from the update service. Extension packages are requested without content encoding, so the byte count matches the server's `Content-Length`. The store box shows received and total size while downloading.
- Store installs need an internet connection. If the store returns no package (for example HTTP 204 from Chrome Web Store, or HTTP 404), the store box shows the error instead of installing anything.
- Store packages are limited to 1 GB downloaded, 2 GB unpacked, and 50,000 files. Unsafe archive paths (such as `..` or absolute paths) are rejected.
- The Edge Add-ons service redirects to an HTTP file delivery host under `microsoft.com`. PBrowser follows redirects itself and allows that one HTTPS-to-HTTP case; all other redirects must stay on HTTPS.

### Load an unpacked extension

1. Select **Load unpacked extension** and choose a folder that contains `manifest.json`.
2. Use the toggle to enable or disable an extension, or **Remove** to uninstall it.

A sample extension is included at `extensions/SampleExtension`. Load that folder to try it. It adds a floating **Reader Tint** button to web pages that toggles a warm reading overlay.

### Pin an extension to the toolbar or sidebar

1. On the **Extensions** page, select the pin button on an extension.
2. Tick **Pin to toolbar**, **Pin to sidebar**, or both. The extension button appears at once; a pinned extension is marked with the accent color on the Extensions page.
3. Select the pinned button to open the extension's popup page in a new tab. Extensions without a popup open their options page instead. Extensions without either page open the Extensions page.

Right-click a pinned sidebar extension and choose **Unpin from sidebar** to remove it. The pin choices are saved in `settings.json` along with the other toolbar and sidebar settings. PBrowser remembers the folder of each installed extension in `extension-paths.json` so it can find the extension's own pages.

### Limitations

- Extensions belong to a WebView2 profile. PBrowser installs and lists extensions for the active local profile, like Chrome. Install an extension again after you switch to another profile. InPrivate windows use a private session.
- WebView2 does not provide extension action popups or side panels, so a pinned extension opens its popup, options, or side panel page as a normal tab instead of a small popup window. Extensions that only work in a real toolbar popup or side panel context may not work.
- Some store extensions do not work in WebView2: extensions that depend on a Chrome or Edge account sign-in, enterprise APIs, or extension APIs that WebView2 does not support may fail or be disabled by the engine.
- Unpacked folders must stay in place. If the files of an unpacked extension change, WebView2 removes the extension and it must be loaded again.
- PBrowser downloads store packages directly from the stores' update services. Store terms of service still apply, and some extensions may not be licensed for use outside Chrome or Microsoft Edge.

## Mica and window material

- On Windows 11, PBrowser checks `MicaController.IsSupported()` and applies `MicaBackdrop` (`MicaKind.Base`).
- If Mica is not available, it falls back to `DesktopAcrylicBackdrop` when supported, and then to a solid theme color.
- **Settings → Appearance** shows the active material and has a toggle for Mica and Acrylic effects.
- **Settings → About** shows the detected WebView2 runtime version, the last engine update-check result, and the PBrowser, Windows, and .NET versions. The **About PBrowser** menu item opens this page.

## Chromium engine updates

PBrowser uses the Evergreen Microsoft Edge WebView2 Runtime as its Chromium engine. Microsoft Edge Update keeps the Evergreen Runtime up to date on its own. PBrowser adds:

- **Automatic check:** about 8 seconds after a normal window starts, PBrowser checks when the last check ran (`chromium-update.json`). It runs at most one automatic check every 24 hours. Turn it off with **Settings → Performance → Automatic engine updates**.
- **Version check:** PBrowser reads the installed runtime version from WebView2 and compares it with the latest Stable Windows x64 version from Microsoft's Edge Update API (`https://edgeupdates.microsoft.com/api/products?view=enterprise`). Edge and the WebView2 Runtime use the same version numbers.
- **Silent update:** when the runtime is missing, or when Microsoft lists a newer version, PBrowser downloads the official Evergreen Bootstrapper (`https://go.microsoft.com/fwlink/p/?LinkId=2124703`, saved in the `updater` folder and deleted afterwards) and runs it with `/silent /install`. PBrowser then checks the installer exit code and the installed version again.
- **Restart notice:** open WebView2 controls keep the runtime version they started with. When a newer runtime is installed, PBrowser shows a notice that asks you to restart PBrowser. It listens for the WebView2 `NewBrowserVersionAvailable` event for updates that Microsoft Edge Update installs in the background.
- **Manual check:** **Settings → About → Check for updates** or **Check for Chromium updates** in the main menu. The About page shows the installed version, the last result, and when the last check ran.

Limitations:

- Updating a per-machine WebView2 Runtime can need administrator rights. When a silent non-elevated update cannot finish, PBrowser reports the installed version, the latest version, and the installer result. Run PBrowser Setup as administrator or let Microsoft Edge Update finish the update.
- An IT administrator can block runtime updates with the Microsoft Edge Update policy **Update (WebView)**. PBrowser cannot override that policy.
- Updates need an internet connection. A failed check is saved in Settings and is not retried automatically for 24 hours.

## Project layout

```
PBrowser.sln
src/
  PBrowser.Core/          Platform-neutral models and services
    Models/               Password, bookmark, history, download, settings models
    Services/             UrlHelper, password vault, generator, JSON stores, AppPaths, extension store/CRX installer, browser import (detector, SQLite reader, password decryption)
  PBrowser/               WinUI 3 app (C#, no XAML)
    MainWindow.cs         Window, title bar, toolbar, hub rail, status bar, strip
    MainWindow.TitleBar.cs Tab drag: reorder, dock into another window, tear off
    MainWindow.Tabs.cs    Tab strip and tab lifecycle
    MainWindow.Omnibox.cs Address bar, suggestions, bookmark toggle
    MainWindow.Browser.cs WebView2, navigation, downloads, extensions, passwords
    MainWindow.SiteInfo.cs Site information panel: security, cookies, permissions
    MainWindow.StartPage.cs New tab customization dialog, quick links editor, wallpaper picker
    MainWindow.Media.cs   Toolbar media icon and flyout (cover art, controls), Windows media overlay bridge
    MediaBridge.cs         System Media Transport Controls bridge (MediaPlayer)
    BrowserScripts.cs     Injected shortcut, capture, fill, find, zoom, and media scripts
    MainWindow.Commands.cs Shortcuts, menu, notices, find bar, clipboard
    MainWindow.Customize.cs Toolbar/sidebar customization dialog, pinned apps, sidebar rebuild
    MainWindow.Settings.cs Settings tab host, profiles, session save, Memory Saver
    MainWindow.Chromium.cs Chromium engine status, update checks, restart notice
    ChromiumUpdater.cs     Chromium engine (WebView2 Runtime) update logic
    Views/                New tab page, hub pages, and the Settings tab page
    Dialogs/              Credential dialogs
    Ui/                   Fluent helpers and theme brushes
    Assets/               App icon and logo
  PBrowser.Setup/         WPF Mica installer (single-file EXE)
    SetupWindow.cs        Welcome, progress, done, and error pages
    InstallEngine.cs      Payload extraction, shortcuts, registry, marker
    Native.cs             DWM corners, Windows build, theme detection
    Program.cs            Fluent theme and Mica setup
tests/
  PBrowser.Core.Tests/    xUnit tests for URL handling, stores, and vault crypto
extensions/
  SampleExtension/        Unpacked Manifest V3 sample extension
build-installer.ps1       Tests, publishes browser and installer, embeds the payload
```

## Verification status

- `PBrowser.Core` unit tests pass (156 tests) on Linux. They cover the earlier stores, favicon cache fetch/save/format replacement and bad-icon rejection, Open-Meteo place lookup and forecast parsing, Google News RSS parsing, media state message parsing and clamping, site permission allow/block/reset, new tab settings save and sanitizing, extension store parsing and installers, and the new tests for quick-link settings and layout sanitizing, the read-only SQLite reader (small-page tables with interior pages, overflow text, unicode, and committed WAL frames), Chromium bookmark JSON, Chromium history, Firefox history and bookmarks from `places.sqlite` fixtures, Chromium `v10` password AES-GCM decryption and rejection of bad keys and `v20` blobs, browser profile detection (Chrome, Edge, Firefox `profiles.ini`, missing profiles, guest profiles), store imports with duplicate skipping and history merging/trimming, password-vault import, and the rounded page frame setting saving and cloning. SQLite fixtures are small binary files in `tests/PBrowser.Core.Tests/Fixtures`; login and Firefox fixtures were generated with Python `sqlite3`, and the `v10` test blob was generated with .NET `AesGcm`.
- The WinUI app project and the installer project compile with 0 errors and 0 warnings on Linux using the compile-check command above. This includes the Flags settings page, built-in address handling in the omnibox, per-site zoom, shared WebView2 environment, lazy Settings page and lazy restored tabs, window placement restore, multi-window settings sync, download handoff when a tab closes, store download progress, the shell icon refresh call, and the embedded icon fallback.
- The new Core extension installer was also run on Linux with live store requests: it downloaded and unpacked Dark Reader 4.9.135 (Chrome Web Store) and uBlock Origin 2026.1220.78.0 (Microsoft Edge Add-ons), confirmed both package IDs, and wrote a manifest key whose derived ID matches each store ID. An unknown Chrome Web Store ID returned the HTTP 204 error message.
- The favicon views in bookmarks, the bookmarks bar, the new tab page, and address suggestions, the new tab customization dialog (section toggles, quick links editor and layout choice, city lookup, wallpaper picker and Mica fallback), the top-left weather widget, the news card, the site information panel (security text, cookie count and clear, permission switches applied to WebView2 permission requests), the collapsed toolbar media icon and its flyout (cover art loading from HTTP(S), `blob:` and inline images), the injected media script, and the Windows media overlay (System Media Transport Controls) were not run on Windows here; the media and artwork scripts passed `node --check` only. The rounded page frame (frame border, rounded corners, gap, composition clip around WebView2, and the **Rounded page frame** toggle), the full-screen frame removal, and the bookmarks bar divider line below the bar were not viewed on Windows here. Build the installer or run the app on Windows to check them.
- The **Import from browsers** settings page and the detector against real Windows browser folders (Chrome, Edge, Brave, Opera, Opera GX, Vivaldi, Chromium, Firefox), Chromium DPAPI key decryption of `Local State`, reading live browser databases while the other browser is open, and the import UI (profile picker, checkboxes, vault unlock prompt, result messages) were not run on Windows here. The SQLite reader, detection, fixture reads, password `v10` decryption with a test key, and store imports passed the Core tests on Linux. Firefox passwords, app-bound `v20` Chromium passwords, cookie import, and autofill import are not implemented.
- Typing `pbrowser://flags` or `://settings` in the address bar, the Flags toggles (dark color scheme and `--disable-gpu` after restart), the taskbar icon refresh after an installer update, the retry and Range resume of a real store download on Windows, store download progress, per-site zoom, lazy restored tabs, window placement restore, download handoff after closing a tab, multi-window settings sync, the new shortcuts, and background-tab bookmark clicks were not run on Windows here. Build the installer or run the app on Windows to check them.
- The extension store install through WebView2 (`AddBrowserExtensionAsync` with the unpacked folder and injected key, replacing an installed copy, per-profile extension lists), the Extensions page store box and messages, the Settings tab (layout, category switching, profile add/rename/delete/switch, save-password and history toggles, Memory Saver suspension, startup modes and session restore, language option, About values, toolbar profile button and menu), the toolbar/sidebar customization, pinned apps, responsive new tab layout, Fluent tab transitions, the right-side sidebar column fix, centered address bar and new-tab search box text plus placeholder text, the title-bar hit areas (native title strip with passthrough rects for each tab and the + button, refreshed on layout changes), tab drag and reorder, tab dock into another window with its insertion line, tab tear-off to a new window, tab click activation on release and drag tap suppression, the maximized startup and larger restored size, the store-install script that relabels the store's own install button (run with `node --check` only), pinned extension toolbar and sidebar buttons and opening an extension popup or options page in a new tab, the PBrowser logo files used for the app and installer icons, and the Chromium engine update checks (Edge Update API lookup, bootstrapper download and silent run, restart notice) were not run on Windows here. Build the installer or run the app on Windows to check the visuals and input behavior.
- The installer project compiles with 0 errors and 0 warnings, and `dotnet publish` on Linux produced a single-file `PBrowserSetup.exe` (about 62 MB) without the payload. Embedding the real payload and building the final `PBrowserSetup-win-x64.exe` needs Windows and was not done here.
- Neither PBrowser nor `PBrowserSetup.exe` was built with the Windows packaging tools or launched. Runtime behavior, Mica rendering, WebView2 integration, extension loading, installer pages, shortcuts, registry entries, uninstall, and visual layout are not verified.
