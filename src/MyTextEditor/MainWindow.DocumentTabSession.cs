using System.IO;
using MyTextEditor.Models;

namespace MyTextEditor;

public partial class MainWindow
{
    private DocumentTabSession CaptureDocumentTabSession(DocumentViewModel? activeDocument)
    {
        static List<string> GetFilePaths(IEnumerable<DocumentViewModel> documents) => documents
            .Select(document => document.FilePath)
            .OfType<string>()
            .Where(path => Path.IsPathFullyQualified(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DocumentTabSession
        {
            LeftPaths = GetFilePaths(LeftDocuments),
            RightPaths = GetFilePaths(RightDocuments),
            ActivePath = activeDocument?.FilePath
        };
    }

    internal async Task RestoreDocumentTabsAsync()
    {
        var session = _settings.DocumentTabs;
        var paths = session.LeftPaths.Concat(session.RightPaths)
            .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && File.Exists(path))
            .ToArray();
        if (paths.Length == 0) return;

        await OpenFilesAsync(paths);
        var rightPaths = session.RightPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rightDocuments = LeftDocuments.Where(document => rightPaths.Contains(document.FilePath!)).ToArray();
        if (rightDocuments.Length > 0 && rightDocuments.Length < LeftDocuments.Count)
        {
            SetDocumentSplit(true);
            foreach (var document in rightDocuments)
            {
                LeftDocuments.Remove(document);
                RightDocuments.Add(document);
            }
        }

        var active = Documents.FirstOrDefault(document => string.Equals(document.FilePath, session.ActivePath,
            StringComparison.OrdinalIgnoreCase)) ?? LeftDocuments.FirstOrDefault();
        if (active is not null)
        {
            SelectDocument(active);
            FocusCurrentDocumentAfterLayout();
        }
    }

    internal void EnsureStartupDocument()
    {
        if (Documents.Count == 0) NewDocument();
    }
}
