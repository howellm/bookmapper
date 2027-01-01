import Foundation

enum LookupError: LocalizedError {
    case network(Error)

    var errorDescription: String? {
        "Couldn't reach the book databases. Check your connection and try again."
    }
}

/// Looks books up in two free, keyless sources and merges the results:
/// - Open Library (openlibrary.org): Internet Archive's open catalog
/// - Google Books (googleapis.com/books/v1): broad coverage, especially for newer titles
struct BookLookupService: Sendable {
    static let shared = BookLookupService()

    /// Optional. Keyless Google Books requests share a global daily quota that is often exhausted, so
    /// lookups then rely on Open Library alone. A free key from console.cloud.google.com
    /// (enable "Books API", create an API key) gives you your own 1,000 requests/day.
    static let googleBooksAPIKey = ""

    private let session: URLSession = {
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 15
        // Open Library asks clients to identify themselves.
        config.httpAdditionalHeaders = ["User-Agent": "BookMapper/1.0 (iOS)"]
        return URLSession(configuration: config)
    }()

    /// Open Library mixes machine tags ("nyt:hardcover-fiction=2021-05-23", "series:Dune") in with
    /// real subjects. Drops those and duplicates, and keeps the first eight. Matches the server.
    private func cleanSubjects(_ subjects: [String]) -> [String] {
        var seen = Set<String>()
        return Array(subjects.filter { !$0.contains(":") && seen.insert($0.lowercased()).inserted }.prefix(8))
    }

    // MARK: - ISBN lookup

    /// Returns nil when neither source knows the ISBN. Throws only if both sources were unreachable.
    func lookup(isbn13: String) async throws -> BookMetadata? {
        async let openLibrary = capture { try await openLibraryEdition(isbn13) }
        async let googleBooks = capture { try await googleBooksVolume(isbn13) }
        let (ol, gb) = await (openLibrary, googleBooks)

        if case .failure(let error) = ol, case .failure = gb {
            throw LookupError.network(error)
        }
        let candidates = [try? ol.get(), try? gb.get()].compactMap { $0 }
        guard var result = candidates.first else { return nil }
        for other in candidates.dropFirst() {
            result = result.filling(from: other)
        }
        // The scanned ISBN is authoritative for the physical copy in hand.
        result.isbn13 = isbn13
        if result.isbn10.isEmpty { result.isbn10 = ISBN.isbn10(fromISBN13: isbn13) ?? "" }
        return result
    }

    // MARK: - Title / author search

    func search(title: String, author: String) async throws -> [BookMetadata] {
        let title = title.trimmingCharacters(in: .whitespacesAndNewlines)
        let author = author.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !title.isEmpty || !author.isEmpty else { return [] }

        async let openLibrary = capture { try await openLibrarySearch(title: title, author: author) }
        async let googleBooks = capture { try await googleBooksSearch(title: title, author: author) }
        let (ol, gb) = await (openLibrary, googleBooks)

        if case .failure(let error) = ol, case .failure = gb {
            throw LookupError.network(error)
        }
        var seen = Set<String>()
        let combined = ((try? ol.get()) ?? []) + ((try? gb.get()) ?? [])
        return combined.filter { !$0.title.isEmpty && seen.insert($0.id).inserted }
    }

    // MARK: - Open Library

    private func openLibraryEdition(_ isbn: String) async throws -> BookMetadata? {
        var components = URLComponents(string: "https://openlibrary.org/api/books")!
        components.queryItems = [
            URLQueryItem(name: "bibkeys", value: "ISBN:\(isbn)"),
            URLQueryItem(name: "format", value: "json"),
            URLQueryItem(name: "jscmd", value: "data"),
        ]
        let response: [String: OLEdition] = try await get(components.url!)
        guard let edition = response.values.first, let title = edition.title else { return nil }

        var m = BookMetadata()
        m.isbn13 = edition.identifiers?.isbn13?.first ?? isbn
        m.isbn10 = edition.identifiers?.isbn10?.first ?? ""
        m.title = title
        m.subtitle = edition.subtitle ?? ""
        m.authors = edition.authors?.map(\.name) ?? []
        m.publisher = edition.publishers?.first?.name ?? ""
        m.publishedDate = edition.publishDate ?? ""
        m.pageCount = edition.numberOfPages
        m.coverURL = edition.cover?.large ?? edition.cover?.medium
        m.subjects = cleanSubjects((edition.subjects ?? []).map(\.name))
        m.source = "Open Library"
        return m
    }

    private func openLibrarySearch(title: String, author: String) async throws -> [BookMetadata] {
        var components = URLComponents(string: "https://openlibrary.org/search.json")!
        var items = [
            URLQueryItem(name: "limit", value: "20"),
            URLQueryItem(name: "fields", value: "title,subtitle,author_name,first_publish_year,isbn,publisher,cover_i,number_of_pages_median,subject"),
        ]
        if !title.isEmpty { items.append(URLQueryItem(name: "title", value: title)) }
        if !author.isEmpty { items.append(URLQueryItem(name: "author", value: author)) }
        components.queryItems = items

        let response: OLSearchResponse = try await get(components.url!)
        return response.docs.map { doc in
            var m = BookMetadata()
            if let isbn = doc.isbn?.lazy.compactMap({ ISBN.normalize($0) }).first {
                m.isbn13 = isbn
                m.isbn10 = ISBN.isbn10(fromISBN13: isbn) ?? ""
            }
            m.title = doc.title ?? ""
            m.subtitle = doc.subtitle ?? ""
            m.authors = doc.authorName ?? []
            m.publisher = doc.publisher?.first ?? ""
            m.publishedDate = doc.firstPublishYear.map(String.init) ?? ""
            m.pageCount = doc.numberOfPagesMedian
            m.coverURL = doc.coverI.flatMap { URL(string: "https://covers.openlibrary.org/b/id/\($0)-L.jpg") }
            m.subjects = cleanSubjects(doc.subject ?? [])
            m.source = "Open Library"
            return m
        }
    }

