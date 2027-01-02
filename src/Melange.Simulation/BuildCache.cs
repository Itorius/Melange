using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Melange.Core;

namespace Melange.Simulation;

/// <summary>A mistake that a compiler found.</summary>
/// <param name="File">The file it is in, by its name in the source; null when the compiler does not say.</param>
/// <param name="Line">The line, from 1; 0 when the compiler does not say.</param>
/// <param name="Message">What is wrong.</param>
public sealed record CompilerError(string? File, int Line, string Message)
{
    public override string ToString() => File is null ? Message : $"{File}:{Line.ToString(CultureInfo.InvariantCulture)}: {Message}";
}

/// <summary>What compiling gave.</summary>
/// <param name="Path">What was made; null when there is nothing.</param>
/// <param name="Errors">Why not.</param>
public sealed record CompilerBuild(string? Path, IReadOnlyList<CompilerError> Errors)
{
    public static CompilerBuild Failed(string message) => new(null, [new CompilerError(null, 0, message)]);
}

/// <summary>
/// What was compiled from sources, in a folder of this user and never in a project: who sends a project must not be able to put native code there.
/// A source is compiled again when it or the compiler changes.
/// </summary>
/// <param name="folder">The folder.</param>
/// <param name="extension">Ends the names of what is compiled.</param>
internal sealed class BuildCache(string folder, string extension)
{
    private static readonly TimeSpan KeptUnused = TimeSpan.FromDays(60);

    /// <summary>What the compiler has to write, in the folder it works in.</summary>
    public string Output { get; } = "output" + extension;

    /// <summary>The compiled form of some files, made now when there is none yet.</summary>
    /// <param name="files">The files.</param>
    /// <param name="compiler">The compiler, which is another one after an update.</param>
    /// <param name="settings">What else the result depends on.</param>
    /// <param name="onCompile">Told when it really has to compile.</param>
    /// <param name="compile">Compiles the files, which are in the folder it gets, to <see cref="Output"/>; gives what is wrong.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task<CompilerBuild> GetAsync(IReadOnlyList<CodeFile> files, string compiler, string settings, Func<ValueTask>? onCompile, Func<string, Task<IReadOnlyList<CompilerError>>> compile, CancellationToken cancellationToken)
    {
        var built = Path.Combine(folder, KeyOf(files, compiler, settings) + extension);
        if (File.Exists(built))
        {
            File.SetLastWriteTimeUtc(built, DateTime.UtcNow);
            return new CompilerBuild(built, []);
        }

        if (onCompile is not null)
        {
            await onCompile().ConfigureAwait(false);
        }

        Directory.CreateDirectory(folder);
        CleanUp();
        var work = Directory.CreateDirectory(Path.Combine(folder, $"build-{Guid.NewGuid():N}")).FullName;
        try
        {
            foreach (var file in files)
            {
                var path = Path.Combine(work, file.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, file.Text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            }

            var errors = await compile(work).ConfigureAwait(false);
            if (errors.Count > 0)
            {
                return new CompilerBuild(null, errors);
            }

            File.Move(Path.Combine(work, Output), built, overwrite: true);
            return new CompilerBuild(built, []);
        }
        finally
        {
            Delete(work);
        }
    }

    private static string KeyOf(IEnumerable<CodeFile> files, string compiler, string settings)
    {
        var info = new FileInfo(compiler);
        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{settings} {info.Length} {info.LastWriteTimeUtc.Ticks} {RuntimeInformation.ProcessArchitecture}\n");
        foreach (var file in files)
        {
            text.Append(CultureInfo.InvariantCulture, $"{file.Name.Length} {file.Name} {file.Text.Length} {file.Text}\n");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Deletes what no run has used for long, and what a compiler that was killed left.</summary>
    private void CleanUp()
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*" + extension).Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > KeptUnused).ToList())
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The next time.
            }
        }

        foreach (var left in Directory.EnumerateDirectories(folder, "build-*").Where(d => DateTime.UtcNow - Directory.GetCreationTimeUtc(d) > TimeSpan.FromDays(1)).ToList())
        {
            Delete(left);
        }
    }

    private static void Delete(string work)
    {
        try
        {
            Directory.Delete(work, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // CleanUp does it later.
        }
    }
}
