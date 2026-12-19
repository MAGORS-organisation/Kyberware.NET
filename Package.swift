// swift-tools-version: 6.0
//
// Kyberware — iOS SDK (Root Package Manifest).
// Self-hosted, EU-first deep linking and attribution. MIT licensed.
//
// Enables Xcode and Swift Package Manager to consume KyberwareSDK directly via repository URL.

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
            path: "sdk/ios/Sources/KyberwareSDK",
            resources: [
                .copy("PrivacyInfo.xcprivacy")
            ],
            swiftSettings: [
                .swiftLanguageMode(.v6)
            ]
        ),
        .testTarget(
            name: "KyberwareSDKTests",
            dependencies: ["KyberwareSDK"],
            path: "sdk/ios/Tests/KyberwareSDKTests",
            swiftSettings: [
                .swiftLanguageMode(.v6)
            ]
        )
    ]
)
