using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Orbit.Desktop.Tests")]

namespace Orbit.Desktop.Services.Files;

/// <summary>A file operation that couldn't be done. The message is written to be shown to the user as it is.</summary>
public sealed class FileOperationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What to do when a copied or moved item's name is already taken in the destination folder.</summary>
public enum ConflictChoice
{
    /// <summary>The item that's there goes to the Recycle Bin / Trash (undo brings it back) and this one takes its place.</summary>
    Replace,
    /// <summary>This one arrives as "name (2).ext".</summary>
    KeepBoth,
    /// <summary>This one isn't copied or moved.</summary>
    Skip,
}
