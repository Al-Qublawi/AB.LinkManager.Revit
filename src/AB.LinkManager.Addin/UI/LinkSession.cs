using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AB.LinkManager.Addin.Acc;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Addin.Revit;
using AB.LinkManager.Core;
using AB.LinkManager.Core.Acc;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// Everything the three tabs share for one host model: the model, its links, the ACC client and the
    /// window's busy/status handling. Created by the window, handed to each tab.
    /// </summary>
    internal sealed class LinkSession : IDisposable
    {
        private readonly LinkManagerWindow _window;

        public LinkSession(LinkManagerWindow window, UIApplication uiapp, Document doc)
        {
            _window = window;
            UiApp = uiapp;
            Doc = doc;
            Acc = new AccClient(AutodeskSession.GetAccessToken, "AB-LinkManager/" + App.Version, AutodeskSession.Forget);
        }

        public UIApplication UiApp { get; }
        public Document Doc { get; }
        public AccClient Acc { get; }
        public LinkManagerWindow Window => _window;

        public HostModel Host { get; private set; } = new HostModel();
        public IReadOnlyList<LinkInfo> Links { get; private set; } = new List<LinkInfo>();

        /// <summary>The ACC project the host model lives in; null for a local model or before it is found.</summary>
        public AccProject HostProject { get; private set; }

        /// <summary>Raised on the window thread after Links has been re-read.</summary>
        public event Action LinksChanged;

        /// <summary>Re-reads the host model and its links (through RevitTask).</summary>
        public async Task RefreshAsync()
        {
            EnsureDocument();
            var read = await RevitTask.Run(app => new { Host = HostModel.Read(Doc), Links = LinkCatalog.Read(Doc) });
            Host = read.Host;
            Links = read.Links;
            LinksChanged?.Invoke();
        }

        /// <summary>Finds the host's ACC project by name, once. Null when the host is not a cloud model.</summary>
        public async Task<AccProject> FindHostProjectAsync()
        {
            if (HostProject != null || string.IsNullOrEmpty(Host.CloudProjectName)) return HostProject;
            HostProject = await Acc.FindProjectByNameAsync(Host.CloudProjectName);
            return HostProject;
        }

        /// <summary>
        /// The existing link of this model, or null. Cloud links compare by model GUID (exact even when
        /// two models share a name); links without a cloud identity (local or server paths) by name.
        /// </summary>
        public LinkInfo FindLink(string projectGuid, string modelGuid, string name)
        {
            return Links.FirstOrDefault(l => l.IsCloudModel(projectGuid, modelGuid))
                ?? Links.FirstOrDefault(l => string.IsNullOrEmpty(l.ModelGuid) && ModelNames.Same(l.Name, name));
        }

        /// <summary>
        /// Why <paramref name="model"/> cannot be linked into - or reloaded into a link of - this host; null
        /// when it can. The ONE rule the Link tab, the Reload From dialog and its matching all use.
        ///
        /// Each refusal prevents a real failure, the last two a long freeze: when Revit is asked for a cloud
        /// model it cannot open (the host itself, or a copy whose original is out of reach), its cloud service
        /// answers 403 and Revit then searches the whole ACC project folder by folder on its main thread before
        /// giving up - 6 minutes on a real project (seen live, 2026-10-06).
        /// </summary>
        public string WhyNotLinkable(AccModel model)
        {
            if (!model.IsCloudModel) return "Uploaded file - not a Revit cloud model";
            if (IsHostModel(model.ModelGuid)) return "This is the model you are linking into";
            if (Host.RevitVersion > 0 && model.RevitVersion > Host.RevitVersion) return "Saved in Revit " + model.RevitVersion + " - newer than this Revit";
            if (HostProject != null && model.Project?.Id == HostProject.Id && !string.IsNullOrEmpty(Host.CloudProjectGuid)
                && !string.Equals(model.ProjectGuid, Host.CloudProjectGuid, StringComparison.OrdinalIgnoreCase))
                return "Copied from another project - link the original instead";
            return null;
        }

        public bool IsHostModel(string modelGuid) =>
            !string.IsNullOrEmpty(Host.CloudModelGuid) && string.Equals(modelGuid, Host.CloudModelGuid, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Links models into the host in one Revit call (one Undo), then re-reads the links.
        /// <paramref name="onProgress"/> runs on the window thread before and after each model.
        /// Call inside RunAsync(..., stoppable: true) so the Stop button works.
        /// </summary>
        public async Task LinkAsync(IList<LinkRequest> requests, LinkOptions options, Action<LinkRequest> onProgress)
        {
            EnsureDocument();
            HostModel host = Host;
            await RevitTask.Run(app => LinkCreator.Link(Doc, host, requests, options,
                request => { onProgress(request); UiPump.Flush(); },
                () => StopRequested));
            await RefreshAsync();
        }

        /// <summary>The workset each model would get under these options; empty = the active workset.</summary>
        public string WorksetFor(LinkOptions options, string modelName, string folderName, string projectName)
        {
            if (!Host.IsWorkshared) return string.Empty;
            switch (options.WorksetMode)
            {
                case WorksetMode.Named: return WorksetNames.Sanitize(options.WorksetName);
                case WorksetMode.Pattern: return new WorksetPattern(options.WorksetPattern).Apply(modelName, folderName, projectName);
                default: return string.Empty;
            }
        }

        /// <summary>Runs a step with the window busy, its status shown and any error reported - never thrown.</summary>
        public Task RunAsync(string status, Func<Task> work, bool stoppable = false, string stopLabel = null) => _window.RunAsync(status, work, stoppable, stopLabel);

        public bool StopRequested => _window.StopRequested;

        public void SetStatus(string text, bool problem = false) => _window.SetStatus(text, problem);

        /// <summary>The host must still be open - the user may have closed it while the window stayed up.</summary>
        public void EnsureDocument()
        {
            if (Doc == null || !Doc.IsValidObject)
                throw new InvalidOperationException("The model this window was opened for has been closed. Close this window and open it again.");
        }

        public void Dispose() => Acc.Dispose();
    }
}
