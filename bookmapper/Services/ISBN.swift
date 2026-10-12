import Foundation

/// Validation and conversion for ISBN-10, ISBN-13 and the EAN-13 ("Bookland") barcodes printed on books.
enum ISBN {
    /// Keeps only digits and X (the ISBN-10 check character), so "978-0-14-032872-1" becomes "9780140328721".
    static func clean(_ raw: String) -> String {
        String(raw.uppercased().filter { $0.isASCII && ($0.isNumber || $0 == "X") })
    }

    /// Returns the canonical ISBN-13 for any valid ISBN-10 or ISBN-13, or nil when the code isn't an ISBN
    /// (for example a UPC-A price barcode, which iOS reports as an EAN-13 starting with 0).
    static func normalize(_ raw: String) -> String? {
        let code = clean(raw)
        if isValidISBN13(code) { return code }
        if isValidISBN10(code) { return isbn13(fromISBN10: code) }
        return nil
    }

    static func isValidISBN13(_ code: String) -> Bool {
        let digits = code.compactMap(\.wholeNumberValue)
        guard code.count == 13, digits.count == 13, code.hasPrefix("978") || code.hasPrefix("979") else { return false }
        return weightedSum13(digits).isMultiple(of: 10)
    }

    static func isValidISBN10(_ code: String) -> Bool {
        guard code.count == 10 else { return false }
        var sum = 0
        for (index, character) in code.enumerated() {
            let value: Int
            if let digit = character.wholeNumberValue {
                value = digit
            } else if character == "X" && index == 9 {
                value = 10
            } else {
                return false
            }
            sum += value * (10 - index)
        }
        return sum.isMultiple(of: 11)
    }

    static func isbn13(fromISBN10 code: String) -> String {
        let core = "978" + code.prefix(9)
        let check = (10 - weightedSum13(core.compactMap(\.wholeNumberValue)) % 10) % 10
        return core + String(check)
    }

    /// Only 978-prefixed ISBN-13s have an ISBN-10 equivalent.
    static func isbn10(fromISBN13 code: String) -> String? {
        guard code.count == 13, code.hasPrefix("978") else { return nil }
        let core = String(code.dropFirst(3).prefix(9))
        let sum = core.compactMap(\.wholeNumberValue).enumerated().reduce(0) { $0 + $1.element * (10 - $1.offset) }
        let check = (11 - sum % 11) % 11
        return core + (check == 10 ? "X" : String(check))
    }

    private static func weightedSum13(_ digits: [Int]) -> Int {
        digits.enumerated().reduce(0) { $0 + $1.element * ($1.offset.isMultiple(of: 2) ? 1 : 3) }
    }
}
