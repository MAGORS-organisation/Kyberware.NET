// An app that uses the finished package of the SDK. It is a build of its own and gets the package as README.md says: the
// archive of a release, unpacked into libs/kyberware. So it also checks the dependencies that the package names. src/ uses
// each public name, so one that is gone or that has a different type is an error there. A parameter that becomes mandatory
// is an error too. A new name also gets a line there.
//
// .github/workflows/sdk-android.yml makes the package, unpacks it here, and then runs
//   gradle -p consumer compileReleaseKotlin compileReleaseJavaWithJavac -Pkyberware.sdk.version=<version>

pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

@Suppress("UnstableApiUsage")
dependencyResolutionManagement {
    repositories {
        // The SDK comes from this folder only, so no build asks a public repository for it.
        exclusiveContent {
            forRepository { maven { url = uri("libs/kyberware") } }
            filter { includeGroup("net.kyberware") }
        }
        google()
        mavenCentral()
    }
    versionCatalogs { create("libs") { from(files("../gradle/libs.versions.toml")) } }
}

rootProject.name = "kyberware-android-consumer"
