// Kyberware — sample application.
//
// The smallest integration that exercises every path: initialise, resolve, App Links, consent.
// It talks to a kyberware-control running on the development machine (10.0.2.2 from the emulator).

import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    // No org.jetbrains.kotlin.android: AGP 9 compiles Kotlin itself (built-in Kotlin).
    alias(libs.plugins.android.application)
}

android {
    namespace = "net.kyberware.sample"
    // androidx.core 1.19 requires compiling against API 37. The sample's targetSdk stays at 35.
    compileSdk = 37

    defaultConfig {
        applicationId = "net.kyberware.sample"
        minSdk = 23
        targetSdk = 35
        versionCode = 1
        versionName = "1.0.0"

        // Override on the command line: -Pkyberware.sample.endpoint=https://links.example.sk -Pkyberware.sample.sdkKey=kybsdk_…
        val escape: (String) -> String = { it.replace("\\", "\\\\").replace("\"", "\\\"") }
        val endpoint = providers.gradleProperty("kyberware.sample.endpoint").getOrElse("http://10.0.2.2:8081")
        val sdkKey = providers.gradleProperty("kyberware.sample.sdkKey").getOrElse("kybsdk_sample")
        buildConfigField("String", "KYBERWARE_ENDPOINT", "\"${escape(endpoint)}\"")
        buildConfigField("String", "KYBERWARE_SDK_KEY", "\"${escape(sdkKey)}\"")
    }

    buildFeatures {
        buildConfig = true
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    implementation(project(":kyberware-sdk"))

    // Optional for the SDK; the sample ships it so the install id lands in EncryptedSharedPreferences.
    implementation(libs.androidx.security.crypto)

    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.kotlinx.coroutines.android)
}
