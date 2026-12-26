using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

internal sealed partial class SolidWorksSession(string workspace)
{
    private const string ProgId = "SldWorks.Application";
    private const int ObjectUnavailable = unchecked((int)0x800401E3);

    private static int SaveNewDocument(IModelDoc2 document, string path)
    {
        int errors = 0, warnings = 0;
        var saved = document.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
            (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings);
        if (!saved || errors != 0 || !File.Exists(path) || new FileInfo(path).Length == 0
            || !string.Equals(document.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Could not verify the save (errors={errors}, warnings={warnings}).");
        return warnings;
    }

    private static IModelDoc2 ReopenDocument(ISldWorks application, string path, swDocumentTypes_e type, bool readOnly, out int warnings)
    {
        var options = swOpenDocOptions_e.swOpenDocOptions_Silent;
        if (type == swDocumentTypes_e.swDocASSEMBLY)
            options |= swOpenDocOptions_e.swOpenDocOptions_OverrideDefaultLoadLightweight;
        if (readOnly)
            options |= swOpenDocOptions_e.swOpenDocOptions_ReadOnly;
        int errors = 0;
        warnings = 0;
        var document = application.OpenDoc6(path, (int)type,
            (int)options, "", ref errors, ref warnings) as IModelDoc2;
        if (document is null || !string.Equals(document.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Could not reopen {path} (errors={errors}, {(swFileLoadError_e)errors}, warnings={warnings}).");
        if (errors != 0 || document.GetType() != (int)type || document.IsOpenedReadOnly() != readOnly)
        {
            CloseOwnedDocument(application, document);
            throw new InvalidOperationException($"Could not reopen the document in the requested mode (errors={errors}, warnings={warnings}).");
        }
        return document;
    }

    private static ISldWorks Attach()
    {
        var app = Connect();
        Compatibility.RequireMatch(app.RevisionNumber());
        return app;
    }

    private static ISldWorks Connect()
    {
        if (System.Environment.GetEnvironmentVariable("SW_MCP_PID") is { Length: > 0 } requested)
        {
            if (!int.TryParse(requested,out var pid) || pid <= 0)
                throw new InvalidOperationException("Invalid SW_MCP_PID.");
            return FindRunningProcessObject(pid)
                ?? throw new InvalidOperationException($"SOLIDWORKS PID {pid} is not available in this session.");
        }
        using var current = Process.GetCurrentProcess();
        var ids = new List<int>();
        foreach (var p in Process.GetProcessesByName("SLDWORKS"))
            using (p) { if (p.SessionId == current.SessionId) ids.Add(p.Id); }
        if (ids.Count > 1)
            throw new InvalidOperationException("Multiple sessions. Set SW_MCP_PID to the intended SOLIDWORKS process.");
        var appType = Type.GetTypeFromProgID(ProgId)
            ?? throw new InvalidOperationException("The SOLIDWORKS COM application is not registered on this computer.");
        var classId = appType.GUID;
        var result = GetActiveObject(in classId, 0, out var runningObject);
        if (result == ObjectUnavailable)
            runningObject = FindRunningProcessObject();
        else
            Marshal.ThrowExceptionForHR(result);

        return runningObject as ISldWorks
            ?? throw new InvalidOperationException("No running SOLIDWORKS COM instance is reachable. Open SOLIDWORKS in the same Windows session and at the same privilege level as this server.");
    }

    private static ISldWorks? FindRunningProcessObject(int? requestedPid = null)
    {
        // SOLIDWORKS can publish a process-specific ROT entry without a class-wide entry.
        using var currentProcess = Process.GetCurrentProcess();
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcessesByName("SLDWORKS"))
        {
            using (process)
            {
                if (process.SessionId == currentProcess.SessionId && (requestedPid == null || process.Id == requestedPid))
                    candidates.Add($"SolidWorks_PID_{process.Id}");
            }
        }

        if (candidates.Count == 0)
            return null;

        Marshal.ThrowExceptionForHR(CreateBindCtx(0, out var context));
        context.GetRunningObjectTable(out var table);
        if (table is null)
            return null;
        table.EnumRunning(out var enumerator);
        var entry = new IMoniker[1];
        ISldWorks? application = null;
        while (enumerator.Next(1, entry, 0) == 0)
        {
            string name;
            try
            {
                entry[0].GetDisplayName(context, null, out name);
            }
            catch (COMException)
            {
                continue;
            }

            if (!candidates.Contains(name) || table.GetObject(entry[0], out var value) != 0 || value is not ISldWorks match)
                continue;
            if (application is not null)
                throw new InvalidOperationException("Several SOLIDWORKS instances are accessible. Leave only the intended instance open for automation.");
            application = match;
        }
        return application;
    }

    private static void CloseOwnedDocument(ISldWorks application, IModelDoc2 document)
    {
        if (!OpenDocuments(application).Contains(document))
            return;

        var title = document.GetTitle();
        if (!TitleIdentifies(application, title, document))
            throw new InvalidOperationException($"Could not uniquely identify the owned document for cleanup: {title}");

        application.CloseDoc(title);
        if (OpenDocuments(application).Contains(document))
            throw new InvalidOperationException($"SOLIDWORKS did not close the owned document: {title}");
    }

    private static void RestoreOriginal(ISldWorks application, IModelDoc2? original, DocumentState? originalState)
    {
        if (original is null || originalState is null)
            return;

        if (!ReferenceEquals(application.IActiveDoc2, original))
        {
            if (!TitleIdentifies(application, originalState.Title, original))
                throw new InvalidOperationException("Could not uniquely identify the original document to restore it.");
            var errors = 0;
            application.ActivateDoc3(originalState.Title, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);
            if (errors != 0)
                throw new InvalidOperationException($"Could not restore the original active document (errors={errors}).");
        }

        var active = application.IActiveDoc2;
        if (!ReferenceEquals(active, original) || Describe(active) != originalState)
            throw new InvalidOperationException("Could not verify preservation of the original active document.");
    }

    private static bool TitleIdentifies(ISldWorks application, string title, IModelDoc2 expected)
    {
        var matches = OpenDocuments(application).Where(document =>
            string.Equals(document.GetTitle(), title, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 && ReferenceEquals(matches[0], expected);
    }

    private static IEnumerable<IModelDoc2> OpenDocuments(ISldWorks application) =>
        (application.GetDocuments() as object[] ?? []).OfType<IModelDoc2>();

    private static DocumentState? Describe(IModelDoc2? document) => document is null ? null : new(
        document.GetTitle(), document.GetPathName() ?? "", ((swDocumentTypes_e)document.GetType()).ToString(), document.GetSaveFlag());

    private sealed record DocumentState(string Title, string Path, string Type, bool HasUnsavedChanges);
    private sealed record TemplateState(string Path, bool Exists);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int GetActiveObject(in Guid classId, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? activeObject);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CreateBindCtx(int reserved, out IBindCtx context);
}
