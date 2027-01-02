# Third-party notices

Watchly's own source code is under the [GNU General Public License v3.0](LICENSE). The apps are
built with the open-source components below, each under its own license. The full license texts
are at the links.

## Android phone and TV (`mobile/`, `tv/`)

| Component | License |
|---|---|
| [AndroidX Media3](https://github.com/androidx/media) (ExoPlayer) | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| [Jellyfin Media3 FFmpeg decoder](https://github.com/jellyfin/jellyfin-androidx-media), which includes [FFmpeg](https://ffmpeg.org) | [GPL 3.0](https://www.gnu.org/licenses/gpl-3.0.txt) |
| [LibVLC for Android](https://code.videolan.org/videolan/vlc-android) | [LGPL 2.1](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.en.html) |
| [libtorrent4j](https://github.com/aldenml/libtorrent4j), which includes [libtorrent](https://libtorrent.org). On ARM both are built from source with [Watchly's patches](tv/core/libtorrent) | [MIT](https://opensource.org/license/mit) · libtorrent: [BSD 3-Clause](https://github.com/arvidn/libtorrent/blob/RC_2_0/LICENSE) |
| Nuvio Engine 0.1.6 (`lib-nuvio-engine-android`), from [NuvioTV](https://github.com/NuvioMedia/NuvioTV): the phone's optional torrent engine | [GPL 3.0](https://github.com/NuvioMedia/NuvioTV/blob/dev/LICENSE) |
| The plugin runtime follows [NuvioMobile](https://github.com/NuvioMedia/NuvioMobile)'s, with its [JavaScript polyfills](tv/core/src/main/resources/plugins/world.js) | [GPL 3.0](LICENSE) |
| [quickjs-kt](https://github.com/dokar3/quickjs-kt), which includes [QuickJS](https://bellard.org/quickjs/): runs plugins | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) · QuickJS: [MIT](https://opensource.org/license/mit) |
| [jsoup](https://github.com/jhy/jsoup) | [MIT](https://jsoup.org/license) |
| [crypto-js](https://github.com/brix/crypto-js) 4.2.0 | [MIT](tv/core/src/main/resources/plugins/crypto-js.LICENSE) |
| [Jetpack Compose](https://developer.android.com/jetpack/compose), AndroidX, [Kotlin](https://kotlinlang.org) | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| [OpenSSL](https://www.openssl.org), inside libtorrent4j | [Apache 2.0](https://www.openssl.org/source/license.html) |
| [OkHttp](https://github.com/square/okhttp) | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| [Coil](https://github.com/coil-kt/coil) | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| [ZXing](https://github.com/zxing/zxing) | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| [Lucide icons](https://lucide.dev) via [composables icons-lucide](https://github.com/composablehorizons/compose-icons) | [ISC](https://lucide.dev/license) · wrapper: [MIT](https://opensource.org/license/mit) |
| [JSON-java](https://github.com/stleary/JSON-java) (`org.json`) | [Public domain](https://github.com/stleary/JSON-java/blob/master/LICENSE) |
| Google Play services Cast framework | [Android Software Development Kit License](https://developer.android.com/studio/terms) |
| [Google Analytics for Firebase](https://firebase.google.com/docs/analytics), in the phone app | [Android Software Development Kit License](https://developer.android.com/studio/terms) · the open-source parts: [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| [Haze](https://github.com/chrisbanes/haze): the frosted bars and panels | [Apache 2.0](https://github.com/chrisbanes/haze/blob/main/LICENSE) |
| [OpenTune](https://github.com/justshivv/Opentune): the phone's bottom dock and its stretching tab lens, after its `BottomChrome.kt` | [GPL 3.0](https://github.com/justshivv/Opentune/blob/main/LICENSE) |
| [Poppins](https://github.com/itfoundry/Poppins) font, on Windows too | [SIL Open Font License 1.1](tv/core/src/main/assets/licenses/Poppins-OFL.txt) |
| [Anton](https://github.com/googlefonts/AntonFont) font: the phone's opening titles | [SIL Open Font License 1.1](mobile/app/src/main/assets/licenses/Anton-OFL.txt) |
| [Open Peeps](https://www.openpeeps.com) by Pablo Stanley, via [DiceBear](https://www.dicebear.com/styles/open-peeps/): the people profile icons, on Windows too | [CC0 1.0](tv/core/src/main/assets/people/LICENSE) |
| [TMDB](https://www.themoviedb.org) film collections, for watch orders | [API terms](https://www.themoviedb.org/api-terms-of-use). This product uses the TMDB API but is not endorsed or certified by TMDB. |

> [!IMPORTANT]
> All of Watchly is distributed under the terms of the GPL 3.0, which the Jellyfin FFmpeg decoder in
> the Android APKs also requires. Their complete source code is this repository.

## Windows (`windows/`)

| Component | License |
|---|---|
| [LibVLCSharp](https://github.com/videolan/libvlcsharp) | [LGPL 2.1](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.en.html) |
| [VLC / libVLC](https://www.videolan.org/vlc/libvlc.html) (`VideoLAN.LibVLC.Windows`) | [LGPL 2.1 or later](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.en.html); some bundled VLC modules are [GPL 2.0 or later](https://www.gnu.org/licenses/old-licenses/gpl-2.0.en.html) |
| [MonoTorrent](https://github.com/alanmcgovern/monotorrent) | [MIT](https://github.com/alanmcgovern/monotorrent/blob/master/LICENSE) |
| [QRCoder](https://github.com/codebude/QRCoder) | [MIT](https://github.com/codebude/QRCoder/blob/master/LICENSE.txt) |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | [MIT](https://github.com/CommunityToolkit/dotnet/blob/main/License.md) |
| [.NET](https://github.com/dotnet/runtime) | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| [Jint](https://github.com/sebastienros/jint), which runs plugins | [BSD 2-Clause](https://github.com/sebastienros/jint/blob/main/LICENSE.txt) |
| [Acornima](https://github.com/adams85/acornima), inside Jint | [BSD 3-Clause](https://github.com/adams85/acornima/blob/master/LICENSE) |
| [AngleSharp](https://github.com/AngleSharp/AngleSharp), which reads pages for plugins | [MIT](https://github.com/AngleSharp/AngleSharp/blob/main/LICENSE) |
| The [plugin world](tv/core/src/main/resources/plugins/world.js) from [NuvioMobile](https://github.com/NuvioMedia/NuvioMobile), and [crypto-js](https://github.com/brix/crypto-js) 4.2.0 | [GPL 3.0](LICENSE) · crypto-js: [MIT](tv/core/src/main/resources/plugins/crypto-js.LICENSE) |
| [Poppins](https://github.com/itfoundry/Poppins) font | [SIL Open Font License 1.1](windows/Watchly/Assets/Fonts/OFL.txt) |
| [Fluent Emoji](https://github.com/microsoft/fluentui-emoji) watch party reactions | [MIT](windows/Watchly/Assets/Reactions/LICENSE) |

## Mac and Linux (`linux/`, `macos/`)

Everything in the Windows list, with these in place of WPF and the Windows build of libVLC:

| Component | License |
|---|---|
| [Avalonia](https://github.com/AvaloniaUI/Avalonia), which includes [SkiaSharp](https://github.com/mono/SkiaSharp) and [HarfBuzzSharp](https://github.com/mono/SkiaSharp) | [MIT](https://github.com/AvaloniaUI/Avalonia/blob/master/licence.md) |
| [VLC / libVLC](https://www.videolan.org/vlc/libvlc.html): `VideoLAN.LibVLC.Mac` on the Mac, Ubuntu 22.04's packages in the AppImage | [LGPL 2.1 or later](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.en.html); some bundled VLC modules are [GPL 2.0 or later](https://www.gnu.org/licenses/old-licenses/gpl-2.0.en.html) |

The AppImage also carries the Ubuntu 22.04 libraries VLC and Avalonia need, each under its own license.

## LG and Samsung (`webtv/`)

| Component | License |
|---|---|
| [torrent-stream](https://github.com/mafintosh/torrent-stream), with [Watchly's edits](webtv/service/patch.js), and the npm packages it uses | [MIT](https://github.com/mafintosh/torrent-stream/blob/master/LICENSE) |
| [matroska-subtitles](https://github.com/mathiasvr/matroska-subtitles), on LG | [MIT](https://opensource.org/license/mit) |
| The sound converter from [NuvioTVSmart](https://github.com/NuvioMedia/NuvioTVSmart) 1.8.1, with [Watchly's changes](webtv/service/audio/README.md) | [GPL 3.0](LICENSE) |
| [FFmpeg](https://ffmpeg.org) 5.1.4, inside it, built through [ffmpeg.wasm](https://github.com/ffmpegwasm/ffmpeg.wasm) | [LGPL 2.1+](webtv/service/audio/dts/COPYING.LGPLv2.1) · ffmpeg.wasm: [MIT](webtv/service/audio/dts/ffmpeg-wasm.LICENSE) |
| The [plugin world](tv/core/src/main/resources/plugins/world.js) from [NuvioMobile](https://github.com/NuvioMedia/NuvioMobile), and [crypto-js](https://github.com/brix/crypto-js) 4.2.0 | [GPL 3.0](LICENSE) · crypto-js: [MIT](tv/core/src/main/resources/plugins/crypto-js.LICENSE) |
| [htmlparser2](https://github.com/fb55/htmlparser2) and [dom-serializer](https://github.com/cheeriojs/dom-serializer), which read pages for plugins | [MIT](https://opensource.org/license/mit) |
| [css-select](https://github.com/fb55/css-select), [css-what](https://github.com/fb55/css-what), [nth-check](https://github.com/fb55/nth-check), [domutils](https://github.com/fb55/domutils), [domhandler](https://github.com/fb55/domhandler), [domelementtype](https://github.com/fb55/domelementtype) and [entities](https://github.com/fb55/entities), for the same | [BSD 2-Clause](https://opensource.org/license/bsd-2-clause) |
| [boolbase](https://github.com/fb55/boolbase) | [ISC](https://opensource.org/license/isc-license-txt) |
| [QR Code generator](https://www.nayuki.io/page/qr-code-generator-library) by Project Nayuki, which `qr.js` follows | [MIT](https://opensource.org/license/mit) |
| [Lucide icons](https://lucide.dev) | [ISC](https://lucide.dev/license) |
| [Simple Icons](https://simpleicons.org), the logos on the download cards | [CC0 1.0](https://github.com/simple-icons/simple-icons/blob/develop/LICENSE.md) |
| [Poppins](https://github.com/itfoundry/Poppins) font | [SIL Open Font License 1.1](webtv/app/fonts/Poppins-OFL.txt) |
| [Open Peeps](https://www.openpeeps.com) by Pablo Stanley, via [DiceBear](https://www.dicebear.com/styles/open-peeps/) | [CC0 1.0](tv/core/src/main/assets/people/LICENSE) |

## Online services

Titles, artwork and other information shown in the apps come from these services at run time. None
of their content is part of this repository, and it belongs to its respective owners.

| Service | Used for |
|---|---|
| [Cinemeta](https://v3-cinemeta.strem.io) (Stremio) | Film and series catalogues, details and artwork |
| [TVmaze](https://www.tvmaze.com) | Episode stills · API licensed [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) |
| [Wikipedia](https://www.wikipedia.org) | Cast photos (freely licensed images only) |
| [IntroDB](https://introdb.app), [TheIntroDB](https://theintrodb.org) | Intro timings for Skip intro |
| [SubDL](https://subdl.com) | Subtitles, with your own key |
| [OpenSubtitles](https://www.opensubtitles.org) addon (Stremio) | Subtitles, through the addon added by default |
| [AniList](https://anilist.co) ([API](https://docs.anilist.co)) | Anime scores, studios and airing times on the phone, and watched marks with your own account |
| [anime-lists](https://github.com/Fribb/anime-lists) by Fribb | Which AniList entry is which IMDb title and season |
| [TMDB](https://www.themoviedb.org) | Suggestions, cast, age ratings and film collections |
| [Kitsu](https://kitsu.app), through its Stremio addon | Anime catalogues |
| [Stremio](https://www.stremio.com), [Nuvio](https://nuvio.tv), [Simkl](https://simkl.com), [MDBList](https://mdblist.com) | Your library and watched marks, with your own account |
| [TorBox](https://torbox.app) | Streams over HTTPS, with your own key |
| [Cloudflare Workers](https://workers.cloudflare.com) | The watch party relay, passing messages it can't read, and the daily count of devices |
| [Cloudflare DNS](https://developers.cloudflare.com/1.1.1.1/) | A backup when the desktop apps can't look an address up |
| [GitHub](https://github.com/sammyZi/Watchly) | Downloads, and whether there is a newer version |
