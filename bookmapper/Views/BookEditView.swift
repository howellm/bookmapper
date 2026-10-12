import SwiftUI

/// Form for reviewing or editing a book before it's saved. The caller decides what happens on save.
struct BookEditView: View {
    @Environment(\.dismiss) private var dismiss

    @State private var draft: BookMetadata
    @State private var authorsText: String
    @State private var subjectsText: String
    @State private var isbnText: String
    @State private var pagesText: String

    let navigationTitle: String
    let onSave: (BookMetadata) -> Void

    init(draft: BookMetadata, navigationTitle: String = "Edit Book", onSave: @escaping (BookMetadata) -> Void) {
        _draft = State(initialValue: draft)
        _authorsText = State(initialValue: draft.authors.joined(separator: ", "))
        _subjectsText = State(initialValue: draft.subjects.joined(separator: ", "))
        _isbnText = State(initialValue: draft.isbn13.isEmpty ? draft.isbn10 : draft.isbn13)
        _pagesText = State(initialValue: draft.pageCount.map(String.init) ?? "")
        self.navigationTitle = navigationTitle
        self.onSave = onSave
    }

    private var isbnIsInvalid: Bool {
        !isbnText.trimmingCharacters(in: .whitespaces).isEmpty && ISBN.normalize(isbnText) == nil
    }

    var body: some View {
        Form {
            if draft.coverURL != nil {
                Section {
                    CoverImage(url: draft.coverURL, width: 110)
                        .frame(maxWidth: .infinity)
                }
                .listRowBackground(Color.clear)
            }

            Section("Book") {
                TextField("Title", text: $draft.title, axis: .vertical)
                TextField("Subtitle", text: $draft.subtitle, axis: .vertical)
                TextField("Authors (comma separated)", text: $authorsText)
                    .textInputAutocapitalization(.words)
            }

            Section {
                TextField("ISBN", text: $isbnText)
                    .keyboardType(.numbersAndPunctuation)
                    .autocorrectionDisabled()
                TextField("Publisher", text: $draft.publisher)
                TextField("Published", text: $draft.publishedDate)
                TextField("Pages", text: $pagesText)
                    .keyboardType(.numberPad)
            } header: {
                Text("Details")
            } footer: {
                if isbnIsInvalid {
                    Text("This doesn’t look like a valid ISBN. It will be saved as typed.")
                        .foregroundStyle(.orange)
                }
            }

            Section("Subjects") {
                TextField("Subjects (comma separated)", text: $subjectsText, axis: .vertical)
            }

            Section("Notes") {
                TextField("Condition, location, who borrowed it…", text: $draft.notes, axis: .vertical)
                    .lineLimit(3...8)
            }

            if !draft.source.isEmpty {
                Section {
                    LabeledContent("Source", value: draft.source)
                }
            }
        }
        .navigationTitle(navigationTitle)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                Button("Save", action: save)
                    .disabled(draft.title.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
    }

    private func save() {
        var book = draft
        book.title = book.title.trimmingCharacters(in: .whitespacesAndNewlines)
        book.authors = splitList(authorsText)
        book.subjects = splitList(subjectsText)
        book.pageCount = Int(pagesText.trimmingCharacters(in: .whitespaces))

        if let isbn13 = ISBN.normalize(isbnText) {
            book.isbn13 = isbn13
            book.isbn10 = ISBN.isbn10(fromISBN13: isbn13) ?? ""
        } else {
            book.isbn13 = isbnText.trimmingCharacters(in: .whitespaces)
            book.isbn10 = ""
        }
        if book.source.isEmpty { book.source = "Manual" }
        onSave(book)
    }

    private func splitList(_ text: String) -> [String] {
        text.split(separator: ",")
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
    }
}
