import Foundation
import Observation
import SwiftData

/// Keeps the on-device catalog and the server in step.
///
/// Each sync sends this device's unsynced edits and deletions, then applies everything that changed on the
/// server since the last sync (the server returns both in one response). The server decides conflicts: the
/// newest edit of a book wins. The app always works offline; syncing just catches up when it can.
@MainActor
@Observable
final class SyncService {
    enum Status: Equatable {
        case idle
        case syncing
        case failed(String)
    }

    private(set) var status: Status = .idle
    private(set) var lastSyncedAt: Date?
    /// Books that can't be uploaded until they're edited (e.g. notes longer than the server allows).
    private(set) var problems: [String] = []

    private let container: ModelContainer
    private let account: AccountStore
    private let api: APIClient?
    private var scheduled: Task<Void, Never>?
    private var syncAgain = false

    private var context: ModelContext { container.mainContext }

    /// The server's change counter as of this device's last sync. Zero means "never synced with this account".
    private var cursor: Int64 {
        get { Int64(UserDefaults.standard.integer(forKey: "BookMapper.syncCursor")) }
        set { UserDefaults.standard.set(Int(newValue), forKey: "BookMapper.syncCursor") }
    }

    init(container: ModelContainer, account: AccountStore, api: APIClient?) {
        self.container = container
        self.account = account
        self.api = api
        account.onSignOut = { [weak self] in self?.forgetAccount() }
        prepareLocalBooks()
    }

    // MARK: - Triggers

    /// Syncs a couple of seconds after the last local change, so a burst of scans becomes one request.
    func scheduleSync() {
        scheduled?.cancel()
        scheduled = Task {
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled else { return }
            await syncNow()
        }
    }

    func syncNow() async {
        guard let api, account.isSignedIn else { return }
        guard status != .syncing else {
            syncAgain = true
            return
        }

        status = .syncing
        do {
            try await performSync(api)
            status = .idle
            lastSyncedAt = .now
        } catch APIError.unauthorized {
            status = .idle // AccountStore has signed out and explained why
        } catch {
            status = .failed(error.localizedDescription)
        }

        if syncAgain {
            syncAgain = false
            await syncNow()
        }
    }

    // MARK: - Sync

    private static let batchSize = 500 // the server's per-request limit

