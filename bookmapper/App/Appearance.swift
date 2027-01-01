import SwiftUI

/// The app's light/dark choice. "System" follows the iPhone's setting; the web app offers the same three.
enum Appearance: String, CaseIterable, Identifiable {
    case system, light, dark

    static let storageKey = "BookMapper.appearance"

    var id: Self { self }

    var title: LocalizedStringKey {
        switch self {
        case .system: "System"
        case .light: "Light"
        case .dark: "Dark"
        }
    }

    var colorScheme: ColorScheme? {
        switch self {
        case .system: nil
        case .light: .light
        case .dark: .dark
        }
    }
}
