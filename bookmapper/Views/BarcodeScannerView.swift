import SwiftUI
import VisionKit

/// Live camera barcode scanner built on VisionKit's DataScannerViewController.
/// Reports each new barcode once; tap a highlighted barcode to report it again.
struct BarcodeScannerView: UIViewControllerRepresentable {
    /// When false, detections are ignored (e.g. while a result card is showing).
    var isActive: Bool
    var onScan: (String) -> Void

    static var isAvailable: Bool {
        DataScannerViewController.isSupported && DataScannerViewController.isAvailable
    }

    func makeUIViewController(context: Context) -> DataScannerViewController {
        let scanner = DataScannerViewController(
            // Book ISBN barcodes are EAN-13; UPC-A is reported as EAN-13 with a leading 0.
            recognizedDataTypes: [.barcode(symbologies: [.ean13, .ean8, .upce])],
            qualityLevel: .balanced,
            recognizesMultipleItems: false,
            isHighFrameRateTrackingEnabled: false,
            isPinchToZoomEnabled: true,
            isGuidanceEnabled: true,
            isHighlightingEnabled: true
        )
        scanner.delegate = context.coordinator
        return scanner
    }

    func updateUIViewController(_ scanner: DataScannerViewController, context: Context) {
        context.coordinator.parent = self
        if !scanner.isScanning {
            try? scanner.startScanning()
        }
    }

    static func dismantleUIViewController(_ scanner: DataScannerViewController, coordinator: Coordinator) {
        scanner.stopScanning()
    }

    func makeCoordinator() -> Coordinator {
        Coordinator(parent: self)
    }

    @MainActor
    final class Coordinator: NSObject, DataScannerViewControllerDelegate {
        var parent: BarcodeScannerView
        /// The most recently reported code, so a barcode held in view isn't reported over and over.
        private var lastPayload: String?

        init(parent: BarcodeScannerView) {
            self.parent = parent
        }

        func dataScanner(_ dataScanner: DataScannerViewController, didAdd addedItems: [RecognizedItem], allItems: [RecognizedItem]) {
            reportNewBarcode(in: allItems)
        }

        func dataScanner(_ dataScanner: DataScannerViewController, didUpdate updatedItems: [RecognizedItem], allItems: [RecognizedItem]) {
            reportNewBarcode(in: allItems)
        }

        func dataScanner(_ dataScanner: DataScannerViewController, didRemove removedItems: [RecognizedItem], allItems: [RecognizedItem]) {
            guard parent.isActive else { return }
            if removedItems.contains(where: { payload(of: $0) == lastPayload }) {
                lastPayload = nil
            }
        }

        func dataScanner(_ dataScanner: DataScannerViewController, didTapOn item: RecognizedItem) {
            guard parent.isActive, let code = payload(of: item) else { return }
            lastPayload = code
            parent.onScan(code)
        }

        private func reportNewBarcode(in items: [RecognizedItem]) {
            guard parent.isActive,
                  let code = items.lazy.compactMap({ self.payload(of: $0) }).first(where: { $0 != self.lastPayload })
            else { return }
            lastPayload = code
            parent.onScan(code)
        }

        private func payload(of item: RecognizedItem) -> String? {
            if case .barcode(let barcode) = item { return barcode.payloadStringValue }
            return nil
        }
    }
}
