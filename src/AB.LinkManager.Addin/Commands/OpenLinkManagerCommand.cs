using System;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Addin.UI;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin.Commands
{
    /// <summary>
    /// Opens the Link Manager window for the active model.
    ///
    /// The window is MODELESS (Show, not ShowDialog): a modal window would hold Revit's main thread,
    /// Revit would never service the ExternalEvent the window uses, and every action would hang. That
    /// was the long-standing "batch hangs" bug in BIM Link Manager 1.0.x.
    ///
    /// One window at a time: pressing the button again brings it to the front, or - when another model
    /// is now active - closes it and opens one for that model.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class OpenLinkManagerCommand : IExternalCommand
    {
        private static LinkManagerWindow _window;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication uiapp = commandData.Application;
                Document doc = uiapp.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument)
                {
                    TaskDialog.Show(App.ProductName, "Open a project model first - links are managed in projects, not families.");
                    return Result.Cancelled;
                }

                if (_window != null && _window.IsLoaded)
                {
                    if (_window.IsFor(doc))
                    {
                        _window.BringToFront();
                        return Result.Succeeded;
                    }
                    if (!_window.TryClose()) return Result.Cancelled; // busy with the other model
                }

                _window = new LinkManagerWindow(uiapp, doc);
                _window.Closed += (s, e) => _window = null;
                try { new System.Windows.Interop.WindowInteropHelper(_window).Owner = uiapp.MainWindowHandle; }
                catch (Exception ex) { Log.Warn("Window owner not set: " + ex.Message); }
                _window.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Opening the window failed.", ex);
                TaskDialog.Show(App.ProductName, "The window could not open: " + ex.Message + Environment.NewLine + Environment.NewLine + "Details are in the log: " + Log.Folder);
                return Result.Failed;
            }
        }
    }

    /// <summary>Button available in project documents only (not in families or with nothing open).</summary>
    public sealed class ProjectAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
        {
            try
            {
                Document doc = applicationData?.ActiveUIDocument?.Document;
                return doc != null && !doc.IsFamilyDocument;
            }
            catch { return false; }
        }
    }
}
