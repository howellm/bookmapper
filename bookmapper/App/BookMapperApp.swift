import SwiftUI
import SwiftData

@main
struct BookMapperApp: App {
    @Environment(\.scenePhase) private var scenePhase
    @AppStorage(Appearance.storageKey) private var appearance: Appearance = .system

    private let container: ModelContainer
    @State private var account: AccountStore
    @State private var sync: SyncService

    init() {
        do {
            container = try ModelContainer(for: Book.self, PendingDeletion.self)
        } catch {
            fatalError("Couldn't open the catalog database: \(error)")
        }
        let account = AccountStore(api: .shared)
        _account = State(initialValue: account)
        _sync = State(initialValue: SyncService(container: container, account: account, api: .shared))
    }

    var body: some Scene {
        WindowGroup {
            CatalogView()
                .environment(account)
                .environment(sync)
                .preferredColorScheme(appearance.colorScheme)
        }
        .modelContainer(container)
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { Task { await sync.syncNow() } }
        }
    }
}