    // MARK: - Google Books

    private func googleBooksVolume(_ isbn: String) async throws -> BookMetadata? {
        let response = try await googleBooks(query: "isbn:\(isbn)", maxResults: 5)
        let isbn10 = ISBN.isbn10(fromISBN13: isbn)
        let items = response.items ?? []
        // Prefer a volume whose identifiers actually include this ISBN.
        let match = items.first { item in
            item.volumeInfo.industryIdentifiers?.contains { $0.identifier == isbn || $0.identifier == isbn10 } ?? false
        } ?? items.first
        return match.map { metadata(from: $0.volumeInfo) }
    }

    private func googleBooksSearch(title: String, author: String) async throws -> [BookMetadata] {
        var terms: [String] = []
        if !title.isEmpty { terms.append("intitle:\(title)") }
        if !author.isEmpty { terms.append("inauthor:\(author)") }
        let response = try await googleBooks(query: terms.joined(separator: " "), maxResults: 20)
        return (response.items ?? []).map { metadata(from: $0.volumeInfo) }
    }

    private func googleBooks(query: String, maxResults: Int) async throws -> GBResponse {
        var components = URLComponents(string: "https://www.googleapis.com/books/v1/volumes")!
        components.queryItems = [
            URLQueryItem(name: "q", value: query),
            URLQueryItem(name: "maxResults", value: String(maxResults)),
            URLQueryItem(name: "printType", value: "books"),
        ]
        if !Self.googleBooksAPIKey.isEmpty {
            components.queryItems?.append(URLQueryItem(name: "key", value: Self.googleBooksAPIKey))
        }
        return try await get(components.url!)
    }

    private func metadata(from info: GBResponse.VolumeInfo) -> BookMetadata {
        var m = BookMetadata()
        for identifier in info.industryIdentifiers ?? [] {
            switch identifier.type {
            case "ISBN_13": m.isbn13 = identifier.identifier
            case "ISBN_10": m.isbn10 = identifier.identifier
            default: break
            }
        }
        if m.isbn13.isEmpty, let converted = ISBN.normalize(m.isbn10) { m.isbn13 = converted }
        m.title = info.title ?? ""
        m.subtitle = info.subtitle ?? ""
        m.authors = info.authors ?? []
        m.publisher = info.publisher ?? ""
        m.publishedDate = info.publishedDate ?? ""
        m.pageCount = info.pageCount
        // Google returns http:// image links, which App Transport Security blocks.
        if let link = info.imageLinks?.thumbnail ?? info.imageLinks?.smallThumbnail {
            m.coverURL = URL(string: link.replacingOccurrences(of: "http://", with: "https://"))
        }
        m.subjects = cleanSubjects(info.categories ?? [])
        m.summary = info.description ?? ""
        m.source = "Google Books"
        return m
    }

    // MARK: - Networking

    private func get<T: Decodable>(_ url: URL) async throws -> T {
        let (data, response) = try await session.data(from: url)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            throw URLError(.badServerResponse)
        }
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: data)
    }

    private func capture<T>(_ operation: () async throws -> T) async -> Result<T, Error> {
        do {
            return .success(try await operation())
        } catch {
            return .failure(error)
        }
    }
}

// MARK: - Response types

private struct OLEdition: Decodable {
    struct Named: Decodable { let name: String }
    struct Cover: Decodable { let medium: URL?; let large: URL? }
    struct Identifiers: Decodable { let isbn10: [String]?; let isbn13: [String]? }

    let title: String?
    let subtitle: String?
    let authors: [Named]?
    let publishers: [Named]?
    let publishDate: String?
    let numberOfPages: Int?
    let subjects: [Named]?
    let cover: Cover?
    let identifiers: Identifiers?
}

private struct OLSearchResponse: Decodable {
    struct Doc: Decodable {
        let title: String?
        let subtitle: String?
        let authorName: [String]?
        let firstPublishYear: Int?
        let isbn: [String]?
        let publisher: [String]?
        let coverI: Int?
        let numberOfPagesMedian: Int?
        let subject: [String]?
    }

    let docs: [Doc]
}

private struct GBResponse: Decodable {
    struct Item: Decodable { let volumeInfo: VolumeInfo }

    struct VolumeInfo: Decodable {
        struct Identifier: Decodable { let type: String; let identifier: String }
        struct ImageLinks: Decodable { let smallThumbnail: String?; let thumbnail: String? }

        let title: String?
        let subtitle: String?
        let authors: [String]?
        let publisher: String?
        let publishedDate: String?
        let pageCount: Int?
        let industryIdentifiers: [Identifier]?
        let imageLinks: ImageLinks?
        let categories: [String]?
        let description: String?
    }

    let items: [Item]?
}
