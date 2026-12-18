namespace Melange.App.Commands;

/// <summary>A window whose controls run the commands of its <see cref="CommandRouter"/>.</summary>
public interface ICommandHost
{
    CommandRouter Commands { get; }
}
