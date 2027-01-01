import SwiftUI

struct BookDetailView: View {
    @Environment(SyncService.self) private var sync
    let book: Book
    @State private var isEditing = false

    var body: some View {
        List {
            Section {
                HStack(alignment: .top, spacing: 16) {
                    CoverImage(url: book.coverURL, width: 100)
                    VStack(alignment: .leading, spacing: 6) {
                        Text(book.title)
                            .font(.title3.bold())
                        if !book.subtitle.isEmpty {
                            Text(book.subtitle)
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                        }
                        if !book.authors.isEmpty {
                            Text(book.authors.joined(separator: ", "))
                                .font(.headline)
                                .foregroundStyle(.tint)
                        }
                    }
                }
                .padding(.vertical, 4)
            }

            Section("Details") {
                row("ISBN-13", book.isbn13)
                row("ISBN-10", book.isbn10)
                row("Publisher", book.publisher)
                row("Published", book.publishedDate)
                row("Pages", book.pageCount.map(String.init) ?? "")
                row("Source", book.source)
                LabeledContent("Added", value: book.dateAdded.formatted(date: .abbreviated, time: .omitted))
            }

            if !book.notes.isEmpty {
                Section("Notes") {
                    Text(book.notes)
                }
            }

            if !book.subjects.isEmpty {
                Section("Subjects") {
                    Text(book.subjects.joined(separator: ", "))
                        .font(.subheadline)
                }
            }

            if !book.summary.isEmpty {
                Section("Description") {
                    Text(book.summary)
                        .font(.subheadline)
                }
            }
        }
        .navigationTitle(book.title)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                ShareLink(item: CatalogExporter.render([book.metadata], as: .text))
                Button("Edit") { isEditing = true }
            }
        }
        .sheet(isPresented: $isEditing) {
            NavigationStack {
                BookEditView(draft: book.metadata) { updated in
                    book.edit(updated)
                    sync.scheduleSync()
                    isEditing = false
                }
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) {
                        Button("Cancel") { isEditing = false }
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func row(_ label: String, _ value: String) -> some View {
        if !value.isEmpty {
            LabeledContent(label, value: value)
                .textSelection(.enabled)
        }
    }
}
