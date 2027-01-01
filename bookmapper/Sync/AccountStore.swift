import Foundation
import Observation
import Security

/// The signed-in account. Tokens live in the Keychain; access tokens last an hour and are renewed
/// with the refresh token (good for 30 days) shortly before they expire.
@MainActor
@Observable
final class AccountStore {
    private(set) var email: String?
    /// Shown on the account screen after the app signed someone out on its own (an expired session).
    var notice: String?

    var isSignedIn: Bool { email != nil }
    var isAvailable: Bool { api != nil }

    /// Called after sign-out, so the sync engine can forget this account's sync position.
    var onSignOut: (() -> Void)?

    private let api: APIClient?
    private var session: Session?
    private var refreshTask: Task<String, Error>?

    init(api: APIClient?) {
        self.api = api
        session = Keychain.load()
        email = session?.email
    }

    func signIn(email: String, password: String) async throws {
        guard let api else { return }
        let email = email.trimmingCharacters(in: .whitespacesAndNewlines)
        do {
            let tokens = try await api.login(email: email, password: password)
            store(Session(email: email, tokens: tokens))
            notice = nil
        } catch APIError.unauthorized {
            throw APIError.rejected(["That email and password don't match an account."])
        }
    }

    func register(email: String, password: String, inviteCode: String) async throws {
        guard let api else { return }
        let email = email.trimmingCharacters(in: .whitespacesAndNewlines)
        do {
            try await api.register(email: email, password: password,
                                   inviteCode: inviteCode.trimmingCharacters(in: .whitespacesAndNewlines))
        } catch APIError.alreadyRegistered(let messages) {
            // A dropped first attempt may have created the account before the retry arrived. If the password
            // works, the account is this person's either way, so sign them in instead of reporting a clash.
            do {
                try await signIn(email: email, password: password)
                return
            } catch {
                throw APIError.rejected(messages)
            }
        }
        try await signIn(email: email, password: password)
    }

    /// Books stay on this device; only the connection to the account is removed.
    func signOut(notice: String? = nil) {
        refreshTask?.cancel()
        refreshTask = nil
        session = nil
        email = nil
        self.notice = notice
        Keychain.delete()
        onSignOut?()
    }

    /// Deletes the account and everything stored on the server. Books on this device are kept.
    func deleteAccount() async throws {
        guard let api else { return }
        try await authorized { try await api.deleteAccount(token: $0) }
        signOut()
    }

    /// Runs a request that needs the account. If the server turns down a token this device thought was
    /// still good (the password changed elsewhere, or the server's keys were reset), renews it once and
    /// tries again; if that's refused too, signs out and says why.
    func authorized<T>(_ request: (String) async throws -> T) async throws -> T {
        do {
            return try await request(accessToken())
        } catch APIError.unauthorized where isSignedIn {
            do {
                return try await request(accessToken(forceRefresh: true))
            } catch APIError.unauthorized {
                if isSignedIn { signOut(notice: Self.signedOutNotice) }
                throw APIError.unauthorized
            }
        }
    }

    private static let signedOutNotice = "Your session ended, so you were signed out. Sign in again to keep syncing."

    /// A current access token, renewed first if it's about to expire. Signs out if renewal is refused.
    private func accessToken(forceRefresh: Bool = false) async throws -> String {
        guard let api, let session else { throw APIError.unauthorized }
        if !forceRefresh, session.expiresAt.timeIntervalSinceNow > 120 { return session.accessToken }

        // Several requests may need a fresh token at once; they share one refresh.
        if let refreshTask { return try await refreshTask.value }
        let task = Task { [refreshToken = session.refreshToken, email = session.email] in
            let tokens = try await api.refresh(refreshToken: refreshToken)
            self.store(Session(email: email, tokens: tokens))
            return tokens.accessToken
        }
        refreshTask = task
        defer { refreshTask = nil }
        do {
            return try await task.value
        } catch APIError.unauthorized {
            signOut(notice: Self.signedOutNotice)
            throw APIError.unauthorized
        }
    }

    private func store(_ session: Session) {
        self.session = session
        email = session.email
        Keychain.save(session)
    }
}

struct Session: Codable {
    var email: String
    var accessToken: String
    var refreshToken: String
    var expiresAt: Date

    init(email: String, tokens: APIClient.Tokens) {
        self.email = email
        accessToken = tokens.accessToken
        refreshToken = tokens.refreshToken
        expiresAt = Date.now.addingTimeInterval(TimeInterval(tokens.expiresIn))
    }
}

/// Stores the session as one Keychain item, readable after the first unlock so background work could use it.
private enum Keychain {
    private static let query: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: "com.freshindustries.bookmapper.session",
        kSecAttrAccount as String: "default",
    ]

    static func load() -> Session? {
        var lookup = query
        lookup[kSecReturnData as String] = true
        lookup[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: AnyObject?
        guard SecItemCopyMatching(lookup as CFDictionary, &result) == errSecSuccess, let data = result as? Data else { return nil }
        return try? JSONDecoder().decode(Session.self, from: data)
    }

    static func save(_ session: Session) {
        guard let data = try? JSONEncoder().encode(session) else { return }
        let attributes: [String: Any] = [
            kSecValueData as String: data,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlock,
        ]
        if SecItemUpdate(query as CFDictionary, attributes as CFDictionary) == errSecItemNotFound {
            SecItemAdd(query.merging(attributes) { $1 } as CFDictionary, nil)
        }
    }

    static func delete() {
        SecItemDelete(query as CFDictionary)
    }
}
