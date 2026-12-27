buildscript {
    dependencies {
        // The oldest Kotlin version that README.md promises.
        classpath("org.jetbrains.kotlin:kotlin-gradle-plugin:2.4.21")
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
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    implementation("net.kyberware:kyberware-sdk:" + providers.gradleProperty("kyberware.sdk.version").get())
}
