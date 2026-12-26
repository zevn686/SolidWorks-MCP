using System.IO.Compression;
using SolidWorks.Interop.sldworks;

namespace SolidWorksMcp;

internal sealed partial class SolidWorksSession
{
    public object PackDesign(PackDesignRequest request)
    {
        var assembly = WorkspaceDocument(request.Assembly, ".SLDASM");
        var drawings = request.Drawings.Select(path => WorkspaceDocument(path, ".SLDDRW")).ToArray();
        var pdfs = (request.Pdfs ?? []).Select(path => WorkspaceDocument(path, ".PDF")).ToArray();
        var app = Attach();
        var graph = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var toScan = new Queue<string>(new[] { assembly }.Concat(drawings));
        while (toScan.TryDequeue(out var source))
        {
            if (graph.ContainsKey(source)) continue;
            var references = SavedReferences(app, source).Select(ModelPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            graph.Add(source, references);
            foreach (string reference in references) toScan.Enqueue(reference);
        }
        RequireDesign(graph[assembly].Length > 0, "No saved assembly references found.");
        var files = graph.Keys.Concat(pdfs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        RequireDesign(files.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == files.Length,
            "The package contains different source documents with the same file name.");

        string folder = DesignFolder(request.Name);
        string contents = Directory.CreateDirectory(Path.Combine(folder, "SOLIDWORKS")).FullName;
        string caseId = Path.GetFileName(folder)[^8..];
        // The application resolves open model documents by leaf name. Distinct copy names
        // isolate the package from an original document that happens to remain open.
        var copies = files.ToDictionary(path => path, path => Path.Combine(contents,
            graph.ContainsKey(path) ? caseId + "-" + Path.GetFileName(path) : Path.GetFileName(path)), StringComparer.OrdinalIgnoreCase);
        foreach (var (source, target) in copies)
            File.Copy(source, target);

        foreach (var (source, references) in graph)
        {
            string target = copies[source];
            foreach (var reference in references)
                RequireDesign(app.ReplaceReferencedDocument(target, reference, copies[reference]),
                    $"Could not relink {Path.GetFileName(target)} to {Path.GetFileName(reference)}.");
            var actual = SavedReferences(app, target).Select(path => Path.GetFullPath(path, contents)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            RequireDesign(actual.SetEquals(references.Select(reference => copies[reference])),
                $"Packaged references do not resolve inside the case: {Path.GetFileName(target)}. Saved: {string.Join(", ", actual)}");
        }

        string archive = Path.Combine(folder, request.Name + ".zip");
        ZipFile.CreateFromDirectory(contents, archive, CompressionLevel.Optimal, includeBaseDirectory: false);
        return new { archive, contents, assembly = copies[assembly], drawings = drawings.Select(path => copies[path]).ToArray(),
            pdfs = pdfs.Select(path => copies[path]).ToArray(), models = graph.Keys.Where(path => !drawings.Contains(path))
                .Select(path => copies[path]).ToArray() };
    }

    private static string[] SavedReferences(ISldWorks app, string path)
    {
        var pairs = app.GetDocumentDependencies2(path, false, false, false) as string[] ?? [];
        RequireDesign(pairs.Length % 2 == 0, "Could not read saved reference pairs for " + Path.GetFileName(path));
        return pairs.Where((_, index) => index % 2 == 1).ToArray();
    }
}