    private func performSync(_ api: APIClient) async throws {
        var since = cursor
        if since == 0 { try await adoptMatchingServerBooks(api) }

        var problems: [String] = []
        let dirty = try context.fetch(FetchDescriptor<Book>(predicate: #Predicate { $0.needsSync }))
        var books: [Book] = []
        for book in dirty {
            if let problem = Self.problem(with: book) {
                problems.append("“\(book.title)”: \(problem)")
            } else {
                books.append(book)
            }
        }
        var deletions = try context.fetch(FetchDescriptor<PendingDeletion>())
        self.problems = problems

        // Always at least one request, so a device with nothing to send still pulls.
        repeat {
            let bookBatch = Array(books.prefix(Self.batchSize))
            books.removeFirst(bookBatch.count)
            let deletionBatch = Array(deletions.prefix(Self.batchSize - bookBatch.count))
            deletions.removeFirst(deletionBatch.count)

            // Remember what was sent, so an edit made while the request is in flight isn't marked synced.
            let sentVersions = Dictionary(bookBatch.map { ($0.remoteID!, $0.updatedAt) }, uniquingKeysWith: { a, _ in a })
            let changes = bookBatch.map(Self.dto(from:)) + deletionBatch.map(Self.tombstone(for:))

            let request = SyncRequest(since: since, changes: changes)
            let response = try await account.authorized { try await api.sync(request, token: $0) }

            for book in bookBatch where book.updatedAt == sentVersions[book.remoteID!] ?? nil {
                book.needsSync = false
            }
            for deletion in deletionBatch { context.delete(deletion) }
            try apply(response.changes)
            try context.save()

            since = response.cursor
            cursor = since
        } while !books.isEmpty || !deletions.isEmpty
    }

    /// Applies the server's copy of each changed book, unless this device edited that book again meanwhile
    /// (that edit goes up next time, and the server picks the newer one).
    private func apply(_ changes: [BookDTO]) throws {
        guard !changes.isEmpty else { return }
        let locals = try context.fetch(FetchDescriptor<Book>())
        var byID = Dictionary(locals.compactMap { book in book.remoteID.map { ($0, book) } }, uniquingKeysWith: { a, _ in a })

        for change in changes {
            let local = byID[change.id]
            if local?.needsSync == true { continue }

            if change.isDeleted {
                if let local { context.delete(local) }
            } else if let local {
                Self.update(local, from: change)
            } else {
                let book = Book(Self.metadata(from: change))
                Self.update(book, from: change)
                context.insert(book)
                byID[change.id] = book
            }
        }
    }

    /// First sync with an account: a book already on the server (added on the web or another phone) that is also
    /// on this device with the same ISBN becomes one book, instead of a duplicate. The newer copy wins.
    private func adoptMatchingServerBooks(_ api: APIClient) async throws {
        let server = try await account.authorized { try await api.sync(SyncRequest(since: 0, changes: []), token: $0) }.changes
        var localByISBN: [String: Book] = [:]
        for book in try context.fetch(FetchDescriptor<Book>()) where !book.isbn13.isEmpty {
            localByISBN[book.isbn13] = localByISBN[book.isbn13] ?? book
        }
        for remote in server where !remote.isbn13.isEmpty {
            guard let local = localByISBN.removeValue(forKey: remote.isbn13), local.remoteID != remote.id else { continue }
            local.remoteID = remote.id
            local.needsSync = true
        }
        try context.save()
    }

    // MARK: - Accounts

    /// Gives every book saved before sync existed an id and timestamp, so it can be uploaded.
    private func prepareLocalBooks() {
        guard let books = try? context.fetch(FetchDescriptor<Book>(predicate: #Predicate { $0.remoteID == nil })),
              !books.isEmpty else { return }
        for book in books {
            book.remoteID = UUID()
            book.updatedAt = book.dateAdded
            book.needsSync = true
        }
        try? context.save()
    }

    /// After sign-out the books stay on this device, ready to upload to whichever account signs in next.
    private func forgetAccount() {
        scheduled?.cancel()
        cursor = 0
        lastSyncedAt = nil
        problems = []
        status = .idle
        try? context.delete(model: PendingDeletion.self)
        for book in (try? context.fetch(FetchDescriptor<Book>())) ?? [] {
            book.needsSync = true
        }
        try? context.save()
    }

    // MARK: - Mapping

    private static func dto(from book: Book) -> BookDTO {
        BookDTO(
            id: book.remoteID!, isbn13: book.isbn13, isbn10: book.isbn10, title: book.title, subtitle: book.subtitle,
            authors: book.authors, publisher: book.publisher, publishedDate: book.publishedDate, pageCount: book.pageCount,
            coverUrl: book.coverURL?.absoluteString, subjects: book.subjects, summary: book.summary, notes: book.notes,
            source: book.source, dateAdded: book.dateAdded, updatedAt: book.updatedAt ?? book.dateAdded
        )
    }

    private static func tombstone(for deletion: PendingDeletion) -> BookDTO {
        BookDTO(id: deletion.remoteID, dateAdded: deletion.deletedAt, updatedAt: deletion.deletedAt, isDeleted: true)
    }

    private static func metadata(from dto: BookDTO) -> BookMetadata {
        BookMetadata(
            isbn13: dto.isbn13, isbn10: dto.isbn10, title: dto.title, subtitle: dto.subtitle, authors: dto.authors,
            publisher: dto.publisher, publishedDate: dto.publishedDate, pageCount: dto.pageCount,
            coverURL: dto.coverUrl.flatMap(URL.init(string:)), subjects: dto.subjects, summary: dto.summary,
            notes: dto.notes, source: dto.source, dateAdded: dto.dateAdded
        )
    }

    private static func update(_ book: Book, from dto: BookDTO) {
        book.apply(metadata(from: dto))
        book.dateAdded = dto.dateAdded
        book.remoteID = dto.id
        book.updatedAt = dto.updatedAt
        book.needsSync = false
    }

    /// The server's limits, in UTF-16 units like .NET string lengths (BookRules in BookMapper.Shared), checked here so one oversized book
    /// is reported instead of failing the whole sync.
    private static func problem(with book: Book) -> String? {
        if book.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return "a title is required." }
        if book.title.utf16.count > 500 || book.subtitle.utf16.count > 500 { return "the title or subtitle is over 500 characters." }
        if book.isbn13.utf16.count > 20 || book.isbn10.utf16.count > 20 { return "the ISBN is over 20 characters." }
        if book.authors.count > 20 || book.authors.contains(where: { $0.utf16.count > 200 }) { return "too many or too long authors." }
        if book.publisher.utf16.count > 200 { return "the publisher is over 200 characters." }
        if book.publishedDate.utf16.count > 50 { return "the published date is over 50 characters." }
        if let pages = book.pageCount, !(1...100_000).contains(pages) { return "the page count must be 1 to 100,000." }
        if let url = book.coverURL, url.absoluteString.utf16.count > 1000 || !["http", "https"].contains(url.scheme ?? "") {
            return "the cover link isn't a web address."
        }
        if book.subjects.count > 30 || book.subjects.contains(where: { $0.utf16.count > 200 }) { return "too many or too long subjects." }
        if book.summary.utf16.count > 10_000 { return "the description is over 10,000 characters." }
        if book.notes.utf16.count > 5_000 { return "notes are over 5,000 characters." }
        if book.source.utf16.count > 50 { return "the source is over 50 characters." }
        return nil
    }
}
