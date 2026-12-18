using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MyTextEditor.Services;

// An isolated profile must never forward test files to the regular desktop session.
internal static class EditorData
{
    private static readonly string DefaultRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyTextEditor");

    internal static string Root { get; } =
        Environment.GetEnvironmentVariable("OMNIEDIT_DATA_DIR") is { } path && !string.IsNullOrWhiteSpace(path)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
            : DefaultRoot;

    internal static string? InstanceName => string.Equals(Root, DefaultRoot, StringComparison.OrdinalIgnoreCase)
        ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Root.ToUpperInvariant())))[..24];
}
