// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "Pocketport",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(name: "Pocketport", path: "Sources/Pocketport")
    ]
)
