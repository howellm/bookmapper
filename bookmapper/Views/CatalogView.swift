import SwiftUI
import SwiftData

struct CatalogView: View {
    @Environment(\.modelContext) private var modelContext
    @Environment(AccountStore.self) private var account
    @Environment(SyncService.self) private var sync
    @Query(sort: \Book.dateAdded, order: .reverse) private var books: [Book]

    @State private var searchText = ""
    @State private var sort: CatalogSort = .dateAdded
    @AppStorage(Appearance.storageKey) private var appearance: Appearance = .system
    @State private var activeSheet: ActiveSheet?
    @State private var showingScanner = false
    @State private var showingImporter = false
    @State private var importMessage: String?

    enum CatalogSort: String, CaseIterable, Identifiable {
        case dateAdded = "Date Added", title = "Title", author = "Author"
        var id: Self { self }
    }

    enum ActiveSheet: Identifiable {
        case search, manual, export, account
        var id: Self { self }
    }

    private var visibleBooks: [Book] {
        let filtered = searchText.isEmpty ? books : books.filter { $0.matches(searchText) }
        switch sort {
        case .dateAdded:
            return filtered
        case .title:
            return filtered.sorted { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
        case .author:
            return filtered.sorted { $0.authorSortKey.localizedStandardCompare($1.authorSortKey) == .orderedAscending }
        }
    }

    var body: some View {
        NavigationStack {
            Group {
                if books.isEmpty {
                    emptyState
                } else {
                    bookList
                }
            }
            .navigationTitle("BookMapper")
            .toolbar { toolbar }
            .safeAreaInset(edge: .bottom) {
                if !books.isEmpty { scanButton }
            }
        }
        .fullScreenCover(isPresented: $showingScanner) {
            ScanView()
        }
        .sheet(item: $activeSheet) { sheet in
            switch sheet {
            case .search:
                BookSearchView { add($0) }
            case .manual:
                NavigationStack {
                    BookEditView(draft: BookMetadata(), navigationTitle: "Add Book") { metadata in
                        add(metadata)
                        activeSheet = nil
                    }
                    .toolbar {
                        ToolbarItem(placement: .cancellationAction) {
                            Button("Cancel") { activeSheet = nil }
                        }
                    }
                }
            case .export:
                ExportView(books: books.map(\.metadata))
            case .account:
                AccountView()
            }
        }
        .fileImporter(isPresented: $showingImporter, allowedContentTypes: [.json]) { result in
            importCatalog(result)
        }
        .alert("Import", isPresented: Binding(get: { importMessage != nil }, set: { if !$0 { importMessage = nil } })) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(importMessage ?? "")
        }
    }

    // MARK: - Subviews

    private var bookList: some View {
        List {
            Section {
                ForEach(visibleBooks) { book in
                    NavigationLink {
                        BookDetailView(book: book)
                    } label: {
                        BookRow(metadata: book.metadata)
                    }
                }
                .onDelete { offsets in
                    let shown = visibleBooks
                    for index in offsets { modelContext.deleteBook(shown[index]) }
                    sync.scheduleSync()
                }
            } footer: {
                VStack(alignment: .leading, spacing: 4) {
                    Text(books.count == 1 ? "1 book" : "\(books.count) books")
                    if account.isSignedIn {
                        SyncStatusRow().labelStyle(.titleAndIcon)
                    }
                }
            }
        }
        .refreshable {
            await sync.syncNow()
        }
        .searchable(text: $searchText, prompt: "Title, author, ISBN")
        .overlay {
            if visibleBooks.isEmpty && !searchText.isEmpty {
                ContentUnavailableView.search(text: searchText)
            }
        }
    }

