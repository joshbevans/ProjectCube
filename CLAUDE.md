# CubeProject — Claude Context

This file is the canonical briefing for any Claude session on this repo.
**Update it whenever a significant decision is made or a subsystem changes.**

---

## What this is

A PC controller app for a physical **16×16×16 RGB LED cube** (4,096 LEDs).
Hardware: PL9823 LEDs driven by a Teensy 4.0 (LED data) + ESP32 (Wi-Fi bridge). Teensy firmware is in `teensy/cube_firmware/`. Physical cube is not yet built — hardware wiring is the next phase.

The app lets you:
- Preview loadouts (static frames or animated audio-reactive effects) on a rendered 3D preview
- Select an audio output device for audio-reactive effects
- Stream the preview to the Teensy over USB serial (Wi-Fi is future work)

**Physical build guide:** [LED cube build guide](https://claude.ai/artifact/NiQ5vyPAgtBjzQmK5zRJrr) (Claude artifact, private to the owner's account). Starts with an 8-LED test build of each component, then covers the full cube. Its paired-panel wiring order and current limit are proposals and are **not** in `cube_firmware.ino` yet.

**Planned power:** two 5 V 60 A supplies, each feeding four panel pairs (8 z-layers, 4 data strips), pending a one-LED current measurement. Grounds joined, +5 V outputs never joined. Sized for coloured effects rather than full white, so the firmware still needs a current limit.

---

## Solution structure

| Project | Purpose |
|---|---|
| `CubeProject.Core` | Models (`CubeFrame`, `CubeLoadout`, `RgbColor`) + `LoadoutRepository` (JSON I/O) |
| `CubeProject.Device` | Transport abstraction + USB serial implementation (`IFrameTransport`, `SerialFrameTransport`, `FrameSerializer`) |
| `CubeProject.App` | WPF .NET 10 UI app |

Target framework: `net10.0-windows10.0.19041` (the Windows version suffix is required so SkiaSharp resolves to its `net8.0-windows10.0.19041` DLL rather than the .NET Framework fallback).

---

## Key architecture decisions

### Renderer: SkiaSharp 2D, NOT WPF 3D
HelixToolkit.Wpf was replaced with **SkiaSharp** (`SkiaSharp.Views.WPF 3.116.1`).

**Why:** WPF 3D's scene graph fires a full `DependencyProperty` notification chain for every `SolidColorBrush.Color` write (brush → Material → GeometryModel3D → Model3DGroup → ModelVisual3D → HelixViewport3D). At 30 fps × 256 brushes = ~8,000 notifications/sec — this was the lag source. SkiaSharp renders all 4,096 dots in one software-rasterised frame with no scene-graph overhead.

### WriteableBitmap bridge (NOT SKElement)
`SKElement` from `SkiaSharp.Views.WPF` was tried but abandoned because WPF's internal XAML compiler (`_wpftmp.csproj`) cannot resolve `SKPaintSurfaceEventArgs` from the temp project — a package resolution issue with the net10.0 TFM.

**Current approach:** `SkiaCubeRenderer` renders into an internal `SKBitmap` (`SKColorType.Bgra8888`, which matches WPF's `PixelFormats.Bgra32`). Pixels are copied zero-allocation into a `WriteableBitmap` via the `IntPtr` overload of `WritePixels`. Displayed in a plain `<Image Stretch="Fill">`.

**Critical gotcha:** `Image.ActualWidth` returns 0 until `Source` is set (chicken-and-egg). The viewport is sized from the **named Border** (`CubeViewport.ActualWidth`) instead. `SizeChanged` on that Border triggers re-render on resize.

### No SkiaSharp types in MainWindow.xaml.cs
Because of the XAML temp-project compilation issue, `MainWindow.xaml.cs` imports zero SkiaSharp namespaces. All SkiaSharp work is in `SkiaCubeRenderer.cs`.

---

## Renderer internals (SkiaCubeRenderer.cs)

**Two-pass bloom:**
1. All lit LEDs are projected (yaw + pitch rotation, perspective divide) into a scratch buffer `_buf[]` (pre-allocated, zero per-frame allocation).
2. Sorted back-to-front by rotated Z (painter's algorithm).
3. **Pass 1 — halos:** non-antialiased circles drawn to an offscreen `_glowBmp` (`Rgba8888`), then composited onto the main canvas with `SKImageFilter.CreateBlur(9, 9)` + `SKBlendMode.Plus` (additive — colours amplify where they overlap).
4. **Pass 2 — cores:** antialiased circles in the LED's colour + a small white centre dot.

**Tuning knobs in `Draw()`:**
- `haloR = persp * scale0 * 0.30f` — halo radius multiplier (currently 0.30)
- `dotR  = persp * scale0 * 0.13f` — core dot radius multiplier (currently 0.13)
- Halo alpha: `95` → currently `60` (toned down from original)
- White hot-spot alpha: `170` → currently `110`
- Background clear: `SKColor(5, 5, 8)` (near-black with slight blue tint)

**Projection:** yaw rotates around world Y, then pitch rotates around the already-yawed X. Camera at `camD = 22 / _zoom`. Positive `rz2` = closer to camera → larger projected size.

---

## Effects / Loadout system

Loadout files live in `%USERPROFILE%\Documents\Loadouts\` as `*.loadout` (JSON). `LoadoutRepository` reads/writes them. The folder is watched with `FileSystemWatcher`; changes reload the list automatically (400 ms debounce).

**`CubeLoadout` fields:**
- `mode`: `Preset` | `AudioReactive`
- `frame`: flat array of 4,096 `[R,G,B]` values (Preset only)
- `effect`: string name matched case-insensitively in `AudioReactiveRenderer` (AudioReactive only)
- `params`: freeform JSON dictionary passed to the effect

**Implemented effects in `AudioReactiveRenderer.cs`:**

| Effect name | Behaviour |
|---|---|
| `RainbowCycle` | Hue offset `(x+y+z)/45 + t*0.5`, all 4,096 LEDs lit, always animates |
| *(anything else)* | `VerticalBars` — 16 columns, height driven by FFT band; falls back to multi-sine demo animation when no audio |

**Audio:** WASAPI loopback capture (`WasapiLoopbackCapture`, CS0618 suppressed). 2048-point Hann-windowed FFT → 16 log bands 40 Hz–16 kHz with fast-attack/slow-decay smoothing. Device selection saved to `AppSettings` (persisted in `%APPDATA%\CubeProject\settings.json` or similar).

---

## Dead code — do not resuscitate

| File | Was for | Status |
|---|---|---|
| `Rendering/CubeRenderer.cs` | Original WPF 3D renderer (GeometryModel3D per LED) | Unused, can delete |
| `Rendering/BandedCubeRenderer.cs` | Optimised WPF 3D (pre-built geometry, only brush updates) | Still laggy, unused, can delete |
| `Rendering/TexturedCubeRenderer.cs` | WriteableBitmap-textured WPF 3D mesh (never wired up) | Unused, untracked, can delete |

---

## What works

- Loadout panel: list, selection, file-watch auto-reload
- Preset loadouts: static frame rendered immediately on selection
- AudioReactive loadouts: RainbowCycle (always animates), VerticalBars (audio or demo)
- WASAPI loopback audio capture + 16-band FFT
- Settings overlay: audio device picker, persisted selection
- 3D preview: perspective projection, left-drag to rotate (yaw/pitch), scroll to zoom
- Performance: smooth at 30 fps on software rendering

## Device comms (CubeProject.Device)

Transport abstraction is implemented — swapping USB for Wi-Fi later is a one-liner.

**Files:**
- `Transport/IFrameTransport.cs` — interface: `ConnectAsync(endpoint)`, `SendFrameAsync(rgbData)`, `Disconnect()`
- `Transport/SerialFrameTransport.cs` — USB serial implementation
- `FrameSerializer.cs` — converts `CubeFrame` → flat 12,288-byte RGB buffer
- `FrameSender.cs` — background loop that streams the newest frame; owned by `MainViewModel`

**Streaming rules:**
- `MainWindow.Present()` = LED contents changed (cube + preview). `Invalidate()` = view-only change (rotate, zoom, resize).
- Frames are latest-wins: a slow device drops frames instead of blocking the UI.
- Static frames are resent every second, which restores re-powered LEDs and detects unplugging.
- Brightness (default 10%) scales every channel before sending. It is not a current limit: the firmware still needs one before the full cube is powered.
- Serial I/O is synchronous on a worker thread on purpose. An abandoned `ReadAsync` swallows the next ACK.

**Wire protocol (PC → Teensy):**
```
[0xAB][0xCD]  2-byte sync
[R][G][B] × 4096  12,288 bytes, LED index = x + y*16 + z*256
```
Teensy replies `[0x01]` ACK or `[0xFF]` NAK.

**Wi-Fi later:** implement `WifiFrameTransport : IFrameTransport` using a TCP socket to the ESP32. Same protocol bytes, different pipe. No firmware changes needed.

## Teensy firmware (teensy/cube_firmware/cube_firmware.ino)

Arduino sketch (requires Teensyduino + OctoWS2811 library).

**OctoWS2811 output pins (Teensy 4.0):**
| Strip | Pin | LEDs |
|---|---|---|
| 0 | 2 | 0–511 |
| 1 | 14 | 512–1023 |
| 2 | 7 | 1024–1535 |
| 3 | 8 | 1536–2047 |
| 4 | 6 | 2048–2559 |
| 5 | 20 | 2560–3071 |
| 6 | 21 | 3072–3583 |
| 7 | 5 | 3584–4095 |

**⚠️ Level shifter required:** Teensy 4.0 is 3.3V logic. PL9823 data input threshold is ~3.5V (0.7×5V). Use a **74AHCT125** on each data line or expect glitches on long strips.

**LED colour order:** PL9823 uses GRB (same as WS2812). OctoWS2811 is configured `WS2811_GRB | WS2811_800kHz`.

## What's not done yet

- **Hardware test of USB streaming:** tested only against a simulated transport so far.
- **Firmware colour order:** set to GRB, but published sources describe PL9823 as RGB. Confirm on a real LED.
- **More effects:** only RainbowCycle and VerticalBars exist. Easy to add new ones in `AudioReactiveRenderer` by adding a `case` to the switch.
- **Loadout editor:** no in-app way to create/edit loadouts — currently hand-crafted JSON files.
- **Frame animation:** `CubeLoadout.Frame` is a single static frame; no multi-frame animation sequence.

---

## Build & run

```
dotnet run --project CubeProject.App/CubeProject.App.csproj
```

No special setup needed. SkiaSharp's native `libSkiaSharp.dll` is deployed to `bin/.../runtimes/win-x64/native/` automatically by NuGet.

---

## Repo conventions

- No `Co-Authored-By` lines in git commits.
- Commit messages explain the *why*, not just the what.
- Update this file whenever a significant architectural decision is made.
