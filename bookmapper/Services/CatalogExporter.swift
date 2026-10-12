import Foundation

enum ExportFormat: String, CaseIterable, Identifiable {
    case text, markdown, csv, json

    var id: Self { self }

    var title: String {
        switch self {
        case .text: "Plain Text"
        case .markdown: "Markdown"
        case .csv: "CSV (Spreadsheet)"
        case .json: "BookMapper (JSON)"
        }
    }

    var fileExtension: String {
        switch self {
        case .text: "txt"
        case .markdown: "md"
        case .csv: "csv"
        case .json: "json"
        }
    }

    var footer: String {
        switch self {
        case .text: "Readable anywhere — Notes, Files, email."
        case .markdown: "Formatted list for Markdown editors like Obsidian or Bear."
        case .csv: "Opens in Numbers, Excel or Google Sheets."
        case .json: "Full detail. Anyone with BookMapper can import this file into their own catalog."
        }
    }
}

/// Wrapper written to .json exports so files can be recognized and versioned on import.
private struct CatalogFile: Codable {
    var app = "BookMapper"
    var version = 1
    var exportedAt: Date
    var books: [BookMetadata]
}

enum CatalogExporter {
    static func render(_ books: [BookMetadata], as format: ExportFormat) -> String {
        switch format {
        case .text: plainText(books)
        case .markdown: markdown(books)
        case .csv: csv(books)
        case .json: json(books)
        }
    }

    /// Writes the catalog to a temporary file suitable for the share sheet.
    static func writeFile(_ books: [BookMetadata], as format: ExportFormat) throws -> URL {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("Export", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let date = Date.now.formatted(.iso8601.year().month().day())
        let url = directory.appendingPathComponent("BookMapper Catalog \(date).\(format.fileExtension)")
        try render(books, as: format).write(to: url, atomically: true, encoding: .utf8)
        return url
    }

    /// Reads a BookMapper JSON export (or a bare array of books).
    static func importJSON(from data: Data) throws -> [BookMetadata] {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        if let file = try? decoder.decode(CatalogFile.self, from: data) {
            return file.books
        }
        return try decoder.decode([BookMetadata].self, from: data)
    }

    // MARK: - Formats

    private static var exportDate: String { Date.now.formatted(date: .long, time: .omitted) }

    private static func countLabel(_ count: Int) -> String { count == 1 ? "1 book" : "\(count) books" }

    private static func detailLine(_ book: BookMetadata) -> String {
        var parts: [String] = []
        if !book.isbn13.isEmpty { parts.append("ISBN \(book.isbn13)") }
        if !book.publisher.isEmpty { parts.append(book.publisher) }
        if !book.publishedYear.isEmpty { parts.append(book.publishedYear) }
        if let pages = book.pageCount { parts.append("\(pages) pages") }
        return parts.joined(separator: " · ")
    }

    private static func plainText(_ books: [BookMetadata]) -> String {
        var lines = ["Book Catalog — \(countLabel(books.count))", "Exported \(exportDate) from BookMapper", ""]
        for (index, book) in books.enumerated() {
            lines.append("\(index + 1). \(book.fullTitle)")
            if !book.authors.isEmpty { lines.append("   by \(book.authorsDisplay)") }
            let details = detailLine(book)
            if !details.isEmpty { lines.append("   \(details)") }
            if !book.notes.isEmpty { lines.append("   Notes: \(book.notes)") }
            lines.append("")
        }
        return lines.joined(separator: "\n")
    }

    private static func markdown(_ books: [BookMetadata]) -> String {
        var lines = ["# Book Catalog", "", "_\(countLabel(books.count)) · exported \(exportDate)_", ""]
        for book in books {
            var line = "- **\(book.fullTitle)**"
            if !book.authors.isEmpty { line += " — \(book.authorsDisplay)" }
            lines.append(line)
            let details = detailLine(book)
            if !details.isEmpty { lines.append("  - \(details)") }
            if !book.notes.isEmpty { lines.append("  - _\(book.notes)_") }
        }
        return lines.joined(separator: "\n") + "\n"
    }

    private static func csv(_ books: [BookMetadata]) -> String {
        let header = ["Title", "Subtitle", "Authors", "ISBN-13", "ISBN-10", "Publisher", "Published", "Pages", "Subjects", "Notes", "Date Added"]
        let rows = books.map { book in
            [
                book.title, book.subtitle, book.authors.joined(separator: "; "), book.isbn13, book.isbn10,
                book.publisher, book.publishedDate, book.pageCount.map(String.init) ?? "",
                book.subjects.joined(separator: "; "), book.notes,
                book.dateAdded?.formatted(.iso8601.year().month().day()) ?? "",
            ]
        }
        return ([header] + rows)
            .map { $0.map(csvField).joined(separator: ",") }
            .joined(separator: "\r\n") + "\r\n"
    }

    private static func csvField(_ value: String) -> String {
        guard value.contains(where: { ",\"\n\r".contains($0) }) else { return value }
        return "\"" + value.replacingOccurrences(of: "\"", with: "\"\"") + "\""
    }

    private static func json(_ books: [BookMetadata]) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        encoder.dateEncodingStrategy = .iso8601
        let data = (try? encoder.encode(CatalogFile(exportedAt: .now, books: books))) ?? Data()
        return String(decoding: data, as: UTF8.self)
    }
}
