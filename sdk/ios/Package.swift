// swift-tools-version: 6.0
//
// Kyberware — iOS SDK.
// Self-hosted, EU-first deep linking and attribution. MIT licensed.
//
// Deliberately dependency-free: every transitive dependency of an SDK becomes a
// dependency of every customer application. Networking is URLSession only.

import PackageDescription

let package = Package(
    name: "KyberwareSDK",
    platforms: [
        .iOS(.v15),
        .macCatalyst(.v15),
        .tvOS(.v15),
        .visionOS(.v1),
        .macOS(.v12)
    ],
    products: [
        .library(name: "KyberwareSDK", targets: ["KyberwareSDK"])
    ],
    dependencies: [],
    targets: [
        .target(
            name: "KyberwareSDK",
            dependencies: [],
            path: "Sources/KyberwareSDK",
            resources: [
                // Apple privacy manifest. SwiftPM ships it inside
                // the target's resource bundle, where Xcode aggregates it at build time.
                .copy("PrivacyInfo.xcprivacy")
            ],
            swiftSettings: [
                .swiftLanguageMode(.v6)
            ]
        ),
        .testTarget(
            name: "KyberwareSDKTests",
            dependencies: ["KyberwareSDK"],
            path: "Tests/KyberwareSDKTests",
            swiftSettings: [
                .swiftLanguageMode(.v6)
            ]
        )
    ]
)
