# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build & Run

```bash
# Build
dotnet build

# Run API server (http://localhost:5073, Swagger at /)
dotnet run --project src/MaxContact.Api
```

## Architecture

Two-project .NET 9.0 solution for automating Max Messenger (web.max.ru) via headless Chromium:

- **MaxContact.Core** — class library: browser automation (PuppeteerSharp), QR extraction, session persistence
- **MaxContact.Api** — ASP.NET Web API: REST endpoints, Swagger UI

### Service Layer (all singletons via `AddMaxContact()`)

- `BrowserService` — manages PuppeteerSharp/Chromium lifecycle, creates pages with spoofed UA and 1280x800 viewport
- `MaxAuthService` — orchestrates auth flow (QR extraction, WebSocket interception, contact search)
- `SessionStorageService` — persists cookies/session data to `sessions/{sessionId}/`

### API Endpoints

| Method | Route | Purpose |
|--------|-------|---------|
| POST | /api/auth/start | Start QR auth session |
| GET | /api/auth/qr/{sessionId} | Get current QR value |
| GET | /api/auth/status/{sessionId} | Check auth status |
| POST | /api/auth/wait/{sessionId} | Long-poll for QR scan (120s) |
| POST | /api/auth/findIdByPhone/{sessionId} | Find user ID by phone number |

### QR Extraction Strategy

1. **WebSocket** (primary) — intercepts WS messages with `payload.qrLink` (opcode 288)
2. **Screenshot + ZXing** (fallback) — screenshots SVG element, decodes with ZXing.Net

## web.max.ru Specifics

- SvelteKit SPA: hydration takes 10-20+ seconds, use generous timeouts
- QR SVG selector: `div.qr svg` (most reliable), also `form.auth svg`
- Page has a hidden icon sprite `<svg aria-hidden="true">` with 246+ symbols — must be filtered
- SVG fills use `var(--icon-primary)` / `currentColor` — dark theme makes QR invisible; inject `color:#000000`
- QR value format: `https://max.ru/:auth/{uuid}`
- Contact search navigates to `https://web.max.ru/{userId}` — extract ID from URL path

## Key Directories

- `sessions/` — browser user data and saved cookies (gitignored)
- `img/` — debug screenshots, SVG dumps (gitignored, keep `.gitkeep`)

## Language

User communicates in Russian.
