# КадрПресс (`KadrPress`) — Design Specification

**Date:** 2026-11-28
**Platform:** Windows 11 x64 (Build 26300+)
**Install Location:** `C:\Users\frost\AppData\Local\Programs\KadrPress`

## 1. Architecture Overview
- **Zero-Daemon Explorer Integration:** A lightweight native 64-bit C++ COM DLL (`KadrPressShellExt.dll`) implementing `IExplorerCommand` + `IEnumExplorerCommand` registered both via a locally signed Sparse MSIX package (`KadrPress.ShellExtension` with `uap10:AllowExternalContent=true`) for the Windows 11 top-level right-click menu AND via `HKCU\Software\Classes\SystemFileAssociations` for the classic cascading menu.
- **Supported Extensions (15):** `.mp4`, `.mkv`, `.mov`, `.avi`, `.webm`, `.wmv`, `.flv`, `.m4v`, `.ts`, `.mts`, `.m2ts`, `.3gp`, `.ogv`, `.mpeg`, `.mpg`.
- **Single-Instance Desktop Host (`KadrPress.App`):** `.NET 10` WinForms frameless dark window hosting `Microsoft.Web.WebView2`, using `Local\KadrPress_SingleInstance_v1` mutex + `KadrPress_IPC_v1` named pipe to coalesce multi-file shell launches into the active queue.
- **Pure Compression Core (`KadrPress.Core`):** FFmpeg 9.0 / FFprobe orchestration, hardware encoder detection (NVIDIA NVENC H.264/H.265/AV1 + CPU `libx264`/`libx265`/`libsvtav1`/`libvpx-vp9`), bitrate & size prediction, 2-pass target-size math, real-time progress parsing, and atomic safe file replacement with Windows Recycle Bin protection.

## 2. Design System — Broadcast Slate
- **Surface Palette:** `#161920` (base), `#1D222B` (deck), `#12151B` (well), `#262C38` (control).
- **Accents:** `#4F8BFF` (calibrated cobalt), `#D9A441` (anodized brass-gold for GPU/warnings), `#38C985` (studio emerald for savings/success), `#E85D68` (muted crimson for errors).
- **Typography:** `Segoe UI Variable Text` for crisp Russian UI + `Cascadia Mono` (`tabular-nums`) for timecodes, bitrates, and byte deltas.
- **Signature Feature:** «Шкала веса кадра» — live proportional Before/After mass gauge with bitrate-per-pixel health advisories, transforming cleanly into live telemetry during encoding and a post-compression action dock (`Скопировать файл (Ctrl+C)`, `Заменить оригинал`, `Показать в папке`, `Открыть`).

## 3. Compression & Output Modes
- **4 Compression Modes:** Target Size (MB), Quality (CRF/CQ), Target Percentage (%), Manual Bitrate (kbps).
- **Rich Controls:** GPU NVENC vs CPU (with automatic CPU fallback), H.264 / H.265 / AV1 / VP9, MP4 / MKV / WebM, resolution scaling (no upscale option + custom WxH), FPS cap/exact, 8/10-bit, HDR→SDR tonemap, `+faststart`, audio encode/copy/mute + loudness normalization + track selector, trim start/end, rotation/flip, denoise, metadata/subtitle stripping.
- **Output Actions:** Save Copy (`_compressed` or custom folder, non-colliding) or Atomic Replace Original (ffprobe validation → size-increase protection warning → Recycle Bin original → rename temp to final).
