# Third-party licences

Texts for what Melange ships with but whose packages do not contain a licence file. A published copy of the app has them in
its `licenses` folder, together with the files of the packages that do have one (.NET, SkiaSharp, HarfBuzzSharp, ANGLE,
CommunityToolkit) and the licence of the Lucide icons. The `AddLicenses` target in `Melange.App.csproj` puts them there.

| File | Covers | Licence |
|---|---|---|
| `Avalonia.txt` | Avalonia | MIT |
| `Dock.txt` | Dock.Avalonia and the other Dock packages | MIT |
| `Inter.txt` | The Inter font, in Avalonia.Fonts.Inter | SIL Open Font License 1.1 |
| `MicroCom.txt` | MicroCom.Runtime | MIT |
| `ModelContextProtocol.txt` | ModelContextProtocol.Core | Apache-2.0, older parts MIT |
| `SharpCompress.txt` | SharpCompress | MIT |
| `Tmds.DBus.txt` | Tmds.DBus.Protocol | MIT |
| `Velopack.txt` | Velopack, its installer and updater | MIT |

The `Microsoft.Extensions` and `System` packages are parts of .NET and have its licence (`dotnet`).

A new package without a licence file needs a text here; `LicenseTests` fails without one.
