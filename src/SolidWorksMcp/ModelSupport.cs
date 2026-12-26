using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

internal static class ModelSupport
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Show(IModelDoc2 doc, string configuration)
    {
        if (doc.ConfigurationManager.ActiveConfiguration.Name != configuration)
            Check(doc.ShowConfiguration2(configuration), $"Could not activate {configuration} in {doc.GetTitle()}.");
        Check(doc.ForceRebuild3(false), $"Could not rebuild {doc.GetTitle()} in {configuration}.");
    }

    internal sealed record Hit(string[] Components, double VolumeMm3);
    internal static Hit[] Interferences(IModelDoc2 doc)
    {
        doc.ClearSelection2(true);
        var mgr = ((IAssemblyDoc)doc).InterferenceDetectionManager;
        var previous = (mgr.TreatCoincidenceAsInterference, mgr.IgnoreHiddenBodies, mgr.ShowIgnoredInterferences, mgr.UseTransform);
        try
        {
            mgr.TreatCoincidenceAsInterference = false;
            mgr.IgnoreHiddenBodies = false;
            mgr.ShowIgnoredInterferences = true;
            mgr.UseTransform = false;
            var hits = (mgr.GetInterferences() as object[] ?? []).Cast<IInterference>().Select(hit =>
                new Hit(((object[])hit.Components).Cast<IComponent2>().Select(c => c.Name2).ToArray(), hit.Volume*1e9)).ToArray();
            Check(mgr.GetInterferenceCount() == hits.Length, "Interference result count mismatch.");
            return hits;
        }
        finally
        {
            try
            {
                (mgr.TreatCoincidenceAsInterference, mgr.IgnoreHiddenBodies, mgr.ShowIgnoredInterferences, mgr.UseTransform) = previous;
            }
            finally { mgr.Done(); }
        }
    }

}
