buildscript {
    dependencies {
        // The oldest Kotlin version that README.md promises.
        classpath("org.jetbrains.kotlin:kotlin-gradle-plugin:2.4.0")
    }
}

plugins {
    alias(libs.plugins.android.library)
}

android {
    namespace = "consumer"
    compileSdk = 35
    defaultConfig { minSdk = 24 }
    compileOptions {
        // The default of AGP. The SDK has Java 17, so an app cannot compile a public inline function of the SDK.
        sourceCompatibility = JavaVersion.VERSION_11
        targetCompatibility = JavaVersion.VERSION_11
    }
}

dependencies {
    implementation("net.kyberware:kyberware-sdk:" + providers.gradleProperty("kyberware.sdk.version").get())
}
