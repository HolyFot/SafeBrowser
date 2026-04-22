# SafeBrowser

A private, **text-only** browser and bulk page-text downloader for Windows.
No JavaScript. No CSS. No images. No trackers. No surprises — just text.

- **Language / framework:** C# 13, .NET 9, Windows Forms
- **UI:** Dark-mode tabbed GUI (Browser + Downloader)
- **Binary:** single-file `SafeBrowser.exe`

---

## Features

### Browser tab

- Address bar with history (Back / Forward / Reload / Stop / Home)
- Pages are fetched as plain text; all HTML is stripped before display
- Numbered list of links at the bottom of each page; clicking a link navigates inside the tab
- "↓ Downloader" button sends the current URL to the Downloader tab
- Home page with quick links

### Downloader tab

- Fetches a URL and extracts all `<a href>` links
- Checklist of discovered links — Select All / Select None / **Open in Browser**
- Configurable max links, concurrent workers, same-domain-only filter, optional save of the source page
- Concurrent downloads with cancel support
- Writes clean `.txt` files to `Documents\SafeBrowser\session_<timestamp>\`
- Progress bar, per-link status, custom output folder

### Safety / security

- **`http` / `https` only** — `file://`, `javascript:`, `mailto:`, etc. are blocked
- **No private network access** — loopback, `10/8`, `127/8`, `169.254/16`, `172.16/12`, `192.168/16`, multicast, and IPv6 link-local / site-local / unique-local / loopback / multicast are rejected (reduces SSRF risk)
- **Text content types only** — `text/*`, `application/json`, `application/xml`, `application/xhtml+xml`. Anything else is refused before download.
- **10 MB per-response cap**, 30 s timeout, max 10 redirects
- **No script / style / DOM execution** — `<script>`, `<style>`, comments, and all tags are removed; only inert text is shown
- **Disabled link auto-detection** in the reader; only URLs we explicitly marked are clickable
- **Sanitized filenames** (no path separators, invalid chars stripped, length-capped, no overwrite)
- **TLS 1.2 / 1.3 only** when supported by the OS

### Anti-crawler / site-compatibility

- Pool of rotating realistic browser **User-Agents** (Chrome / Edge / Firefox / Safari)
- Full browser-like header set: `Accept`, `Accept-Language`, `Accept-Encoding` (gzip / deflate / br), `Sec-Fetch-*`, `Upgrade-Insecure-Requests`, `DNT`
- **Cookie jar enabled** so sites that issue session / challenge cookies can complete a handshake on the retry
- **Referer chaining** — subsequent requests carry the source page as `Referer` and switch `Sec-Fetch-Site` between `same-origin` and `cross-site`
- **Per-host throttling with jitter** — 500–1200 ms spacing between requests to the same host
- **Retry with backoff** up to 3 attempts on 429 / 503 / 403 / 5xx, honoring `Retry-After` (seconds or HTTP-date)

---

## Requirements

- Windows 10 1809 or newer (x64)
- Build-time: [.NET 9 SDK](https://dotnet.microsoft.com/download)
- Run-time (framework-dependent build): [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download) — or use `-SelfContained` for a portable exe

---

## Build

Either script works. Run from the project root (`f:\Projects\SafeBrowser`).

### Windows batch

```bat
build.bat
```

### PowerShell

```powershell
# Framework-dependent single-file exe (small)
.\build.ps1

# Build and launch
.\build.ps1 -Run
```


## Run

Just double-click `publish\SafeBrowser.exe`, or:

```powershell
dotnet run
```

---

## Project layout

| File | Purpose |
| --- | --- |
| [Program.cs](Program.cs) | Entry point |
| [MainForm.cs](MainForm.cs) | All UI and logic (tabs, browser, downloader, HTTP, HTML→text) |
| [SafeBrowser.csproj](SafeBrowser.csproj) | Project file, target `net9.0-windows`, WinForms |
| [NuGet.Config](NuGet.Config) | Local NuGet config that clears a broken VS fallback folder |
| [app.ico](app.ico) | Embedded application icon (multi-size BMP-based ICO) |
| [make-icon.ps1](make-icon.ps1) | Generates `app.ico` from scratch using `System.Drawing` |
| [build.bat](build.bat) / [build.ps1](build.ps1) | One-click publish scripts |

---

## How the reader works

1. HTTP request uses a randomized desktop User-Agent with realistic client hints and a cookie jar.
2. The response's `Content-Type` must be textual; otherwise the request is rejected.
3. The body is read with a streaming 10 MB cap.
4. `<script>` and `<style>` blocks, HTML comments, and all remaining tags are removed via regex.
5. HTML entities are decoded.
6. Block-level closing tags become newlines; whitespace is collapsed.
7. Anchor `href` values are extracted in parallel and presented as a numbered list below the body.
8. Only the visible URL text is marked with `CFE_LINK` on the `RichTextBox`, so `LinkClicked` always receives a valid URL.

The rendering pipeline never executes anything — no script engine, no HTML parser, no image decoder, no WebView.

---

## Limitations

- Sites that require JavaScript to render their content will appear blank or show a placeholder message from the page
- Sites behind aggressive bot-protection (e.g. some Cloudflare "I'm under attack" pages) may still refuse requests
- Only the first 10 MB of any response is read
- Responses that aren't textual (PDF, images, binaries) are intentionally rejected

---

## License

Released under the [MIT License](LICENSE). No warranty.