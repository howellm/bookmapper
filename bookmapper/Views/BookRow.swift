import SwiftUI

struct BookRow: View {
    let metadata: BookMetadata

    var body: some View {
        HStack(spacing: 12) {
            CoverImage(url: metadata.coverURL, width: 44)
            VStack(alignment: .leading, spacing: 2) {
                Text(metadata.title)
                    .font(.headline)
                    .lineLimit(2)
                if !metadata.authors.isEmpty {
                    Text(metadata.authorsDisplay)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Text([metadata.publishedYear, metadata.isbn13].filter { !$0.isEmpty }.joined(separator: " · "))
                    .font(.caption)
                    .foregroundStyle(.tertiary)
            }
        }
        .padding(.vertical, 2)
    }
}

struct CoverImage: View {
    let url: URL?
    var width: CGFloat = 60

    var body: some View {
        AsyncImage(url: url) { image in
            image.resizable().scaledToFill()
        } placeholder: {
            ZStack {
                Rectangle().fill(.quaternary)
                Image(systemName: "book.closed")
                    .foregroundStyle(.secondary)
            }
        }
        .frame(width: width, height: width * 1.5)
        .clipShape(RoundedRectangle(cornerRadius: 4))
        .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(.separator, lineWidth: 0.5))
    }
}
