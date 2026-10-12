import Foundation

/// A plain value describing a book. Used for lookup results, the edit form, and export/import files.
struct BookMetadata: Hashable, Identifiable {
    var isbn13 = ""
    var isbn10 = ""
    var title = ""
    var subtitle = ""
    var authors: [String] = []
    var publisher = ""
    var publishedDate = ""
    var pageCount: Int?
    var coverURL: URL?
    var subjects: [String] = []
    var summary = ""
    var notes = ""
    /// Where the data came from: "Open Library", "Google Books" or "Manual".
    var source = ""
    var dateAdded: Date?

    var id: String {
        isbn13.isEmpty ? "\(title.lowercased())|\(authors.first?.lowercased() ?? "")" : isbn13
    }

    var authorsDisplay: String { authors.joined(separator: ", ") }

    var fullTitle: String { subtitle.isEmpty ? title : "\(title): \(subtitle)" }

    /// Year pulled from dates like "October 1, 1988" or "1988-10-01".
    var publishedYear: String {
        publishedDate.firstMatch(of: /\d{4}/).map { String($0.output) } ?? publishedDate
    }

    /// Fills any empty fields from another record (e.g. Google Books filling gaps in an Open Library result).
    func filling(from other: BookMetadata) -> BookMetadata {
        var merged = self
        if merged.isbn10.isEmpty { merged.isbn10 = other.isbn10 }
        if merged.title.isEmpty { merged.title = other.title }
        if merged.subtitle.isEmpty { merged.subtitle = other.subtitle }
        if merged.authors.isEmpty { merged.authors = other.authors }
        if merged.publisher.isEmpty { merged.publisher = other.publisher }
        if merged.publishedDate.isEmpty { merged.publishedDate = other.publishedDate }
        if merged.pageCount == nil { merged.pageCount = other.pageCount }
        if merged.coverURL == nil { merged.coverURL = other.coverURL }
        if merged.subjects.isEmpty { merged.subjects = other.subjects }
        if merged.summary.isEmpty { merged.summary = other.summary }
        return merged
    }
}

// Lenient decoding so catalogs exported by older or hand-edited files still import.
extension BookMetadata: Codable {
    private enum CodingKeys: String, CodingKey {
        case isbn13, isbn10, title, subtitle, authors, publisher, publishedDate, pageCount
        case coverURL, subjects, summary, notes, source, dateAdded
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        isbn13 = try c.decodeIfPresent(String.self, forKey: .isbn13) ?? ""
        isbn10 = try c.decodeIfPresent(String.self, forKey: .isbn10) ?? ""
        title = try c.decodeIfPresent(String.self, forKey: .title) ?? ""
        subtitle = try c.decodeIfPresent(String.self, forKey: .subtitle) ?? ""
        authors = try c.decodeIfPresent([String].self, forKey: .authors) ?? []
        publisher = try c.decodeIfPresent(String.self, forKey: .publisher) ?? ""
        publishedDate = try c.decodeIfPresent(String.self, forKey: .publishedDate) ?? ""
        pageCount = try c.decodeIfPresent(Int.self, forKey: .pageCount)
        coverURL = try? c.decodeIfPresent(URL.self, forKey: .coverURL)
        subjects = try c.decodeIfPresent([String].self, forKey: .subjects) ?? []
        summary = try c.decodeIfPresent(String.self, forKey: .summary) ?? ""
        notes = try c.decodeIfPresent(String.self, forKey: .notes) ?? ""
        source = try c.decodeIfPresent(String.self, forKey: .source) ?? ""
        dateAdded = try? c.decodeIfPresent(Date.self, forKey: .dateAdded)
    }
}
