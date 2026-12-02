# 🏠 Tyresö Apartment Watch

Dark-mode **ASP.NET Core Blazor (.NET 10)** website for monitoring apartments listed by [Tyresö Bostadsförmedling](https://www.bostadtyreso.se/ledigt/lagenhet). Stores dated JSON snapshots and caches listing photographs on local disk. No SQL database.

![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Blazor](https://img.shields.io/badge/Blazor-Interactive%20Server-7C3AED)
![Storage](https://img.shields.io/badge/Storage-JSON-238636)
![Theme](https://img.shields.io/badge/Theme-Dark-161b22)

## ✨ Features

- 🌙 GitHub-inspired dark mode, with purple accents and responsive apartment cards.
- 🏘️ Downloads apartment details from the public listing pages using Playwright.
- 🖼️ Downloads available JPEG/PNG/WebP photos to `wwwroot/images/`.
- 📅 Creates or updates `Data/yyyy-MM-dd.json` using **Europe/Stockholm** date.
- 🔁 Runs a synchronization at startup, then every **120 minutes** while the server is running.
- 🔘 Manual **Synchronize now** button.
- 🔍 Search by address/title or full listing details.
- 🗓️ Select a historical date from existing JSON snapshots.
- 🧾 Keeps already-seen records in the same day's snapshot, and records first/last seen times.
- 🔗 Original listing links; no registration or database setup required.

## 🚀 Run locally

Requires the **.NET 10 SDK**, **PowerShell** and an environment that can run Chromium.

```powershell
dotnet restore
dotnet build
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
dotnet run
```

Open the localhost URL printed in your terminal.

Linux users may need to install additional browser libraries via the Playwright install script. The application does not include credentials; use on a trusted local machine unless you add authentication and rate limiting.

## 🗂️ Project layout

```text
tybo-walter/
├── .github/workflows/build.yml     # CI build on main
├── Components/
│   ├── Pages/Home.razor             # Dashboard and archive picker
│   ├── App.razor
│   ├── Routes.razor
│   └── _Imports.razor
├── Data/                            # yyyy-MM-dd.json created at runtime
├── wwwroot/
│   ├── images/                      # Cached photographs created at runtime
│   └── app.css                      # Dark theme
├── ListingStore.cs                  # Playwright scraper, JSON storage, scheduled sync
├── Program.cs
├── appsettings.json
└── TyresoApartments.csproj
```

## ⚙️ Configuration

Edit `appsettings.json`:

```json
{
  "Scraper": {
    "SourceUrl": "https://www.bostadtyreso.se/ledigt/lagenhet",
    "ListingSelector": "a[href*='/ledigt/detalj/id/']",
    "ImageSelector": "main img",
    "IntervalMinutes": 120,
    "MaxImagesPerListing": 12
  }
}
```

The source site's HTML is dynamically rendered. Selectors are **provisional** and might need adjustment if the website changes. The scraper waits for listing links, opens detail pages, and attempts to save their images. It reports errors when no listings could be verified rather than replacing an existing snapshot with empty data.

### Example JSON format (illustrative only)

```json
{
  "date": "2026-12-02",
  "updated": "2026-12-02T08:00:00+00:00",
  "apartments": [
    {
      "id": "sha256-of-listing-url",
      "title": "Example address",
      "details": "Listing details",
      "url": "https://www.bostadtyreso.se/ledigt/detalj/id/example",
      "images": ["/images/hashed-photo.jpg"],
      "firstSeen": "2026-12-02T08:00:00+00:00",
      "lastSeen": "2026-12-02T08:00:00+00:00"
    }
  ]
}
```

JSON files and locally downloaded images are deliberately excluded from Git using `.gitignore`. To archive them, back up `Data/` and `wwwroot/images/` outside Git or configure storage separately.

## ⚠️ Verification and limitations

- The app was prepared from the project source, **but a live Playwright scrape and a local .NET compile were not run in this environment**. The repository has an Actions build workflow so compilation can be checked on GitHub.
- The listing link structure `/ledigt/detalj/id/...` was confirmed from public search results; the actual JavaScript-generated list and image selectors have not been independently verified.
- Historical JSON files are only created on dates when the running app successfully synchronizes. Earlier history is not fabricated.
- Listing information is currently saved as raw text; rent, room count, floor, and area filters are future improvements.
- Check the source website's terms, robots guidance, server load and photo licensing. Do not redistribute copyrighted photos without permission. Do not bypass login, captchas, or other access controls.
