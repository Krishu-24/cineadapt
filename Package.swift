// swift-tools-version: 6.0

import PackageDescription

let package = Package(
    name: "CineAdapt",
    platforms: [.macOS(.v13)],
    products: [
        .library(name: "CineAdaptCore", targets: ["CineAdaptCore"]),
        .executable(name: "cineadapt", targets: ["CineAdaptCLI"]),
    ],
    targets: [
        .target(
            name: "CineAdaptCore",
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("CoreGraphics"),
                .linkedFramework("CoreMedia"),
                .linkedFramework("Metal"),
                .linkedFramework("VideoToolbox"),
            ]
        ),
        .executableTarget(
            name: "CineAdaptCLI",
            dependencies: ["CineAdaptCore"]
        ),
        .testTarget(
            name: "CineAdaptCoreTests",
            dependencies: ["CineAdaptCore"],
            resources: [.copy("Fixtures")]
        ),
    ],
    swiftLanguageModes: [.v5]
)
