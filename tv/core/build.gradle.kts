// What the TV and phone apps share: the torrent engine, the players, indexers and metadata,
// the store, and the look (Ink, Type, artwork, title marks). The phone's build includes this
// directory as its own :core, so it stays free of anything D-pad specific.
plugins {
    id("com.android.library")
    id("org.jetbrains.kotlin.plugin.compose")
}

android {
    namespace = "com.torrentviewer.core"
    compileSdk = 37

    defaultConfig { minSdk = 24 }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures { compose = true }

    // libholes: frees what has been watched from a streamed file in place (TorrentStream's roll).
    ndkVersion = "27.1.12297006"
    externalNativeBuild { cmake { path = file("src/main/cpp/CMakeLists.txt"); version = "3.22.1" } }

    sourceSets { getByName("main").resources.directories.add("build/notices") } // filled by the notices task below

    // android.util.Log in shared code answers quietly on the JVM.
    testOptions { unitTests.isReturnDefaultValues = true }
}

// The GPL asks that a copy of it goes with the program: both files travel in each APK, under legal/.
val notices by tasks.registering(Sync::class) {
    from("../../LICENSE", "../../THIRD_PARTY_NOTICES.md")
    into(layout.buildDirectory.dir("notices/legal"))
}
tasks.matching { it.name.startsWith("process") && it.name.endsWith("JavaRes") }.configureEach { dependsOn(notices) }

dependencies {
    // The Java classes, and x86 for the emulator. On a phone or a TV the engine itself is our own build of
    // libtorrent, in src/main/jniLibs: see libtorrent/build.sh. Another version here needs it built again to match.
    val lt = "2.1.0-39"
    api("org.libtorrent4j:libtorrent4j:$lt")
    api("org.libtorrent4j:libtorrent4j-android-x86:$lt")
    api("org.videolan.android:libvlc-all:3.6.3")
    // 1.9.x: Jellyfin's prebuilt FFmpeg audio decoder (AC3/E-AC3/DTS/TrueHD) is built against 1.9.0.
    val media3 = "1.9.4"
    api("androidx.media3:media3-exoplayer:$media3")
    api("androidx.media3:media3-ui:$media3")
    api("org.jellyfin.media3:media3-ffmpeg-decoder:1.9.0+1")

    api(platform("androidx.compose:compose-bom:2026.06.01"))
    api("androidx.compose.ui:ui")
    api("androidx.compose.foundation:foundation")
    api("androidx.compose.animation:animation")
    api("androidx.compose.material3:material3")
    api("com.composables:icons-lucide-android:2.2.1")
    api("io.coil-kt.coil3:coil-compose:3.6.3")
    api("io.coil-kt.coil3:coil-network-okhttp:3.6.3")
    // Coil's own is 4.12, which tries a host's addresses one after another: a dead IPv6 one held every picture up
    // for the whole 10s timeout. 5 starts on IPv4 too after 250ms. See Routes.
    api("com.squareup.okhttp3:okhttp:5.5.1")
    api("androidx.core:core-ktx:1.17.0")
    // Nuvio plugins (PluginRuntime): the JavaScript engine they run in, and the HTML parser behind their cheerio.
    implementation("io.github.dokar3:quickjs-kt-android:1.1.4")
    implementation("org.jsoup:jsoup:1.24.1")

    testImplementation("junit:junit:4.13.2")
    // org.json is an Android stub on the JVM; the real one for unit tests.
    testImplementation("org.json:json:20240303")
    // The same engine built for a computer, so the tests run plugins for real; the phone's own is left out of them below.
    testRuntimeOnly("io.github.dokar3:quickjs-kt-jvm:1.1.4")
}

configurations.matching { it.name.endsWith("UnitTestRuntimeClasspath") }.configureEach { exclude(group = "io.github.dokar3", module = "quickjs-kt-android") }
