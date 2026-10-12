# BookMapper

iOS app (SwiftUI + SwiftData, iOS 17+) for cataloging books by scanning their ISBN barcodes.

## Features
- **Scan**: VisionKit live barcode scanner (EAN-13 / ISBN). Scan → confirm → next book. Tap the keyboard icon to type an ISBN instead.
- **Lookup**: Open Library and Google Books are queried in parallel and merged. Neither needs a key.
- **Fallback**: when an ISBN isn't found (or the barcode is a UPC price code), search by title/author. The scanned ISBN is kept on the chosen result.
- **Export**: share as text (to Notes, Messages, Mail) or as a Plain Text, Markdown, CSV or JSON file.
- **Import**: JSON exports can be imported by anyone with BookMapper, and duplicates are skipped.

## Data sources
| Source | Endpoint | Notes |
|---|---|---|
| Open Library | `openlibrary.org/api/books`, `/search.json` | Free, no key. Primary source. |
| Google Books | `googleapis.com/books/v1/volumes` | Keyless requests share a global quota that is often exhausted. Set `BookLookupService.googleBooksAPIKey` to a free key for reliable results. |

## Notes
- Barcode scanning needs a real device (A12 or newer). In the Simulator, use **Type ISBN**.
