// swift-tools-version:5.9
// The shared fixtures of MatDo's domain for the Swift port (MatDo for iOS): the cases of src/MatDo.Domain/Fixtures, which MatDo.Domain's
// tests pass too. Only the fixtures – the domain itself is C# (the NuGet package MatDo.Domain, MatDesign docs/DOMAIN-PACKAGES.md).
import PackageDescription

let package = Package(
    name: "MatDoDomain",
    platforms: [.iOS(.v17), .macOS(.v13)],
    products: [
        .library(name: "MatDoFixtures", targets: ["MatDoFixtures"]),
    ],
    targets: [
        .target(
            name: "MatDoFixtures",
            path: "src/MatDo.Domain",
            exclude: ["Parsing", "Records", "Texts", "MatDo.Domain.csproj", "README.md"],
            sources: ["Swift"],
            resources: [.copy("Fixtures")]
        ),
    ]
)
