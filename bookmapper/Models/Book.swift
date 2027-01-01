import Foundation
import SwiftData

/// A book saved in the catalog.
@Model
final class Book {
    var isbn13: String = ""
    var isbn10: String = ""
    var title: String = ""
    var subtitle: String = ""
    var authors: [String] = []
    var publisher: String = ""
    var publishedDate: String = ""
    var pageCount: Int?
    var coverURL: URL?
    var subjects: [String] = []
    var summary: String = ""
    var notes: String = ""
    var source: String = ""
    var dateAdded: Date = Date()

    // MARK: Sync
    // Optional so catalogs saved before sync existed migrate without a custom migration;
    // SyncService.prepareLocalBooks() fills them in on launch.

    /// The book's id on the server. Made on this device, so a book keeps one identity offline and online.
    var remoteID: UUID?
    /// When the book was last edited. The newest edit wins when two devices change the same book.
    var updatedAt: Date?
    /// True when this device has changes the server hasn't seen yet.
    var needsSync: Bool = true

    init(_ metadata: BookMetadata) {
        apply(metadata)
        dateAdded = metadata.dateAdded ?? .now
        remoteID = UUID()
        updatedAt = .now
        needsSync = true
    }

    /// Applies an edit made on this device and queues it for the next sync.
    func edit(_ metadata: BookMetadata) {
        apply(metadata)
        updatedAt = .now
        needsSync = true
    }

    /// Copies every field except `dateAdded` from the metadata.
    func apply(_ m: BookMetadata) {
        isbn13 = m.isbn13
        isbn10 = m.isbn10
        title = m.title
        subtitle = m.subtitle
        authors = m.authors
        publisher = m.publisher
        publishedDate = m.publishedDate
        pageCount = m.pageCount
        coverURL = m.coverURL
        subjects = m.subjects
        summary = m.summary
        notes = m.notes
        source = m.source
    }

    var metadata: BookMetadata {
        BookMetadata(
            isbn13: isbn13, isbn10: isbn10, title: title, subtitle: subtitle, authors: authors,
            publisher: publisher, publishedDate: publishedDate, pageCount: pageCount, coverURL: coverURL,
            subjects: subjects, summary: summary, notes: notes, source: source, dateAdded: dateAdded
        )
    }

    /// Last name of the first author, for sorting.
    var authorSortKey: String {
        authors.first?.split(separator: " ").last.map(String.init) ?? ""
    }

    func matches(_ query: String) -> Bool {
        [title, subtitle, publisher, isbn13, isbn10, notes, authors.joined(separator: " ")]
            .contains { $0.localizedCaseInsensitiveContains(query) }
    }
}

/// A book deleted on this device whose deletion hasn't reached the server yet.
@Model
final class PendingDeletion {
    var remoteID: UUID = UUID()
    var deletedAt: Date = Date()

    init(remoteID: UUID) {
        self.remoteID = remoteID
    }
}

extension ModelContext {
    /// Deletes a book here and remembers to delete it on the server and other devices too.
    func deleteBook(_ book: Book) {
        if let remoteID = book.remoteID {
            insert(PendingDeletion(remoteID: remoteID))
        }
        delete(book)
    }

    func book(withISBN isbn13: String) -> Book? {
        var descriptor = FetchDescriptor<Book>(predicate: #Predicate { $0.isbn13 == isbn13 })
        descriptor.fetchLimit = 1
        return try? fetch(descriptor).first
    }
}
