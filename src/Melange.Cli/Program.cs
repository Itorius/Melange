using System.Reflection;

var version = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

if (args is ["--version"])
{
    Console.WriteLine(version);
    return 0;
}

Console.Error.WriteLine($"melange-cli {version}");
Console.Error.WriteLine("No commands are available yet.");
return 1;
