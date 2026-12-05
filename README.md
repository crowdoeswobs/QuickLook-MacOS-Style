<div align="center">

<img src="QuickLook/Resources/app.png" width="120" alt="Logo">

# QuickLook — macOS Style

### *Instant file previews on Windows, just press <kbd>Space</kbd> — redesigned to feel like macOS.*

<p>
  <a href="https://github.com/crowdoeswobs/QuickLook-MacOS-Style/releases/tag/latest">
    <img src="https://img.shields.io/badge/Download-Latest_Release-00C853?style=for-the-badge&logo=github&logoColor=white" alt="Download">
  </a>
  <a href="https://github.com/crowdoeswobs/QuickLook-MacOS-Style/actions/workflows/msbuild.yml">
    <img src="https://img.shields.io/github/actions/workflow/status/crowdoeswobs/QuickLook-MacOS-Style/msbuild.yml?style=for-the-badge&logo=github&label=Build&labelColor=000000" alt="Build">
  </a>
  <a href="https://www.gnu.org/licenses/gpl-3.0.en.html">
    <img src="https://img.shields.io/badge/License-GPL_v3-3DA639?style=for-the-badge&logo=opensourceinitiative&labelColor=000000" alt="License">
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows-0078D4?style=for-the-badge&logo=windows&labelColor=000000" alt="Platform">
</p>

</div>

<br>

---

## What is this?

Select a file in Explorer, press <kbd>Space</kbd>, and QuickLook shows you an instant, full-quality preview — images, video, audio, PDFs, Office documents, code, archives, 3D models and 100+ other formats — without opening a single heavy application. Press <kbd>Space</kbd> again (or <kbd>Esc</kbd>) and it's gone.

This is a **fork of [QuickLook](https://github.com/QL-Win/QuickLook)**, reworked to look and feel like macOS's Quick Look: softer rounded windows, a cleaner overlay toolbar, true edge-to-edge fullscreen, and a redesigned media player.

<br>

---

## ✨ What's different in this fork

- **macOS-style window** — concentric rounded corners, a light overlay toolbar, and a lighter title weight for a calmer look.
- **Windows sized to the file** — every visual file opens at its *exact* aspect ratio, capped at a comfortable fraction of the screen (never blown up to fill a huge monitor, never letterboxed with padding). A 1080p photo opens as a tidy window, not a wall.
- **Opens on the right monitor** — the preview appears on the screen you triggered it from, not wherever it last was.
- **True fullscreen** — black, edge-to-edge, with a smooth zoom transition in and out. The close/fullscreen buttons and the playbar fade away together.
- **Redesigned video player**
  - **Click-and-hold scrubbing** anywhere on the timeline *and* the volume bar — click to jump, keep holding to scrub, release to play from there (works paused or playing).
  - Pill-shaped playbar and volume bar with a subtle raised bevel.
  - Clean [Lucide](https://lucide.dev) icons: ↺/↻ 15-second skip, and a repeat / repeat-off loop toggle (**looping is off by default**).
  - Playbar is sized to half the window width and centered, with a minimum so it never crunches on a small window.
  - Tap the time on the right to toggle between total length and time remaining.

<br>

---

## 📸 Screenshots

_Coming soon._

<!--
  To add screenshots: create an images/ folder, drop PNGs in it, and reference
  them here, e.g. <img src="images/video-player.png" width="100%">. Good shots:
  the video player, fullscreen, an image preview, and a document.
-->

<br>

---

## 📦 Install

1. Go to the **[latest release](https://github.com/crowdoeswobs/QuickLook-MacOS-Style/releases/tag/latest)**.
2. Under **Assets**, download one of:
   - **`QuickLook-*.msi`** — the installer (recommended).
   - **`QuickLook-*.zip`** — a portable version that runs without installing.
3. Run it. QuickLook starts automatically and lives in your system tray.
4. Select any file in Explorer and press <kbd>Space</kbd>.

> **Windows only.** Requires the [.NET Framework 4.6.2+](https://dotnet.microsoft.com/download/dotnet-framework) runtime (already present on Windows 10/11).

<br>

---

## ⌨️ Shortcuts

| Key | Action |
|-----|--------|
| <kbd>Space</kbd> | Toggle the preview |
| <kbd>Esc</kbd> | Close (or leave fullscreen) |
| <kbd>Enter</kbd> | Open the file in its default app |
| <kbd>↑</kbd> <kbd>↓</kbd> <kbd>←</kbd> <kbd>→</kbd> | Preview the next / previous file |
| <kbd>Mouse wheel</kbd> | Zoom images (<kbd>Ctrl</kbd> + wheel for PDFs) |
| **Click-and-hold the timeline** | Scrub through video / audio |

> Tip: you can keep using the arrow keys to move between files even while the preview window is open.

<br>

---

## 🧩 Plugins

QuickLook's plugin system works here too — extra viewers (Office, native PDF, CAD, PostScript, and more) can be added by downloading a `.qlplugin` file, selecting it, and pressing <kbd>Space</kbd> while QuickLook is running, then restarting. Browse the originals in the [upstream plugin list](https://github.com/QL-Win/QuickLook/wiki/Available-Plugins).

<br>

---

## 🙏 Credits & License

This project is a fork of **[QuickLook](https://github.com/QL-Win/QuickLook)** by the QL-Win contributors — all the heavy lifting of the original engine, plugins, and format support is theirs. This fork adds the macOS-style interface and media-player changes described above.

Released under the **[GPL-3.0](https://www.gnu.org/licenses/gpl-3.0.en.html)** license, the same as the original. Free software, forever.

</div>
