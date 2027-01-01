import SwiftUI
import SwiftData
import AVFoundation

/// Full-screen scanning flow: scan → look up → add, then straight on to the next book.
struct ScanView: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(\.modelContext) private var modelContext
    @Environment(SyncService.self) private var sync

    @State private var phase: Phase = .scanning
    @State private var cameraAuthorized: Bool?
    @State private var addedCount = 0
    @State private var lastAddedTitle: String?
    @State private var showingISBNEntry = false
    @State private var typedISBN = ""
    @State private var searchRequest: SearchRequest?
    @State private var scanCount = 0

    enum Phase: Equatable {
        case scanning
        case lookingUp(isbn: String)
        case found(BookMetadata, alreadyInCatalog: Bool)
        case notFound(isbn: String)
        case notISBN(code: String)
        case failed(isbn: String, message: String)
    }

    struct SearchRequest: Identifiable {
        let id = UUID()
        let isbn: String?
    }

    var body: some View {
        NavigationStack {
            ZStack(alignment: .bottom) {
                camera
                resultCard
                    .padding()
                    .animation(.snappy, value: phase)
            }
            .navigationTitle(addedCount == 0 ? "Scan a Book" : "\(addedCount) Added")
            .navigationBarTitleDisplayMode(.inline)
            .toolbarBackground(.visible, for: .navigationBar)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
                ToolbarItem(placement: .topBarLeading) {
                    Button {
                        showingISBNEntry = true
                    } label: {
                        Label("Type ISBN", systemImage: "keyboard")
                    }
                }
            }
            .alert("Enter ISBN", isPresented: $showingISBNEntry) {
                TextField("ISBN-10 or ISBN-13", text: $typedISBN)
                    .keyboardType(.numbersAndPunctuation)
                Button("Look Up") {
                    handle(typedISBN)
                    typedISBN = ""
                }
                Button("Cancel", role: .cancel) { typedISBN = "" }
            }
            .sheet(item: $searchRequest) { request in
                BookSearchView(scannedISBN: request.isbn) { add($0) }
            }
            .sensoryFeedback(.success, trigger: scanCount)
            .task {
                cameraAuthorized = await AVCaptureDevice.requestAccess(for: .video)
            }
            .task(id: lastAddedTitle) {
                guard lastAddedTitle != nil else { return }
                try? await Task.sleep(for: .seconds(3))
                lastAddedTitle = nil
            }
        }
    }

    // MARK: - Camera

    @ViewBuilder
    private var camera: some View {
        switch cameraAuthorized {
        case nil:
            ProgressView()
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        case true? where BarcodeScannerView.isAvailable:
            BarcodeScannerView(isActive: phase == .scanning) { handle($0) }
                .ignoresSafeArea(edges: .bottom)
                .overlay(alignment: .top) {
                    if phase == .scanning {
                        Text("Point at the barcode on the back cover")
                            .font(.subheadline.weight(.medium))
                            .padding(.horizontal, 14)
                            .padding(.vertical, 8)
                            .background(.ultraThinMaterial, in: Capsule())
                            .padding(.top, 12)
                    }
                }
        default:
            ContentUnavailableView {
                Label("Camera Scanning Unavailable", systemImage: "barcode.viewfinder")
            } description: {
                Text(cameraAuthorized == false
                     ? "Allow camera access for BookMapper in Settings to scan barcodes. You can still type an ISBN."
                     : "This device can't scan barcodes (for example, the Simulator). You can still type an ISBN.")
            } actions: {
                Button("Type ISBN") { showingISBNEntry = true }
                    .buttonStyle(.borderedProminent)
                if cameraAuthorized == false, let settings = URL(string: UIApplication.openSettingsURLString) {
                    Link("Open Settings", destination: settings)
                }
            }
        }
    }

    // MARK: - Result card

    @ViewBuilder
    private var resultCard: some View {
        switch phase {
        case .scanning:
            if let lastAddedTitle {
                Label("Added “\(lastAddedTitle)”", systemImage: "checkmark.circle.fill")
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 10)
                    .background(.regularMaterial, in: Capsule())
                    .transition(.move(edge: .bottom).combined(with: .opacity))
            }

        case .lookingUp(let isbn):
            card {
                HStack(spacing: 12) {
                    ProgressView()
                    Text("Looking up \(isbn)…")
                }
            }

        case .found(let book, let alreadyInCatalog):
            card {
                HStack(alignment: .top, spacing: 12) {
                    CoverImage(url: book.coverURL, width: 60)
                    VStack(alignment: .leading, spacing: 4) {
                        Text(book.fullTitle).font(.headline).lineLimit(3)
                        if !book.authors.isEmpty {
                            Text(book.authorsDisplay).font(.subheadline).foregroundStyle(.secondary)
                        }
                        Text([book.publishedYear, book.isbn13].filter { !$0.isEmpty }.joined(separator: " · "))
                            .font(.caption).foregroundStyle(.tertiary)
                    }
                }
                if alreadyInCatalog {
                    Label("Already in your catalog", systemImage: "checkmark.seal.fill")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                    wideButton("Scan Next", prominent: true) { resume() }
                } else {
                    HStack {
                        wideButton("Skip") { resume() }
                        wideButton("Add to Catalog", prominent: true) { add(book) }
                    }
                }
            }

        case .notFound(let isbn):
            card {
                Label("No match for \(isbn)", systemImage: "questionmark.circle")
                    .font(.headline)
                Text("It may be very new, self-published, or missing from the free databases. Search by title or author to fill it in — the scanned ISBN will be kept.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                HStack {
                    wideButton("Scan Again") { resume() }
                    wideButton("Search Title/Author", prominent: true) { searchRequest = SearchRequest(isbn: isbn) }
                }
            }

        case .notISBN(let code):
            card {
                Label("That’s not an ISBN barcode", systemImage: "barcode")
                    .font(.headline)
                Text("Scanned \(code). Mass-market paperbacks often show a UPC price code on the back — look for the ISBN barcode inside the front cover or on the copyright page, or search by title.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                HStack {
                    wideButton("Scan Again") { resume() }
                    wideButton("Search Title/Author", prominent: true) { searchRequest = SearchRequest(isbn: nil) }
                }
            }

        case .failed(let isbn, let message):
            card {
                Label("Lookup Failed", systemImage: "wifi.exclamationmark")
                    .font(.headline)
                Text(message)
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                HStack {
                    wideButton("Scan Again") { resume() }
                    wideButton("Retry", prominent: true) { handle(isbn) }
                }
            }
        }
    }

    private func card<Content: View>(@ViewBuilder _ content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 12, content: content)
            .frame(maxWidth: 500, alignment: .leading)
            .padding()
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 20))
            .shadow(radius: 8, y: 2)
            .transition(.move(edge: .bottom).combined(with: .opacity))
    }

    @ViewBuilder
    private func wideButton(_ title: String, prominent: Bool = false, action: @escaping () -> Void) -> some View {
        let button = Button(action: action) {
            Text(title).frame(maxWidth: .infinity)
        }
        .controlSize(.large)
        if prominent {
            button.buttonStyle(.borderedProminent)
        } else {
            button.buttonStyle(.bordered)
        }
    }

    // MARK: - Actions

    private func handle(_ code: String) {
        scanCount += 1
        guard let isbn = ISBN.normalize(code) else {
            phase = .notISBN(code: code)
            return
        }
        if let existing = modelContext.book(withISBN: isbn) {
            phase = .found(existing.metadata, alreadyInCatalog: true)
            return
        }
        phase = .lookingUp(isbn: isbn)
        Task {
            let result: Phase
            do {
                if let book = try await BookLookupService.shared.lookup(isbn13: isbn) {
                    result = .found(book, alreadyInCatalog: false)
                } else {
                    result = .notFound(isbn: isbn)
                }
            } catch {
                result = .failed(isbn: isbn, message: error.localizedDescription)
            }
            // Ignore a stale result if the user moved on while it was loading.
            if phase == .lookingUp(isbn: isbn) {
                phase = result
            }
        }
    }

    private func add(_ book: BookMetadata) {
        modelContext.insert(Book(book))
        sync.scheduleSync()
        addedCount += 1
        lastAddedTitle = book.title
        resume()
    }

    private func resume() {
        phase = .scanning
    }
}
