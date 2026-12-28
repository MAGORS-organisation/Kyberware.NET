// Kyberware — Android SDK module.
//
// Thin by design: the only runtime dependencies are the platform HTTP client
// (OkHttp), coroutines, kotlinx.serialization and Google's Install Referrer library. Every
// dependency of an SDK becomes a dependency of every customer application, so nothing else is
// added. androidx.security:security-crypto is compileOnly: the SDK uses it when the host
// application ships it and falls back to plain SharedPreferences otherwise.

import org.jetbrains.kotlin.gradle.dsl.JvmDefaultMode
import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    // No org.jetbrains.kotlin.android: AGP 9 compiles Kotlin itself (built-in Kotlin).
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.serialization)
    `maven-publish`
}

val sdkGroup: String = providers.gradleProperty("kyberware.sdk.group").getOrElse("net.kyberware")
val sdkVersion: String = providers.gradleProperty("kyberware.sdk.version").getOrElse("0.0.0-SNAPSHOT")

group = sdkGroup
version = sdkVersion

android {
    namespace = "net.kyberware.sdk"
    // Kept at 35 on purpose: AGP 9 requires an app that consumes this library to compile against
    // at least the library's compileSdk, and the SDK needs no API above 35.
    compileSdk = 35

    defaultConfig {
        minSdk = 24
        consumerProguardFiles("consumer-rules.pro")
        // Surfaced as Kyberware.VERSION so a support engineer can tell which build produced a request.
        buildConfigField("String", "SDK_VERSION", "\"$sdkVersion\"")
    }

    buildFeatures {
        buildConfig = true
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    testOptions {
        unitTests {
            // android.util.Log and friends return defaults instead of throwing on the JVM. Every
            // internal component is written so that no test needs a real Android class.
            isReturnDefaultValues = true
            all { test ->
                test.useJUnitPlatform()
                test.testLogging {
                    events("passed", "skipped", "failed")
                    exceptionFormat = org.gradle.api.tasks.testing.logging.TestExceptionFormat.FULL
                }
            }
        }
    }

    publishing {
        singleVariant("release") {
            // Android Studio shows both to a developer. The plugin makes the second one from the KDoc.
            withSourcesJar()
            withJavadocJar()
        }
    }

    lint {
        abortOnError = true
    }
}

kotlin {
    // Every public declaration must carry an explicit visibility modifier and an explicit return
    // type: the API surface is a contract, not an accident.
    explicitApi()

    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
        // The stable replacement of the former -Xjvm-default=all: interface default methods only,
        // no DefaultImpls classes.
        jvmDefault.set(JvmDefaultMode.NO_COMPATIBILITY)
    }
}

dependencies {
    implementation(libs.kotlinx.coroutines.core)
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.kotlinx.serialization.json)
    // api: KyberwareConfig.Builder.okHttpClient has a type of OkHttp, so an app needs it to compile that call.
    api(libs.okhttp)
    implementation(libs.installreferrer)

    // Optional at runtime, see InstallIdStore / KeyValueStore.
    compileOnly(libs.androidx.security.crypto)

    testImplementation(libs.junit.jupiter)
    testImplementation(libs.kotlinx.coroutines.test)
    testImplementation(libs.okhttp.mockwebserver)
    testRuntimeOnly(libs.junit.platform.launcher)
}

publishing {
    repositories {
        // A folder in the layout of a Maven repository. .github/scripts/sdk-package.py checks it and makes the
        // archive of a release from it. No build publishes anywhere else.
        maven {
            name = "folder"
            url = uri(layout.buildDirectory.dir("maven"))
        }
    }

    publications {
        register<MavenPublication>("release") {
            groupId = sdkGroup
            artifactId = "kyberware-sdk"
            version = sdkVersion

            afterEvaluate {
                from(components["release"])
            }

            pom {
                name.set("Kyberware Android SDK")
                description.set(
                    "Android client for Kyberware: Install Referrer, App Links reporting " +
                        "and batched event delivery against the Kyberware SDK plane.",
                )
                url.set("https://github.com/MAGORS-organisation/Kyberware.NET")
                inceptionYear.set("2026")
                licenses {
                    license {
                        name.set("MIT License")
                        url.set("https://opensource.org/licenses/MIT")
                        distribution.set("repo")
                    }
                }
                organization {
                    name.set("MAG\u00D8RS, organisation.")
                    url.set("https://github.com/MAGORS-organisation")
                }
                developers {
                    developer {
                        name.set("Kyberware")
                        email.set("dev@kyberware.net")
                        organization.set("MAG\u00D8RS, organisation.")
                        organizationUrl.set("https://github.com/MAGORS-organisation")
                    }
                }
                scm {
                    url.set("https://github.com/MAGORS-organisation/Kyberware.NET/tree/v$sdkVersion/sdk/android")
                    connection.set("scm:git:https://github.com/MAGORS-organisation/Kyberware.NET.git")
                    developerConnection.set("scm:git:https://github.com/MAGORS-organisation/Kyberware.NET.git")
                    tag.set("v$sdkVersion")
                }
                issueManagement {
                    system.set("GitHub")
                    url.set("https://github.com/MAGORS-organisation/Kyberware.NET/issues")
                }
            }
        }
    }
}
