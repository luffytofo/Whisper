// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "Whisper",
    platforms: [
        .macOS(.v13)
    ],
    products: [
        .library(name: "WhisperCore", targets: ["WhisperCore"]),
        .executable(name: "Whisper", targets: ["Whisper"])
    ],
    targets: [
        .target(
            name: "CArgon2",
            dependencies: [],
            path: "Sources/CArgon2",
            publicHeadersPath: "include"
        ),
        .target(
            name: "CTinyLM",
            dependencies: [],
            path: "Sources/CTinyLM",
            publicHeadersPath: "include"
        ),
        .target(
            name: "WhisperCore",
            dependencies: ["CArgon2", "CTinyLM"],
            path: "Sources/WhisperCore"
        ),
        .executableTarget(
            name: "Whisper",
            dependencies: ["WhisperCore"],
            path: "Sources/WhisperApp",
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("Carbon"),
                .linkedFramework("ApplicationServices"),
                .linkedFramework("CryptoKit"),
                .linkedFramework("Security"),
                .linkedFramework("IOKit")
            ]
        ),
        .executableTarget(
            name: "WhisperSelfTest",
            dependencies: ["WhisperCore"],
            path: "Sources/WhisperSelfTest"
        )
    ]
)
