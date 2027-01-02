plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
    id("com.google.gms.google-services")
}

// Google Analytics' file is src/release/google-services.json, kept out of git. A debug build, or a copy of the
// source without the file, builds all the same and sends Google nothing.
googleServices {
    missingGoogleServicesStrategy = com.google.gms.googleservices.GoogleServicesPlugin.MissingGoogleServicesStrategy.IGNORE
}

// The release key.
apply(from = "../../tv/signing.gradle")

/** From mobile/.env, so keys stay out of git: the first of [names] set. */
fun env(vararg names: String): String = rootProject.file(".env").takeIf { it.exists() }?.readLines().orEmpty()
    .map { it.trim() }
    .firstOrNull { line -> names.any { line.startsWith("$it=") } }
    ?.substringAfter('=')?.trim().orEmpty()

// The Expo name still works.
val subdlKey = env("SUBDL_KEY", "EXPO_PUBLIC_SUBDL_KEY")

android {
    namespace = "com.torrentviewer.mobile"
    compileSdk = 37

    defaultConfig {
        // The Expo build's id and key (debug.keystore; see tv/signing.gradle): a release installs over it in place
        // and imports its AsyncStorage on first launch.
        applicationId = "com.torrentviewer.app"
        minSdk = 24
        targetSdk = 36
        versionCode = 9
        versionName = "2.6.0"
        buildConfigField("String", "SUBDL_KEY", "\"$subdlKey\"")
        // Public ids, no secrets: both sign in by device code.
        buildConfigField("String", "SIMKL_CLIENT_ID", "\"${env("SIMKL_CLIENT_ID")}\"")
        buildConfigField("String", "MDBLIST_CLIENT_ID", "\"${env("MDBLIST_CLIENT_ID")}\"")
        // AniList's client id: public too, signed in by its implicit grant with watchly://anilist as the redirect.
        buildConfigField("String", "ANILIST_CLIENT_ID", "\"${env("ANILIST_CLIENT_ID")}\"")
        buildConfigField("String", "TMDB_KEY", "\"${env("TMDB_KEY")}\"")
        // The watch party relay (party/, a Cloudflare Worker); blank hides the feature.
        buildConfigField("String", "PARTY_URL", "\"${env("PARTY_URL")}\"")
        buildConfigField("long", "BUILD_TIME", "${System.currentTimeMillis()}L")
        manifestPlaceholders["appLabel"] = "Watchly"
    }

    // libtorrent4j and libVLC each ship a large .so per ABI: one APK per ABI.
    // -PuniversalApk adds one APK with every ABI, for the release page.
    splits {
        abi {
            isEnable = true
            reset()
            include("armeabi-v7a", "arm64-v8a", "x86")
            isUniversalApk = providers.gradleProperty("universalApk").isPresent
        }
    }

    signingConfigs {
        getByName("debug") {
            storeFile = file("debug.keystore")
            storePassword = "android"
            keyAlias = "androiddebugkey"
            keyPassword = "android"
        }
    }

    buildTypes {
        // Beside the Expo app rather than over it, while the rewrite is short of parity.
        debug {
            applicationIdSuffix = ".next"
            manifestPlaceholders["appLabel"] = "Watchly Next"
            signingConfig = signingConfigs.getByName("debug")
        }
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    // Native libraries stay uncompressed in the APK and are mapped from there.
    packaging { jniLibs { useLegacyPackaging = false } }
}

dependencies {
    implementation(project(":core"))
    implementation("androidx.activity:activity-compose:1.13.0")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.9.4")
    // Google Cast: the Expo build's version, with MediaRouter's device chooser.
    implementation("com.google.android.gms:play-services-cast-framework:21.5.0")
    // Google Analytics (see Analytics.kt).
    implementation(platform("com.google.firebase:firebase-bom:35.3.0"))
    implementation("com.google.firebase:firebase-analytics")
    // New-episode notifications: a check twice a day, even with the app closed.
    implementation("androidx.work:work-runtime-ktx:2.10.0")
    // Only for the AppCompat theme that chooser dialog insists on.
    implementation("androidx.appcompat:appcompat:1.7.1")
    // Reads the TV's pairing code with the camera, inside the app (Apache-2.0, nothing of Google's).
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
    // The frosted bar over a scrolled page: Compose's own blur blurs a view itself, not what scrolls behind it.
    implementation("dev.chrisbanes.haze:haze:1.7.1")
    // Nuvio's torrent engine, from NuvioTV's app/libs (GPL-3.0): Settings → Streaming → Torrent engine.
    implementation(files("libs/lib-nuvio-engine-android-0.1.6.aar"))
}
