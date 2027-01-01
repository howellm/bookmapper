import Foundation

enum APIError: LocalizedError, Equatable {
    /// No connection, or the server didn't answer.
    case offline
    /// The sign-in expired or the account no longer exists.
    case unauthorized
    /// The server refused the request, with messages ready to show.
    case rejected([String])
    /// Registration found an account with this email already, with the server's messages ready to show.
    case alreadyRegistered([String])

    var errorDescription: String? {
        switch self {
        case .offline:
            "Couldn't reach the BookMapper server. It may be waking up (the free hosting sleeps when idle), so try again in a moment."
        case .unauthorized:
            "Your session ended. Sign in again."
        case .rejected(let messages), .alreadyRegistered(let messages):
            messages.joined(separator: " ")
        }
    }
}

/// Talks to the BookMapper ASP.NET Core API. The server address comes from the BOOKMAPPER_API_URL build setting.
struct APIClient: Sendable {
    let baseURL: URL

    /// Nil when this build has no server configured, in which case the app works offline only.
    static let shared: APIClient? = {
        guard let string = Bundle.main.object(forInfoDictionaryKey: "BookMapperAPIURL") as? String,
              !string.isEmpty, let url = URL(string: string) else { return nil }
        return APIClient(baseURL: url)
    }()

    /// The web dashboard's address, for "open on the web" links.
    static let webURL: URL? = {
        guard let string = Bundle.main.object(forInfoDictionaryKey: "BookMapperWebURL") as? String, !string.isEmpty else { return nil }
        return URL(string: string)
    }()

    private static let session: URLSession = {
        let config = URLSessionConfiguration.default
        // A free-tier server can take a while to wake up.
        config.timeoutIntervalForRequest = 60
        config.waitsForConnectivity = false
        return URLSession(configuration: config)
    }()

    // MARK: - Endpoints

    struct Tokens: Decodable {
        let accessToken: String
        let refreshToken: String
        let expiresIn: Int
    }

    /// The server only accepts new accounts that send its invite code.
    func register(email: String, password: String, inviteCode: String) async throws {
        try await sendIgnoringBody("POST", "api/auth/register", body: Credentials(email: email, password: password),
                                   headers: ["X-Invite-Code": inviteCode])
    }

    func login(email: String, password: String) async throws -> Tokens {
        try await send("POST", "api/auth/login", body: Credentials(email: email, password: password))
    }

    func refresh(refreshToken: String) async throws -> Tokens {
        try await send("POST", "api/auth/refresh", body: ["refreshToken": refreshToken])
    }

    func sync(_ request: SyncRequest, token: String) async throws -> SyncResponse {
        try await send("POST", "api/sync", body: request, token: token)
    }

    func deleteAccount(token: String) async throws {
        try await sendIgnoringBody("DELETE", "api/account", token: token)
    }

    // MARK: - Plumbing

    private struct Credentials: Encodable {
        let email: String
        let password: String
    }

    private struct Problem: Decodable {
        let title: String?
        let detail: String?
        let errors: [String: [String]]?
    }

    private func send<T: Decodable>(_ method: String, _ path: String, body: (some Encodable)? = nil as Empty?, token: String? = nil) async throws -> T {
        let data = try await perform(method, path, body: body, token: token)
        return try Self.decoder.decode(T.self, from: data)
    }

    private func sendIgnoringBody(_ method: String, _ path: String, body: (some Encodable)? = nil as Empty?, token: String? = nil,
                                  headers: [String: String] = [:]) async throws {
        _ = try await perform(method, path, body: body, token: token, headers: headers)
    }

    private struct Empty: Encodable {}

