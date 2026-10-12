import SwiftUI

struct ExportView: View {
    @Environment(\.dismiss) private var dismiss
    let books: [BookMetadata]

    @State private var format: ExportFormat = .csv
    @State private var fileURL: URL?
    @State private var errorMessage: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    ShareLink(
                        item: CatalogExporter.render(books, as: .text),
                        subject: Text("My Book Catalog"),
                        preview: SharePreview("Book Catalog (\(books.count) books)")
                    ) {
                        Label("Share as Note or Message", systemImage: "note.text")
                    }
                } footer: {
                    Text("Sends the catalog as text. Choose Notes in the share sheet to save it as a note, or Messages / Mail to send it.")
                }

                Section {
                    Picker("Format", selection: $format) {
                        ForEach(ExportFormat.allCases) { Text($0.title).tag($0) }
                    }
                    if let fileURL {
                        ShareLink(item: fileURL) {
                            Label("Share \(fileURL.lastPathComponent)", systemImage: "doc.badge.arrow.up")
                        }
                    } else if let errorMessage {
                        Text(errorMessage).foregroundStyle(.red)
                    }
                } header: {
                    Text("Export as File")
                } footer: {
                    Text(format.footer + " Save to Files, AirDrop, or attach to an email.")
                }

                Section("Preview") {
                    Text(preview)
                        .font(.caption.monospaced())
                        .textSelection(.enabled)
                }
            }
            .navigationTitle("Export Catalog")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
            .task(id: format) {
                do {
                    fileURL = try CatalogExporter.writeFile(books, as: format)
                    errorMessage = nil
                } catch {
                    fileURL = nil
                    errorMessage = "Couldn't create the file: \(error.localizedDescription)"
                }
            }
        }
    }

    /// First few books in the chosen format so the user can see what they're sending.
    private var preview: String {
        let lines = CatalogExporter.render(Array(books.prefix(3)), as: format).split(separator: "\n", omittingEmptySubsequences: false)
        let shown = lines.prefix(30).joined(separator: "\n")
        return books.count > 3 || lines.count > 30 ? shown + "\n…" : shown
    }
}
