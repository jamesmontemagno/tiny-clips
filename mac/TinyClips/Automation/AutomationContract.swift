import Foundation

/// The shared automation contract (`shared/automation/commands.json`), bundled as a resource.
struct AutomationContract: Decodable {
    struct Param: Decodable {
        var type: String?
        /// True only for top-level `"required": true`. Object params carry a JSON Schema
        /// `required` array of property names instead, which does not make the param required.
        var required: Bool?
        var `enum`: [String]?

        private enum CodingKeys: String, CodingKey {
            case type, required, `enum`
        }

        init(type: String? = nil, required: Bool? = nil, enum values: [String]? = nil) {
            self.type = type
            self.required = required
            self.enum = values
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            type = try container.decodeIfPresent(String.self, forKey: .type)
            required = try? container.decodeIfPresent(Bool.self, forKey: .required)
            `enum` = try? container.decodeIfPresent([String].self, forKey: .enum)
        }
    }

    struct Command: Decodable {
        var name: String
        var scope: String
        var additionalScopes: [String]?
        var description: String
        var params: [String: Param]
    }

    /// The legal states and transitions of something an agent starts and then polls: a recording,
    /// a scrolling capture, or an export job. An empty `from` list creates a new instance.
    struct Lifecycle: Decodable {
        struct Transition: Decodable {
            var command: String?
            var event: String?
            var from: [String]
            var to: [String]
            var platforms: [String]?
        }

        var status: String
        var initial: String
        var states: [String]
        var terminal: [String]?
        var rejectedWith: String?
        var transitions: [Transition]
    }

    var protocolVersion: Int
    var scopes: [String: String]
    var sensitiveScopes: [String]
    var sessionCommands: [String]
    var commands: [Command]
    var errors: [String: String]
    /// Scopes older clients may still request or hold; pairing ignores them and they grant nothing.
    private var storedRetiredScopes: [String]?
    var features: [String]?
    var lifecycles: [String: Lifecycle]?

    var retiredScopes: [String] { storedRetiredScopes ?? [] }

    private enum CodingKeys: String, CodingKey {
        case protocolVersion, scopes, sensitiveScopes, sessionCommands, commands, errors, features, lifecycles
        case storedRetiredScopes = "retiredScopes"
    }

    static let resourceName = "commands"

    static func load(from url: URL) throws -> AutomationContract {
        try JSONDecoder().decode(AutomationContract.self, from: Data(contentsOf: url))
    }

    /// The contract shipped inside the app bundle, or `nil` if the resource is missing.
    static let bundled: AutomationContract? = {
        guard let url = Bundle.main.url(forResource: resourceName, withExtension: "json") else { return nil }
        return try? load(from: url)
    }()

    func command(named name: String) -> Command? {
        commands.first { $0.name == name }
    }

    func isSensitive(scope: String) -> Bool {
        sensitiveScopes.contains(scope)
    }

    /// Scope names in a stable order for display: everyday capabilities first, sensitive scopes last.
    var displayScopes: [String] {
        let preferred = ["read", "capture", "record", "edit", "export", "settings"]
        let regular = scopes.keys
            .filter { !isSensitive(scope: $0) }
            .sorted { (preferred.firstIndex(of: $0) ?? .max, $0) < (preferred.firstIndex(of: $1) ?? .max, $1) }
        return regular + sensitiveScopes.filter { scopes[$0] != nil }
    }
}

/// Error codes from the contract's `errors` table.
enum AutomationErrorCode: String, Error, CaseIterable {
    case automationDisabled = "automation_disabled"
    case unauthorized
    case missingScope = "missing_scope"
    case approvalDenied = "approval_denied"
    case unknownCommand = "unknown_command"
    case notSupported = "not_supported"
    case invalidParams = "invalid_params"
    case busy
    case conflict
    case permissionRequired = "permission_required"
    case notFound = "not_found"
    case `internal`
}

/// A failure returned to an automation client.
struct AutomationError: LocalizedError, Equatable {
    var code: AutomationErrorCode
    var message: String

    var errorDescription: String? { message }

    init(_ code: AutomationErrorCode, _ message: String? = nil) {
        self.code = code
        self.message = message ?? AutomationContract.bundled?.errors[code.rawValue] ?? code.rawValue
    }
}
