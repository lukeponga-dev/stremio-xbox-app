# Documentation map

Use this map to choose which existing Markdown files to read and update. Confirm each claim against the current code; the map is an index, not a source of truth.

## Project entry points

| Document | Update when the code changes |
| --- | --- |
| `README.md` | Implemented features, deliberate omissions, build prerequisites, Store packaging, local and Xbox deployment, playback-server setup, and the validation pointer |
| `PRIVACY.md` | Data the app collects, stores locally, sends to Stremio, add-ons, or the streaming server, and data it does not retain |
| `gateway/README.md` | Gateway endpoints, CLI commands, tests, Docker steps, and references to app clients. Also keep the notice about whether the app uses the gateway accurate |

## `docs/`

| Document | Update when the code changes |
| --- | --- |
| `docs/ARCHITECTURE.md` | Repository layout, runtime composition, service boundaries, content flow, navigation, platform targets, and JSON serialization |
| `docs/ADDONS.md` | Add-ons screen structure, manifest import, metadata loading, account sync, provider cards, copy, and removal |
| `docs/DEVELOPMENT.md` | Prerequisites, build commands, test harness commands, Xbox deployment, Store package workflow, and tool scripts |
| `docs/intro.md` | Source map of main files and the operator steps for editing, testing, and the next Store release |
| `docs/upstream-stremio.md` | How this app uses Stremio add-on, account, and stream contracts, and the boundary with upstream projects |
| `docs/validation.md` | Only to note that a later code, build, packaging, signing, or portal change makes a recorded result stale, including local build, package, signing, Device Portal, and hardware results. Do not fill in new pass results from reading code |
| `docs/design-qa.md` | Note that a later UI change makes a recorded visual review stale, or that a later build or packaging change makes a recorded build or signing result stale. Do not mark a visual, functional, build, or signing check passed from code, a local build, or a desktop run. A visual check needs a rendered capture |
| `docs/publishchanges.md` | Store update steps: version rules, package identity, packaging, and Partner Center upload |
| `docs/release-notes-*.md` | A specific published version. Leave old notes as written unless the user asks for release documentation |

## Code to read for common claims

| Claim area | Read |
| --- | --- |
| Startup, styles, lifecycle | `src/StremioXboxPrototype/App.xaml`, `App.xaml.cs` |
| Home, Discover, Library, Add-ons, settings | `MainPage.xaml`, `MainPage.xaml.cs`, `ShellPage.xaml.cs` |
| Title details and stream choice | `DetailsPage.xaml`, `DetailsPage.xaml.cs` |
| Playback | `PlayerPage.xaml`, `PlayerPage.xaml.cs` |
| Add-on protocol | `Services/StremioAddonClient.cs`, `Models/` |
| Account and add-on sync | `Services/StremioAccountClient.cs`, `Services/AccountAddonSync.cs`, `Services/AccountLibrarySync.cs` |
| Streaming server | `Services/StremioStreamingServiceClient.cs`, `Services/PrototypeSettings.cs` |
| Stream choice and classification | `Services/StreamResolver.cs`, `Services/StreamQueries.cs`, `Services/StreamQuality.cs`, `Services/StreamPlaybackOrder.cs` |
| Package identity and capabilities | `src/StremioXboxPrototype/Package.appxmanifest`, `StremioXboxPrototype.csproj` |
| Build, package, and project checks | `tools/*.ps1`, `.github/workflows/validate.yml` |
| Portable tests | `tests/` |
| Signed playback gateway | `gateway/server.mjs`, `gateway/manage.mjs`, `gateway/server.test.mjs`, `gateway/package.json`, `gateway/Dockerfile`, `gateway/docker-compose.yml` |
