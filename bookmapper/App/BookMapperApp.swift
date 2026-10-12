import SwiftUI
import SwiftData

@main
struct BookMapperApp: App {
    var body: some Scene {
        WindowGroup {
            CatalogView()
        }
        .modelContainer(for: Book.self)
    }
}
