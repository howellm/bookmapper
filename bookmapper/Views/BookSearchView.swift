import SwiftUI

/// Title/author search across Open Library and Google Books, used when a barcode lookup comes up empty
/// or when adding a book without scanning.
struct BookSearchView: View {
    @Environment(\.dismiss) private var dismiss

    /// When set, this ISBN replaces the search result's so the catalog matches the physical copy.
    var scannedISBN: String?
    let onSave: (BookMetadata) -> Void

    @State private var title = ""
    @State private var author = ""
    @State private var results: [BookMetadata] = []
    @State private var isSearching = false
    @State private var hasSearched = false
    @State private var errorMessage: String?

    private var canSearch: Bool {
        !title.trimmingCharacters(in: .whitespaces).isEmpty || !author.trimmingCharacters(in: .whitespaces).isEmpty
    }

    var body: some View {
        NavigationStack {
            List {
                if let scannedISBN {
                    Section {
                        Label("Searching for a match to ISBN \(scannedISBN). Pick the closest result — you can edit any detail before saving.", systemImage: "info.circle")
                            .font(.subheadline)
                    }
                }

                Section("Search") {
                    TextField("Title", text: $title)
                        .textInputAutocapitalization(.words)
                        .submitLabel(.search)
                        .onSubmit(search)
                    TextField("Author", text: $author)
                        .textInputAutocapitalization(.words)
                        .submitLabel(.search)
                        .onSubmit(search)
                    Button(action: search) {
                        HStack {
                            Text("Search")
                            if isSearching {
                                Spacer()
                                ProgressView()
                            }
                        }
                    }
                    .disabled(!canSearch || isSearching)
                }

                if let errorMessage {
                    Section {
                        Label(errorMessage, systemImage: "exclamationmark.triangle")
                            .foregroundStyle(.red)
                    }
                }

                if !results.isEmpty {
                    Section("Results") {
                        ForEach(results) { result in
                            NavigationLink {
                                BookEditView(draft: prepared(result), navigationTitle: "Add Book", onSave: save)
                            } label: {
                                BookRow(metadata: result)
                            }
                        }
                    }
                } else if hasSearched && !isSearching && errorMessage == nil {
                    Section {
                        Text("No books found. Try just a few words of the title, or only the author’s last name.")
                            .foregroundStyle(.secondary)
                    }
                }

                Section {
                    NavigationLink {
                        BookEditView(draft: manualDraft, navigationTitle: "Add Book", onSave: save)
                    } label: {
                        Label("Enter Details Manually", systemImage: "square.and.pencil")
                    }
                }
            }
            .navigationTitle("Find a Book")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
            }
        }
    }

    private var manualDraft: BookMetadata {
        var draft = BookMetadata()
        draft.title = title.trimmingCharacters(in: .whitespaces)
        let author = author.trimmingCharacters(in: .whitespaces)
        if !author.isEmpty { draft.authors = [author] }
        return prepared(draft)
    }

    private func prepared(_ result: BookMetadata) -> BookMetadata {
        var draft = result
        if let scannedISBN {
            draft.isbn13 = scannedISBN
            draft.isbn10 = ISBN.isbn10(fromISBN13: scannedISBN) ?? ""
        }
        return draft
    }

    private func save(_ metadata: BookMetadata) {
        onSave(metadata)
        dismiss()
    }

    private func search() {
        guard canSearch, !isSearching else { return }
        isSearching = true
        errorMessage = nil
        Task {
            do {
                results = try await BookLookupService.shared.search(title: title, author: author)
            } catch {
                results = []
                errorMessage = error.localizedDescription
            }
            hasSearched = true
            isSearching = false
        }
    }
}
