# Xstremio

Xstremio is a C# UWP/XAML engineering prototype for a controller-first Stremio experience on Xbox One and Xbox Series X|S. It is not yet a production Stremio client.

## Project documentation

- [Architecture and service boundaries](docs/ARCHITECTURE.md)
- [Add-ons page and provider workflows](docs/ADDONS.md)
- [Developer setup, builds, tests and Xbox deployment](docs/DEVELOPMENT.md)
- [Project source map](docs/intro.md)
- [Validation checklist](docs/validation.md)
- [Stremio upstream integration notes](docs/upstream-stremio.md)

## Stremio upstream projects

The integration layer follows Stremio's maintained open-source contracts:

- [`Stremio/stremio-core`](https://github.com/Stremio/stremio-core) is the architectural and type-system source of truth.
- [`Stremio/stremio-addon-sdk`](https://github.com/Stremio/stremio-addon-sdk) supplies the HTTP add-on protocol and manifest/stream specifications.
- [`Stremio/stremio-api-client`](https://github.com/Stremio/stremio-api-client) supplies the official account API request pattern, login flow, and add-on collection synchronization contract.
- [`Stremio/stremio-web`](https://github.com/Stremio/stremio-web) is the reference thin-client composition: UI → core → API/add-ons, with playback kept behind a platform adapter.

The Rust core is not binary-linked yet because upstream has no supported UWP/.NET binding. This prototype ports the required manifest, catalog, metadata, and stream contracts into NativeAOT-compatible C# and keeps them isolated behind `StremioAddonClient`. See [docs/upstream-stremio.md](docs/upstream-stremio.md) for the reuse boundary and the path to a Rust/C bridge spike.

## Implemented

- Public movie and series browsing through the official Cinemeta add-on.
- Search through the Stremio add-on protocol.
- Metadata details and episode selection.
- User-configurable HTTPS stream add-on manifests with validation, manifest-declared routing, caching, and concurrent failure-isolated requests.
- Stremio email/password and Facebook sign-in through Stremio's official account flows, secure session-key persistence in Windows Credential Locker, startup/session validation through `getUser`, logout, and account add-on synchronization through `addonCollectionGet`.
- Stream classification into native-direct, streaming-service-dependent, external, and unsupported sources, with optional external Stremio Service resolution for torrent-backed streams.
- Native direct playback with `MediaPlayerElement` and platform transport controls.
- A direct-URL playback lab with a known public test asset.
- Controller-oriented XY focus, visible platform focus, Back navigation, and focus restoration.
- Full-screen TV layout with a compact Search button, dedicated Discover search, controller keyboard, and optional Windows voice recognition.
- Larger Home shelf cards with rounded 2:3 artwork, titles underneath, a white focus border and 3% zoom, and year/rating/runtime metadata on focus when available. Settings can disable focus animation.
- Continue Watching appears above popular titles after catalog playback, with progress bars and time remaining. Progress saves every 15 seconds and on leaving playback; choosing a fresh source resumes the saved movie or episode when seekable. Finished titles (95% watched or playback ended) leave the shelf. History is local, bounded to twelve titles, and stores no stream URLs; playback-lab streams are excluded.
- Home/Discover/Library/Add-ons navigation, with Playback Lab, Server, Diagnostics, and Settings grouped under Developer / Advanced. Catalog counts and technical server information stay in those tools.
- Full-window page surfaces with responsive TV-safe content insets, scrollable navigation/content, and shelves sized to show roughly 20% of the next card. Headers and search actions reflow on smaller effective viewports, and details use the full content width when a separate poster would crowd the controls. Home has loading skeletons, empty/error recovery, and an offline playback-server reconnect notice.
- A small local favorites library.
- Bounded diagnostics for requests, playback startup, buffering, failures, lifecycle, and memory usage.
- Internet and private-network capabilities for later external-service testing.

## Deliberately not implemented

- Device-code/QR sign-in. Stremio Core exposes a separate link-service contract, but this prototype currently uses the established account API email/password flow and treats link-service UX as a separate follow-up.
- Torrent, NZB, archive processing, or transcoding on the console.
- A bundled third-party stream provider.
- Proxy/header rewriting, YouTube embedding, or external web playback.
- Store approval, age-rating answers, and policy review remain external release steps.

These omissions preserve the proposal's feasibility boundary.

## Build

Prerequisites:

- Visual Studio 2026 with the **WinUI application development** workload. In the Visual Studio Installer, select the optional **Universal Windows Platform tools** and **Windows 11 SDK (10.0.26100.0)** components.
- Windows SDK 10.0.26100.0 or newer (the project targets 10.0.26100.0).
- .NET 10 SDK.
- Visual Studio's Desktop development with C++ workload for Release/NativeAOT packaging.

This repository uses the modern SDK-style UWP project (`net10.0-windows10.0.26100.0` with `UseUwp=true`). Microsoft's [modern UWP setup guide](https://learn.microsoft.com/en-us/windows/uwp/dotnet-native/modernize-uwp-apps-with-dotnet) specifies Visual Studio 2026 for this project type. Visual Studio 2022 can build older UWP/.NET Native projects, but its [UWP tutorial](https://learn.microsoft.com/en-us/visualstudio/get-started/csharp/tutorial-uwp?view=vs-2022) does not establish support for this modern .NET 10 configuration. Use Visual Studio 2026 for the checked-in solution; do not recreate it from a legacy UWP template.

From a Developer PowerShell prompt:

```powershell
msbuild .\StremioXboxPrototype.sln /restore /p:Platform=x64 /p:Configuration=Debug
```

## Build a Microsoft Store update

Visual Studio may show the generic .NET Publish window for this SDK-style UWP
project. Azure, ClickOnce, Docker, and Folder profiles do not create a Store
package. Use the checked-in packaging script instead:

```powershell
.\tools\Build-StorePackage.ps1
```

Open and build the solution once in Visual Studio before the first script run so
NuGet dependencies are restored by the UWP-aware project system.

Before running it, increase the four-part `Identity Version` in
`src\StremioXboxPrototype\Package.appxmanifest`. The version must be higher than
the package already in Partner Center, the first number must be at least 1, and
the fourth number must remain 0. The script builds Release/x64, creates a unique
folder under `src\StremioXboxPrototype\AppPackages`, and prints the `.msixupload`
or `.msix` file to upload in Partner Center.

The project is x64-only because current Xbox UWP development and submission no longer supports x86.

## Run on Windows

Open `StremioXboxPrototype.sln`, select `x64` and `Local Machine`, then run without the debugger for representative memory measurements. Debugger-attached runs do not enforce Xbox's normal app memory limit.

The solution includes separate `Xstremio (Local Machine)` and
`Xstremio (Xbox)` launch profiles. If local deployment reports a signing
certificate error, create and trust a current-user development certificate with:

```powershell
.\tools\Install-DevelopmentCertificate.ps1
```

The script preserves an existing PFX under `SigningTemp`, creates a certificate
whose subject matches the package publisher, and stores its generated password
only in the ignored `.csproj.user` file.

Hot Reload is disabled in the checked-in launch profile. UWP AppContainer launches can deny Visual Studio the process access requested by its Hot Reload session, while normal managed debugging and breakpoints continue to work. If Visual Studio had the solution open before this setting was added, stop debugging and reload the project once.

## Deploy to Xbox Dev Mode

1. Activate Dev Mode on the console and enable remote access in Dev Home.
2. Put the development PC and console on the same network.
3. Open the solution in Visual Studio.
4. Select `x64`, then choose `Remote Machine` as the target.
5. Enter the console IP shown by Dev Home and use Universal authentication when prompted.
6. Deploy and run once from Visual Studio.
7. Repeat measurements from a non-debug deployment.

The remote-debug address must be the **Xbox console IP shown in Dev Home**. It is
separate from the Stremio streaming-server address configured inside the app. The
launch profile currently targets `192.168.1.103`; update it if DHCP changes the
console address. If deployment reports `DEP6957` with `0x8007274D`, reopen the
Remote Connections dialog, select the Xbox again, and confirm Dev Home still has
remote access enabled before requesting a fresh pairing PIN.

For a Device Portal package, use Visual Studio's **Publish → Create App Packages** flow and create a sideload package signed by a certificate trusted on the console. The package identity is tied to the existing Partner Center product; do not change it without creating a new Store product. Store artwork lives in [store-assets](store-assets/), with artwork sources and legacy listing drafts in separate subfolders. See the [repository layout](docs/ARCHITECTURE.md#repository-layout) for app assets and QA captures.

A Debug MSIX can be produced without NativeAOT. Release packaging enables NativeAOT and therefore requires the C++ linker workload.

## Xbox release gate

The checked-in package is configured for Xbox Dev Mode deployment: it is x64, controller-first, has internet/private-network capabilities, uses the full display with internal content spacing, and exposes platform transport controls. The player also supports **B** to return and **X** to mute or unmute audio.

Before distribution beyond Dev Mode, complete the age-rating questionnaire, Store policy review, privacy/support listing links, and every item in [docs/validation.md](docs/validation.md) on the supported Xbox hardware tiers. The app must not be described as Store-ready until those external release requirements are complete.

## Exercise the prototype

The Home and Discover screens work without account credentials. Playback can be tested in two ways:

1. Open **Playback lab** and play the prefilled Big Buck Bunny URL, or provide another direct HTTP(S) media URL.
2. Open **Add-ons**, enter one HTTPS Stremio add-on manifest URL per line, save, open a catalog title, and choose **Find streams**.

The prototype never executes add-on code. It sends native-direct HTTP(S) URLs straight to the Xbox player. Torrent-backed streams can be played through an explicitly configured external Stremio Service reachable from the Xbox; the app does not run a torrent engine on the console. Archives, proxy-header streams, and external pages remain classified but unavailable.

### Connect the streaming server

Open **Server** under **Developer / Advanced** in the left navigation. The default address is the tailnet Stremio service at `https://stremio.tail2b8f8b.ts.net/` (HTTPS only; plain HTTP is refused), so the console must be able to reach that Tailscale host. The app checks it on startup using Stremio's `/settings` endpoint; detailed status stays on the Server screen. Home shows a friendly reconnect notice only when disconnected or unreachable. **Connect and save** validates the response and remembers a changed address; **Disconnect server** disables server playback until you reconnect. A failed connection test preserves the previously saved address. Existing installs using the previous local, Render, or `192.168.1.103:32768` defaults migrate automatically; custom addresses and explicit disconnection are preserved.

### Deploy the Render Stremio service

The repository includes [`render.yaml`](render.yaml), which provisions the official `stremio/server` Docker image as a Render web service named `watchstream-stremio-server` in Singapore. In Render, create a new Blueprint from this repository and apply the Blueprint. The resulting URL should be `https://watchstream-stremio-server.onrender.com/`; verify `/settings` reports a Stremio server version before using torrent-backed playback. Render terminates HTTPS at its public edge, so the container's optional direct HTTPS certificate request may log `Could not get a valid HTTPS certificate`; this does not affect the app because it uses Render's `https://…onrender.com` URL over the server's HTTP API. The free Render plan may spin down when idle and has ephemeral storage, so a paid instance with persistent storage is recommended for reliable long-running torrent sessions.

Keep the local server running and the Xbox on the same network. A streaming server supplies playback, while **Add-ons** or account synchronization supplies stream providers. Opening a title loads sources automatically after configuring providers; select a source to play it. Native direct streams also work when the server is unavailable.

## Validation

Use [docs/validation.md](docs/validation.md) to record comparable Edge and prototype results on each console tier. Do not treat a desktop build or debugger-attached console run as evidence that the Xbox resource limit is satisfied.
