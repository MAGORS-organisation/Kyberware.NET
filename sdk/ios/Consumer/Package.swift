// swift-tools-version: 6.0
//
// A package that gets the SDK as an app does: from a git repository, by a version tag, through the manifest at the root of
// the repository. .github/workflows/sdk-ios.yml makes that repository from the checkout and then builds this package.
//
// Consumer.swift uses each public name, so one that is gone or that has a different type is an error there. An argument that
// becomes mandatory is an error too. A new name also gets a line there.

import PackageDescription

let package = Package(
    name: "Consumer",
    platforms: [.iOS(.v15)],
    products: [.library(name: "Consumer", targets: ["Consumer"])],
    dependencies: [
        .package(url: "file:///tmp/Kyberware.NET", exact: "0.0.1-b1")
    ],
    targets: [
        .target(name: "Consumer", dependencies: [.product(name: "KyberwareSDK", package: "Kyberware.NET")])
    ]
)
