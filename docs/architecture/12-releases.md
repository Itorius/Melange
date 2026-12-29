# 12 Installer and updates

Melange is packed for Windows with [Velopack](https://velopack.io) (MIT): one setup file that needs no
administrator rights and brings .NET along, and updates that an installed copy fetches itself.

## Making a release

```sh
pwsh build/pack.ps1 -Version 0.2.0
```

This publishes the app self-contained for x64 and writes to `artifacts/releases`:

| File | Use |
|---|---|
| `MelangeApp-win-Setup.exe` | The installer, for people |
| `MelangeApp-win-Portable.zip` | Melange without installing |
| `MelangeApp-<version>-full.nupkg`, `-delta.nupkg`, `releases.win.json` | What installed copies read and download |

It runs on Windows (also as `powershell -ExecutionPolicy Bypass -File build/pack.ps1 …`), and on Linux with
PowerShell and `zstd` installed, so releases do not depend on GitHub Actions.

A delta holds only what changed since the previous version (under 1 MB instead of 50). It is made when the
previous version's files are in the output folder. Fetch them first when they are not, then pack, then publish:

```sh
dotnet vpk download github --repoUrl https://github.com/Itorius/Melange --outputDir artifacts/releases --channel win --token <GitHub token>
dotnet vpk upload github --repoUrl https://github.com/Itorius/Melange --outputDir artifacts/releases --channel win --tag v0.2.0 --releaseName "Melange 0.2.0" --publish --token <GitHub token>
```

`vpk` is a local tool (`.config/dotnet-tools.json`, `dotnet tool restore`). Its version and the `Velopack` package's stay the same.

## Where updates come from

`UpdateUrl` in `Melange.App.csproj` is built into the app. It is a GitHub repository whose releases hold the files
above, or any other address or folder with them.

It is Melange's own repository, which is private (owner decision, December 2026). So each installed copy needs a
GitHub token, entered in Settings > Updates: a fine-grained one for this repository only, with read-only access to
Contents. That lets its holder read the source too, so this suits the owner's computers, not a public release. The token is
kept in the settings encrypted with the Windows account (`SecretProtection`). When GitHub refuses it, as after it
expired, Melange says so at start. Uploading a release needs another token, with write access to Contents.

A copy keeps the address it was built with: moving the releases needs one more release at the old address.

To try an update locally, serve a folder and build both versions for it:

```sh
pwsh build/pack.ps1 -Version 0.1.0 -UpdateUrl http://127.0.0.1:8123 -OutputDir artifacts/try
# Install artifacts/try/MelangeApp-win-Setup.exe, then:
pwsh build/pack.ps1 -Version 0.2.0 -UpdateUrl http://127.0.0.1:8123 -OutputDir artifacts/try
python -m http.server 8123 --bind 127.0.0.1 --directory artifacts/try
```

## In the app

- `Program.Main` runs `VelopackApp` before anything else: the installer and updater start Melange with their own arguments.
- At start, and with Help > Check for updates, `UpdatesViewModel` looks for a newer version and downloads it in the
  background. A notification then offers a restart; without one, the update is installed the next time Melange starts.
  Settings > Updates shows the version and what is going on, and turns looking at start off.
- A restart asks about unsaved changes first and opens the project again.
- A restart is refused while LTspice is being installed from the settings: Melange would not notice its end.
- Installing closes every running Melange without asking. So a restart is refused while another copy is open, and an
  update is not installed at start then either (`RunningCopies`).
- Only a copy from the installer or the portable zip updates itself. One run from source says in the settings that it does not.
- The app is installed in `%LOCALAPPDATA%\MelangeApp`. Removing it deletes that folder, so its id is not `Melange`:
  `%LOCALAPPDATA%\Melange` holds the autosaves (`AppFolders`).

## Examples

The build copies `samples/` to `examples` next to the program, so the installer and the portable zip have them. An
update replaces that folder, so *File > Open example* and the start page open a copy in `Melange Examples` in the
user's documents (`ExampleProjects`). A copy that is there is opened as it is: an update does not change it, and
deleting its folder brings the original back. The LTspice schematic is not copied, as an import only reads it.

A new example needs a line in `ExampleProjects.All`; a test fails without it.

## Not done

- **Signing.** Without a code-signing certificate, Windows SmartScreen warns when the installer is first run
  (More info > Run anyway). `vpk pack` signs with `--signTemplate` once there is one.
- **macOS and Linux** packages.
