# BookMapper

Catalog your books by scanning their barcodes on iPhone, then manage and share the library from any browser.

| Part | Stack | Where it runs |
|---|---|---|
| iOS app | SwiftUI, SwiftData, VisionKit (iOS 17+) | iPhone |
| API | ASP.NET Core 10 minimal APIs, EF Core, Identity bearer tokens | Render (Docker) |
| Web app | Blazor WebAssembly (.NET 10) | GitHub Pages |
| Database | PostgreSQL | Neon |

## Try it
The live demo is at [howellm.github.io/bookmapper](https://howellm.github.io/bookmapper/). The quickest way in is
**Try the demo**, which signs you in to a shared demo account with no sign-up. Everyone shares it, so its
settings can't be changed and its library holds up to 250 books.

New accounts need an invite code, which keeps bots out. To make your own test account, use this code:

> the app's name exactly as written in this page's title, then an underscore, then the word *Demo*
> with a capital D, with no spaces.

The code is case-sensitive. (It lives under `Registration` in
`server/BookMapper.Api/appsettings.json`.)

## Features
- **Scan**: VisionKit live barcode scanner (EAN-13 / ISBN). Scan → confirm → next book. Tap the keyboard icon to type an ISBN instead.
- **Lookup**: Open Library and Google Books are queried in parallel and merged. Neither needs a key.
- **Fallback**: when an ISBN isn't found (or the barcode is a UPC price code), search by title/author. The scanned ISBN is kept on the chosen result.
- **Sync**: sign in on the phone and the catalog syncs both ways with the server. It works offline and catches up later; if a book is edited in two places, the newest edit wins.
- **Web library**: search, add (by ISBN, title search or by hand), edit and delete books in the browser.
- **Public shelf**: pick a handle and share a read-only page of your books at `/u/<handle>`.
- **Export / import**: share as text or as a Plain Text, Markdown, CSV or JSON file; JSON exports import back in, skipping duplicates.

## How sync works
Each book has an id made on the device, so it can be created offline. `POST /api/sync` sends the device's
changes since its last cursor and returns everything newer on the server, with a new cursor. The cursor is a
per-user version counter, so no change is missed even if device clocks disagree. Deletions travel as
tombstones. On a device's first sync, local books that match a server book by ISBN adopt the server copy
instead of creating duplicates.

## Repository layout
```
bookmapper/               iOS app (open bookmapper.xcodeproj)
  Sync/                   API client, Keychain session, sync engine
server/
  BookMapper.Api/         ASP.NET Core API, EF Core migrations
  BookMapper.Web/         Blazor WebAssembly app
  BookMapper.Shared/      DTOs, ISBN logic and validation rules used by both
  BookMapper.Api.Tests/   xUnit integration tests (in-memory SQLite)
render.yaml               Render blueprint for the API
.github/workflows/        CI tests and the GitHub Pages deploy
```

## Running locally
Needs the .NET 10 SDK, PostgreSQL and Xcode 16.

```sh
# API on http://localhost:5174 (applies migrations to the local "bookmapper" database on startup)
cd server && dotnet run --project BookMapper.Api --launch-profile http

# Web app on http://localhost:5293
cd server && dotnet run --project BookMapper.Web

# Tests
cd server && dotnet test
```

The Debug build of the iOS app talks to `localhost`, so the Simulator can sync with the local API.

## Deploying
Everything below runs on free tiers.

1. **Database (Neon).** Create a project and copy the **direct** connection string (not the pooled one,
   because migrations run when the API starts). The `postgresql://` URL Neon shows works as is.
2. **API (Render).** New → Blueprint → choose this repo; `render.yaml` defines the service. Fill in
   `ConnectionStrings__Default` with the Neon string and `Cors__AllowedOrigins__0` with
   `https://<github-user>.github.io`. Once it's live, `https://<service>.onrender.com/health` returns `ok`.
   The free plan sleeps after 15 minutes idle; the web app pings it on load to wake it.
   Any host that runs a Dockerfile works too (build context `server/`, it listens on `$PORT` or 8080).
3. **Web app (GitHub Pages).** In the repo's Settings → Pages, set Source to **GitHub Actions**. Under
   Settings → Secrets and variables → Actions → Variables, add `API_BASE_URL` (the Render address) and,
   optionally, `DEMO_SHELF_HANDLE`. Then run the **Deploy web app** workflow. The site is at
   `https://<github-user>.github.io/bookmapper/`.
4. **iOS app.** Set `BOOKMAPPER_API_URL` and `BOOKMAPPER_WEB_URL` in the target's Release build settings.

## Limits and housekeeping
The demo runs on free tiers, so the API keeps abuse from filling them:
- Sign-up needs the invite code and allows 10 attempts per IP address per day. Sign-in allows 20 attempts a
  minute per IP address, and an account locks for 5 minutes after 5 wrong passwords.
- A library holds up to 500 books; the shared demo library holds 250.
- Once the database reaches 800 MB (`Storage:MaxDatabaseMegabytes`), new books, edits and new accounts are
  refused. Deleting still works. Neon's free plan stops all writes at 1 GB.

To clear out accounts, run these on your own computer against the live database (Render's free plan has no
shell). Use Neon's direct connection string:

```sh
cd server
export ConnectionStrings__Default='<Neon direct connection string>'
dotnet run --project BookMapper.Api -- accounts list             # every account, its books, and whether it's kept
dotnet run --project BookMapper.Api -- accounts keep <email>     # flag an account to survive purges
dotnet run --project BookMapper.Api -- accounts unkeep <email>
dotnet run --project BookMapper.Api -- accounts purge            # preview: lists what would be deleted
dotnet run --project BookMapper.Api -- accounts purge --yes      # delete every account that isn't kept
```

The demo account (`demo@bookmapper.example`, made by the API at startup, with no password) is always kept.
A purge refuses to run until at least one account is kept.

## Data sources
| Source | Endpoint | Notes |
|---|---|---|
| Open Library | `openlibrary.org/api/books`, `/search.json` | Free, no key. Primary source. |
| Google Books | `googleapis.com/books/v1/volumes` | Keyless requests share a global quota that is often exhausted. Set `Lookup__GoogleBooksApiKey` on the API (or `BookLookupService.googleBooksAPIKey` in the app) for reliable results. |

## Notes
- Barcode scanning needs a real device (A12 or newer). In the Simulator, use **Type ISBN**.