    private var emptyState: some View {
        ContentUnavailableView {
            Label("No Books Yet", systemImage: "books.vertical")
        } description: {
            Text("Scan the barcode on the back of a book to add it to your catalog.")
        } actions: {
            Button {
                showingScanner = true
            } label: {
                Label("Scan a Book", systemImage: "barcode.viewfinder")
            }
            .buttonStyle(.borderedProminent)
            Button("Search by Title or Author") { activeSheet = .search }
            Button("Import Catalog") { showingImporter = true }
            if account.isAvailable && !account.isSignedIn {
                Button("Sign In to Sync") { activeSheet = .account }
            }
        }
    }

    private var scanButton: some View {
        Button {
            showingScanner = true
        } label: {
            Label("Scan Books", systemImage: "barcode.viewfinder")
                .font(.headline)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
        }
        .buttonStyle(.borderedProminent)
        .padding(.horizontal)
        .padding(.bottom, 8)
    }

    @ToolbarContentBuilder
    private var toolbar: some ToolbarContent {
        ToolbarItem(placement: .topBarLeading) {
            Button {
                activeSheet = .account
            } label: {
                Label("Account & Sync", systemImage: account.isSignedIn ? "person.crop.circle.fill" : "person.crop.circle")
            }
        }
        ToolbarItem(placement: .topBarLeading) {
            Menu {
                Button {
                    activeSheet = .export
                } label: {
                    Label("Export & Share…", systemImage: "square.and.arrow.up")
                }
                .disabled(books.isEmpty)
                Button {
                    showingImporter = true
                } label: {
                    Label("Import Catalog…", systemImage: "square.and.arrow.down")
                }
                Divider()
                Picker("Sort By", selection: $sort) {
                    ForEach(CatalogSort.allCases) { Text($0.rawValue).tag($0) }
                }
                Picker(selection: $appearance) {
                    ForEach(Appearance.allCases) { Text($0.title).tag($0) }
                } label: {
                    Label("Appearance", systemImage: "circle.lefthalf.filled")
                }
                .pickerStyle(.menu)
            } label: {
                Image(systemName: "ellipsis.circle")
            }
        }
        ToolbarItem(placement: .primaryAction) {
            Menu {
                Button {
                    showingScanner = true
                } label: {
                    Label("Scan Barcode", systemImage: "barcode.viewfinder")
                }
                Button {
                    activeSheet = .search
                } label: {
                    Label("Search Title / Author", systemImage: "magnifyingglass")
                }
                Button {
                    activeSheet = .manual
                } label: {
                    Label("Add Manually", systemImage: "square.and.pencil")
                }
            } label: {
                Image(systemName: "plus")
            }
        }
    }

    // MARK: - Actions

    private func add(_ metadata: BookMetadata) {
        modelContext.insert(Book(metadata))
        sync.scheduleSync()
    }

    private func isInCatalog(_ metadata: BookMetadata) -> Bool {
        if !metadata.isbn13.isEmpty {
            return modelContext.book(withISBN: metadata.isbn13) != nil
        }
        return books.contains { $0.isbn13.isEmpty && $0.metadata.id == metadata.id }
    }

    private func importCatalog(_ result: Result<URL, Error>) {
        do {
            let url = try result.get()
            let accessing = url.startAccessingSecurityScopedResource()
            defer { if accessing { url.stopAccessingSecurityScopedResource() } }

            let imported = try CatalogExporter.importJSON(from: Data(contentsOf: url))
            var added = 0
            for metadata in imported where !metadata.title.isEmpty && !isInCatalog(metadata) {
                add(metadata)
                added += 1
            }
            let skipped = imported.count - added
            importMessage = "Added \(added) book\(added == 1 ? "" : "s")."
                + (skipped > 0 ? " Skipped \(skipped) already in your catalog." : "")
        } catch {
            importMessage = "That file couldn't be imported. Choose a .json catalog exported from BookMapper."
        }
    }
}

#Preview {
    let container = try! ModelContainer(for: Book.self, PendingDeletion.self, configurations: ModelConfiguration(isStoredInMemoryOnly: true))
    let account = AccountStore(api: nil)
    CatalogView()
        .modelContainer(container)
        .environment(account)
        .environment(SyncService(container: container, account: account, api: nil))
}