    private func perform(_ method: String, _ path: String, body: (some Encodable)?, token: String?,
                         headers: [String: String] = [:]) async throws -> Data {
        var request = URLRequest(url: baseURL.appending(path: path))
        request.httpMethod = method
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        if let body {
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try Self.encoder.encode(body)
        }
        if let token {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        for (name, value) in headers {
            request.setValue(value, forHTTPHeaderField: name)
        }

        let data: Data
        let response: URLResponse
        do {
            (data, response) = try await Self.send(request)
        } catch {
            throw APIError.offline
        }
        guard let http = response as? HTTPURLResponse else { throw APIError.offline }

        switch http.statusCode {
        case 200..<300:
            return data
        case 401:
            throw APIError.unauthorized
        default:
            let problem = try? Self.decoder.decode(Problem.self, from: data)
            // Identity reports a taken email twice, once as a username and once as an email.
            let messages = problem?.errors?.filter { $0.key != "DuplicateUserName" }.values.flatMap { $0 } ?? []
            if http.statusCode == 429 {
                throw APIError.rejected(messages.isEmpty ? ["Too many attempts. Wait a minute and try again."] : messages)
            }
            if let codes = problem?.errors?.keys, codes.contains("DuplicateUserName") || codes.contains("DuplicateEmail") {
                throw APIError.alreadyRegistered(messages)
            }
            throw APIError.rejected(messages.isEmpty ? [problem?.title ?? "The server couldn't do that (error \(http.statusCode))."] : messages)
        }
    }

    /// The host advertises HTTP/3 (Alt-Svc), and once a session has seen that it uses QUIC for every request.
    /// Some networks, and the iOS Simulator, drop QUIC connections right after the handshake
    /// (URLError.networkConnectionLost), and a retry on the same session takes QUIC again and fails the same way.
    /// So the retry goes through a brand-new ephemeral session: it has no Alt-Svc memory, so it connects over
    /// TCP (HTTP/2). Every request is safe to repeat: sync merges by newest edit, the rest don't change anything
    /// twice, and AccountStore.register signs in if a retried registration finds the account already exists.
    private static func send(_ request: URLRequest) async throws -> (Data, URLResponse) {
        do {
            return try await session.data(for: request)
        } catch let error as URLError where error.code == .networkConnectionLost {
            let config = URLSessionConfiguration.ephemeral
            config.timeoutIntervalForRequest = 60
            let fallback = URLSession(configuration: config)
            defer { fallback.finishTasksAndInvalidate() }
            return try await fallback.data(for: request)
        }
    }

    // MARK: - JSON

    /// .NET writes dates like "2027-01-01T19:15:07.914845+00:00": fractional seconds are optional and may have
    /// up to seven digits. ISO8601DateFormatter needs separate settings for with and without fractions.
    static let decoder: JSONDecoder = {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .custom { decoder in
            let string = try decoder.singleValueContainer().decode(String.self)
            if let date = fractionalFormatter.date(from: string) ?? plainFormatter.date(from: string) {
                return date
            }
            throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "Unreadable date \(string)"))
        }
        return decoder
    }()

    static let encoder: JSONEncoder = {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .custom { date, encoder in
            var container = encoder.singleValueContainer()
            try container.encode(fractionalFormatter.string(from: date))
        }
        return encoder
    }()

    nonisolated(unsafe) private static let fractionalFormatter: ISO8601DateFormatter = {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter
    }()

    nonisolated(unsafe) private static let plainFormatter = ISO8601DateFormatter()
}

// MARK: - Wire types (match BookMapper.Shared/Contracts.cs)

struct BookDTO: Codable {
    var id: UUID
    var isbn13 = ""
    var isbn10 = ""
    var title = ""
    var subtitle = ""
    var authors: [String] = []
    var publisher = ""
    var publishedDate = ""
    var pageCount: Int?
    var coverUrl: String?
    var subjects: [String] = []
    var summary = ""
    var notes = ""
    var source = ""
    var dateAdded: Date
    var updatedAt: Date
    var isDeleted = false
}

struct SyncRequest: Encodable {
    var since: Int64
    var changes: [BookDTO]
}

struct SyncResponse: Decodable {
    var cursor: Int64
    var changes: [BookDTO]
}
