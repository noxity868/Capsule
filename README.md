# Capsule

**Capsule 3.8.0** is a free desktop companion for Windows 10 and 11 (x64). Inspired by the dynamic island concept, it keeps the clock, music, notifications and everyday tools in a compact pill that expands into a full panel.

![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-blue) ![.NET](https://img.shields.io/badge/.NET-8-purple) ![License](https://img.shields.io/badge/license-MIT-green)

## Getting started

1. Download `Capsule.exe` or `Capsule-win-x64.zip` from the Releases page.
2. Run `Capsule.exe`. No installation or separate .NET runtime is required.
3. Open the **Weather** tab and enter your city.
4. Choose an interface language in **Settings → General**. Capsule offers to restart to apply the change.

Windows SmartScreen may warn you because the executable is not code-signed.

Available languages: English (default), Español, Português, Français, Deutsch, Italiano, Türkçe, Polski, 日本語, 한국어, 简体中文 and Russian.

## Features

- **Clock, weather and system status:** hourly and next-day forecasts, rain alerts, CPU, RAM and GPU usage, network speed and ping.
- **Music:** playback controls, album artwork, shuffle and repeat, audio visualizers and synchronized lyrics when available.
- **Focus and productivity:** timers, reminders, do-not-disturb mode, scenes (Game, Study, Cinema and Night), and a to-do list with a growing sprout.
- **Everyday tools:** clipboard history, a drag-and-drop file shelf, screenshots, text recognition (OCR), translation, calculator, currency and unit conversion, and a volume mixer.
- **System management:** a Rust-powered task manager, startup app management, app usage statistics, and app and file search.
- **Games:** an optional overlay with FPS, ping, GPU and CPU load.
- **Notifications:** Telegram and Discord notifications (requires Windows permission), Steam downloads, USB drives with safe eject, and optional Bambu Lab 3D printer status.
- **Phone link:** connect a phone over your home Wi-Fi using a pairing code to transfer files, share the clipboard, see the phone's battery level and control media.
- **Customization:** themes, six embedded font styles, live backgrounds, glass effects, weather particles and a configurable position.

## Controls

| Shortcut | Action |
| --- | --- |
| `Ctrl+Alt+I` | Expand or collapse the panel |
| `Ctrl+Alt+H` | Hide or show Capsule |
| `Ctrl+Alt+F` | Search for apps and files |
| `Ctrl+Alt+O` | Recognize text from the screen |
| `Ctrl+Alt+T` | Translate clipboard text (`Ctrl+Alt+Y` if unavailable) |
| `Esc` | Collapse the panel |

Shortcuts can be changed in Settings. You can also hover over or click the pill, right-click it for a quick menu, scroll over it to change the volume, or drag files onto it to add them to the shelf.

## Building from source

Requirements: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). The Rust task-monitoring library is included as a prebuilt binary in `Native/`.

```sh
dotnet publish Capsule.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The resulting executable is `publish/Capsule.exe`.

To rebuild the native library, install Rust and, when cross-compiling from Linux, the MinGW-w64 linker:

```sh
cd rust/di_taskmon
cargo build --release --target x86_64-pc-windows-gnu
```

Then copy the resulting `di_taskmon.dll` to `Native/di_taskmon.dll`.

To add or update translations, edit the JSON files in `Core/Localization/`.

## Privacy

Settings and personal data are stored locally in `%AppData%\Capsule`. The printer access code is protected with Windows DPAPI. You can set the `DI_DATA_DIR` environment variable to use a different data folder.

Some features connect to the internet:

- **Weather:** Open-Meteo receives the city you enter and its coordinates.
- **Lyrics:** LRCLIB receives the track title, artist and duration.
- **Translation:** Google Translate receives the text you choose to translate. Automatic translation of copied text is off by default.
- **Currency conversion:** open.er-api.com provides exchange rates.
- **Network checks:** ping tests use 1.1.1.1 and 8.8.8.8. If you configure an optional VPN control script, api.country.is is used to check the public connection.

The phone link works only on your local network and requires the pairing code shown by Capsule. Files sent from a phone are saved to `Downloads\Capsule-Phone`.

When upgrading from the previous version of this app, Capsule copies your existing data to the new folder on first launch and keeps the original folder as a backup.

To uninstall, disable autostart in Capsule, quit the app, and delete the executable and the data folder.

## Known issues

- **Known issues:** This build has been compiled successfully but has not yet been tested on real Windows after the rename and localization.

## License

Capsule is available under the [MIT License](LICENSE). Bundled fonts retain their own licenses; see [`Fonts/LICENSES`](Fonts/LICENSES).
