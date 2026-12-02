# YAT User Manual Build Guide

- **Source**: `YAT-User-Manual-v0.7.x-zh-TW.md`
- **Output**: `YAT-User-Manual-v0.7.x-zh-TW.pdf`

## Prerequisites

- **Python 3.10+** (uses Python standard library only; no third-party `pip` packages required).
- **Microsoft Edge** (`msedge.exe`) or **Google Chrome** (`chrome.exe`) for headless HTML-to-PDF rendering.

## Build Command

```powershell
py build-pdf.py
```

Optional arguments:
- `--input <path>`: Input Markdown path (defaults to `YAT-User-Manual-v0.7.x-zh-TW.md`).
- `--output <path>`: Output PDF path (defaults to `YAT-User-Manual-v0.7.x-zh-TW.pdf`).
- `--browser <path>`: Explicit path to `msedge.exe` or `chrome.exe`.
