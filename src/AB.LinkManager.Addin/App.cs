using System;
using System.IO;
using System.Windows.Media.Imaging;
using ABAdvTools;
using ABAdvTools.Revit;
using AB.LinkManager.Addin.Commands;
using AB.LinkManager.Addin.Infrastructure;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin
{
    /// <summary>
    /// AB Link Manager - link ACC cloud models in batches, manage existing links (reload, Reload From
    /// ACC, unload, workset, pin) and keep link sets as presets.
    ///
    /// Startup adds one button to the AB Adv Tools tab and prepares the ExternalEvent the window uses
    /// (RevitTask). Nothing else runs until the button is pressed; the add-in watches no events.
    ///
    /// Based on BIM Link Manager by Zhequan Zhang (MIT) - see LICENSE.
    /// </summary>
    public sealed class App : IExternalApplication
    {
        public const string ProductName = "AB Link Manager";
        public const string Tagline = "Batch-link ACC models, reload them from ACC, and manage every link in one place.";
        public const string GitHubRepository = "AB.LinkManager.Revit";
        public const string OriginalAuthor = "Zhequan Zhang";
        public const string OriginalRepository = "https://github.com/QuanZ827/bimlinkmanager";
        private const string PanelName = "Links";

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                Log.Info("Starting " + ProductName + " " + Version + " in Revit " + application.ControlledApplication.VersionNumber + ".");
                RevitTask.Initialize();
                Acc.AutodeskSession.Initialize();

                try { RevitAdvTools.Initialize(application, Product); }
                catch (Exception ex) { Log.Warn("AB Adv Tools initialisation failed: " + ex.Message); }

                RibbonPanel panel = RevitAdvTools.GetToolPanel(application, PanelName);
                var button = new PushButtonData("ABLinkManager_Open", "Link" + Environment.NewLine + "Manager",
                    typeof(App).Assembly.Location, typeof(OpenLinkManagerCommand).FullName)
                {
                    ToolTip = "Link ACC models in batches and manage the links in this model.",
                    LongDescription =
                        "Browse your ACC projects and link many cloud models at once, each on its own workset from a naming pattern you choose. " +
                        "Reload, unload or re-point existing links - several at once - with Reload From ACC, and save link sets as presets " +
                        "to apply to other models." + Environment.NewLine + Environment.NewLine +
                        "Based on BIM Link Manager by " + OriginalAuthor + ".",
                    LargeImage = Icon("links_32.png"),
                    Image = Icon("links_16.png"),
                    AvailabilityClassName = typeof(ProjectAvailability).FullName
                };
                panel.AddItem(button);
            }
            catch (Exception ex)
            {
                // Never stop Revit loading because of an add-in.
                Log.Error(ProductName + " failed to start.", ex);
            }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                RevitTask.Shutdown();
                RevitAdvTools.Shutdown(application);
            }
            catch (Exception ex) { Log.Error("Shutdown failed.", ex); }
            return Result.Succeeded;
        }

        internal static string Version => AdvToolsProduct.VersionOf(typeof(App).Assembly);

        /// <summary>Both authors, as shown in the window and in About.</summary>
        internal static string Credits =>
            "© 2026 " + OriginalAuthor + " (BIM Link Manager)  ·  © 2026 " + AdvToolsBrand.Author + " (AB Link Manager)  ·  MIT License";

        private static AdvToolsProduct Product
        {
            get
            {
                var product = new AdvToolsProduct("LinkManager", ProductName, Tagline, AdvToolsHost.Revit, GitHubRepository, typeof(App).Assembly)
                {
                    Details = () =>
                        "Based on BIM Link Manager by " + OriginalAuthor + " (" + OriginalRepository + "), MIT License." + Environment.NewLine +
                        "Fork and extensions by " + AdvToolsBrand.Author + "." + Environment.NewLine +
                        "Uses your own Autodesk sign-in in Revit to read ACC - no app registration, nothing stored." + Environment.NewLine +
                        "Settings and presets: " + UserSettings.Folder
                };
                product.AddAction("Open the log folder", () => AdvToolsBrand.OpenFolder(Log.Folder));
                product.AddAction("Open the presets folder", () => AdvToolsBrand.OpenFolder(UserSettings.PresetFolder));
                product.AddAction("Original project (" + OriginalAuthor + ")", () => AdvToolsBrand.OpenUrl(OriginalRepository));
                return product;
            }
        }

        internal static BitmapSource Icon(string name)
        {
            try
            {
                using (Stream stream = typeof(App).Assembly.GetManifestResourceStream("AB.LinkManager.Addin.Resources.Icons." + name))
                {
                    if (stream == null) return null;
                    var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    BitmapSource frame = decoder.Frames[0];
                    frame.Freeze();
                    return frame;
                }
            }
            catch { return null; }
        }
    }
}
