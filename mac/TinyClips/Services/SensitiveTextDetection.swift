import Darwin
import Foundation

enum SensitiveTextKind: String, Decodable, Sendable {
    case email = "Email address"
    case phone = "Phone number"
    case ipAddress = "IP address"
    case paymentCard = "Payment card"
    case token = "API key or token"
    case phrase = "Name or phrase"
}

struct SensitiveTextMatch: Equatable {
    let kind: SensitiveTextKind
    let range: NSRange
}

struct SensitiveTextSuggestion: Identifiable, Sendable {
    let id = UUID()
    let kind: SensitiveTextKind
    let text: String
    /// Normalized, top-left image coordinates, independent of display density and zoom.
    var rect: CGRect
    var isApproved = false
}

enum SensitiveTextDetection {
    struct Phrase {
        private let pattern: NSRegularExpression

        init(_ phrase: String) throws {
            let words = phrase.split(whereSeparator: \.isWhitespace)
            guard !words.isEmpty else { throw PhraseError.empty }
            let literal = words.map { NSRegularExpression.escapedPattern(for: String($0)) }
                .joined(separator: #"[\p{Zs}\t]+"#)
            // Capture the original range in a lookahead so overlapping occurrences are reviewable.
            let word = #"[\p{L}\p{M}\p{N}\p{Pc}]"#
            pattern = try NSRegularExpression(pattern: "(?<!\(word))(?=(\(literal))(?!\(word)))",
                                              options: .caseInsensitive)
        }

        func matches(in text: String) -> [SensitiveTextMatch] {
            pattern.matches(in: text, range: NSRange(text.startIndex..., in: text)).map {
                SensitiveTextMatch(kind: .phrase, range: $0.range(at: 1))
            }
        }

        private enum PhraseError: Error { case empty }
    }

    private struct Rule: Decodable {
        let kind: SensitiveTextKind
        let pattern: String
        let valueGroup: String?
    }

    private static let rules = Result<[(Rule, NSRegularExpression)], Error> {
        guard let url = Bundle.main.url(forResource: "sensitive-text-patterns", withExtension: "json") else {
            throw CocoaError(.fileNoSuchFile)
        }
        return try JSONDecoder().decode([Rule].self, from: Data(contentsOf: url)).map {
            ($0, try NSRegularExpression(pattern: $0.pattern))
        }
    }

    static func matches(in text: String) throws -> [SensitiveTextMatch] {
        var matches: [SensitiveTextMatch] = []
        var cardCandidates: [NSRange] = []
        let textRange = NSRange(text.startIndex..., in: text)
        for (rule, regex) in try rules.get() {
            for result in regex.matches(in: text, range: textRange) {
                let range = rule.valueGroup.map { result.range(withName: $0) } ?? result.range
                guard let bounds = Range(range, in: text) else { continue }
                let value = text[bounds]
                switch rule.kind {
                case .paymentCard:
                    cardCandidates.append(range)
                    guard passesLuhn(value) else { continue }
                case .ipAddress:
                    guard isIPAddress(value) else { continue }
                case .phone:
                    guard isPhone(value),
                          !cardCandidates.contains(where: { NSIntersectionRange($0, range).length > 0 }) else { continue }
                default:
                    break
                }
                guard !matches.contains(where: { NSIntersectionRange($0.range, range).length > 0 }) else { continue }
                matches.append(SensitiveTextMatch(kind: rule.kind, range: range))
            }
        }
        return matches.sorted { $0.range.location < $1.range.location }
    }

    static func wordRanges(overlapping range: NSRange, in text: String) -> [NSRange] {
        guard let regex = try? NSRegularExpression(pattern: #"\S+"#) else { return [] }
        return regex.matches(in: text, range: NSRange(text.startIndex..., in: text))
            .map(\.range)
            .filter { NSIntersectionRange($0, range).length > 0 }
    }

    private static func passesLuhn(_ value: Substring) -> Bool {
        let digits = value.utf8.filter { (48...57).contains($0) }.map { Int($0) - 48 }
        guard let first = digits.first, digits.contains(where: { $0 != first }) else { return false }
        let sum = digits.reversed().enumerated().reduce(0) { sum, entry in
            let digit = entry.offset.isMultiple(of: 2) ? entry.element : entry.element * 2
            return sum + (digit > 9 ? digit - 9 : digit)
        }
        return sum.isMultiple(of: 10)
    }

    private static func isIPAddress(_ value: Substring) -> Bool {
        if value.contains(".") {
            let tail = value.lastIndex(of: ":").map { value[value.index(after: $0)...] } ?? value
            let parts = tail.split(separator: ".", omittingEmptySubsequences: false)
            guard parts.count == 4, parts.allSatisfy({ $0.count == 1 || !$0.hasPrefix("0") }) else { return false }
        }
        let address = String(value)
        if value.contains(":") {
            var bytes = in6_addr()
            return inet_pton(AF_INET6, address, &bytes) == 1
        }
        var bytes = in_addr()
        return inet_pton(AF_INET, address, &bytes) == 1
    }

    private static func isPhone(_ value: Substring) -> Bool {
        guard (7...15).contains(value.filter(\.isNumber).count),
              value.contains(where: { "+() .-".contains($0) }),
              value.filter({ $0 == "(" }).count == value.filter({ $0 == ")" }).count else { return false }
        return !value.contains(".") || (value.allSatisfy { $0 == "." || $0.isNumber }
            && value.split(separator: ".", omittingEmptySubsequences: false).map(\.count) == [3, 3, 4])
    }

    static func imageRect(fromVision rect: CGRect, pixelSize: CGSize) -> CGRect? {
        guard pixelSize.width.isFinite, pixelSize.height.isFinite, pixelSize.width > 0, pixelSize.height > 0,
              rect.minX.isFinite, rect.minY.isFinite, rect.width.isFinite, rect.height.isFinite,
              rect.width > 0, rect.height > 0 else { return nil }
        // Include a small safety margin around OCR glyph bounds, rounded out to full pixels.
        let pixels = CGRect(
            x: rect.minX * pixelSize.width,
            y: (1 - rect.maxY) * pixelSize.height,
            width: rect.width * pixelSize.width,
            height: rect.height * pixelSize.height
        ).insetBy(dx: -2, dy: -2).integral
            .intersection(CGRect(origin: .zero, size: pixelSize))
        guard !pixels.isNull, !pixels.isEmpty else { return nil }
        return CGRect(x: pixels.minX / pixelSize.width, y: pixels.minY / pixelSize.height,
                      width: pixels.width / pixelSize.width, height: pixels.height / pixelSize.height)
    }
}
