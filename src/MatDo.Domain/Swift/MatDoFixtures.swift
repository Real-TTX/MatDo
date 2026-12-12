import Foundation

/// The shared fixtures of MatDo's domain (the JSON files in `src/MatDo.Domain/Fixtures`), for the Swift port of the parser, the repetitions, the calendar and the rules of tasks
/// (MatDo for iOS, Real-TTX/MatDoMobile): the same cases MatDo.Domain's tests pass. Taken by the commit of a published version of MatDo.Domain.
public enum MatDoFixtures {
    /// The bytes of a fixture: `quickadd`, `recurrence`, `calendar`, `taskrules`.
    public static func data(_ name: String) throws -> Data {
        guard let url = Bundle.module.url(forResource: name, withExtension: "json", subdirectory: "Fixtures") else {
            throw CocoaError(.fileNoSuchFile, userInfo: [NSFilePathErrorKey: "Fixtures/\(name).json"])
        }
        return try Data(contentsOf: url)
    }
}
