using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using AB.LinkManager.Addin.Acc;
using AB.LinkManager.Addin.Revit;
using AB.LinkManager.Core;
using AB.LinkManager.Core.Acc;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin.Diagnostics
{
    /// <summary>
    /// Live test of the real code paths inside a running Revit. DEBUG BUILDS ONLY (the csproj drops this
    /// folder from Release). Called from the snippets in tools\revit-bridge.
    ///
    /// Safety: it never touches a model the user has open. Revit links ACC models only into a CLOUD host,
    /// so Start() opens a cloud model in the background as a local copy, links ACC models into it,
    /// exercises every action, and closes it WITHOUT syncing or saving - nothing reaches ACC. It also
    /// checks that a throwaway LOCAL host is refused with a clear message.
    ///
    /// Threading: these methods BLOCK Revit's main thread while they read ACC (GetAwaiter().GetResult()),
    /// so each takes the token once, on the main thread, before any read. A token read from a worker
    /// thread is handed to the main thread, which would then wait forever for its own worker - that froze
    /// Revit 2026.5 once. The window never blocks the main thread and does not need this.
    /// </summary>
    public static class DevHarness
    {
        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "ABLinkDev");
        public static string ReportPath => Path.Combine(Folder, "report.txt");

        private static ExternalEvent _event;

        // ================================================================== read-only

        /// <summary>Token, hubs, projects, Revit's cloud regions.</summary>
        public static string Probe()
        {
            var sb = new StringBuilder();
            try
            {
                using (AccClient acc = DevClient())
                {
                    foreach (AccHub hub in acc.GetHubsAsync().GetAwaiter().GetResult())
                    {
                        List<AccProject> projects = acc.GetProjectsAsync(hub).GetAwaiter().GetResult();
                        sb.AppendLine("hub: " + hub.Name + " region=" + hub.Region + " projects=" + projects.Count + " e.g. " +
                                      string.Join(" | ", projects.Take(8).Select(p => p.Name)));
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("FAILED: " + ex.GetType().Name + ": " + ex.Message); }
            sb.AppendLine("Revit cloud regions: " + CloudRegions());
            return sb.ToString();
        }

        /// <summary>Every .rvt below a folder (default Project Files), smallest first. Also written to models.txt.</summary>
        public static string ListModels(string projectName, string folderPath, int max)
        {
            var sb = new StringBuilder();
            try
            {
                using (AccClient acc = DevClient())
                {
                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    if (project == null) return "Project not found: " + projectName;
                    AccFolder folder = acc.FindFolderAsync(project, string.IsNullOrEmpty(folderPath) ? "Project Files" : folderPath).GetAwaiter().GetResult();
                    if (folder == null)
                        return "Folder not found: " + folderPath + ". Top folders you can see: " +
                               string.Join(" | ", acc.GetTopFoldersAsync(project).GetAwaiter().GetResult().Select(f => f.Name));

                    var watch = Stopwatch.StartNew();
                    List<AccModel> models = acc.GetModelsBelowAsync(folder).GetAwaiter().GetResult();
                    sb.AppendLine(models.Count + " .rvt (" + models.Count(m => m.IsCloudModel) + " cloud models) in " + watch.ElapsedMilliseconds + " ms");
                    foreach (AccModel m in models.Where(m => m.IsCloudModel).OrderByDescending(m => m.RevitVersion).ThenBy(m => m.SizeBytes).Take(max))
                        sb.AppendLine((m.SizeBytes / 1048576.0).ToString("0.0") + " MB  v" + m.VersionNumber + "  R" + m.RevitVersion +
                                      "  p" + Short(m.ProjectGuid) + " m" + Short(m.ModelGuid) + (m.IsCopy ? "  COPY" : "  orig") + "  " + m.Folder.Path + " / " + m.Name);
                    sb.AppendLine("Revit releases: " + string.Join(", ", models.Where(m => m.IsCloudModel).GroupBy(m => m.RevitVersion).OrderBy(g => g.Key).Select(g => g.Key + "=" + g.Count())));
                    sb.AppendLine("distinct model GUIDs among cloud models: " + models.Where(m => m.IsCloudModel).Select(m => m.ModelGuid).Distinct().Count());
                }
            }
            catch (Exception ex) { sb.AppendLine("FAILED: " + ex.Message); }
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "models.txt"), sb.ToString());
            return sb.ToString();
        }

        /// <summary>
        /// The Model List tab's export without the window: every .rvt below <paramref name="folderPath"/>
        /// (empty = the whole project), decided and written to <paramref name="listPath"/> plus its details
        /// CSV. Read-only on ACC. Returns at once - the walk takes minutes, so it runs on worker threads
        /// with a token taken here, on the main thread; progress and the result are in modellist.txt.
        /// </summary>
        public static string StartModelList(string projectName, string folderPath, string listPath)
        {
            AutodeskSession.Initialize();
            string token = AutodeskSession.GetAccessToken();
            Directory.CreateDirectory(Folder);
            string report = Path.Combine(Folder, "modellist.txt");
            File.WriteAllText(report, "RUNNING - started " + DateTime.Now.ToString("HH:mm:ss"));

            System.Threading.Tasks.Task.Run(async () =>
            {
                var sb = new StringBuilder();
                try
                {
                    using (var acc = new AccClient(() => token, "AB-LinkManager-dev"))
                    {
                        AccProject project = await acc.FindProjectByNameAsync(projectName).ConfigureAwait(false);
                        if (project == null) throw new InvalidOperationException("Project not found: " + projectName);
                        List<AccFolder> tops = await acc.GetTopFoldersAsync(project).ConfigureAwait(false);
                        sb.AppendLine("project " + project.Name + " (" + project.HubName + ", " + project.Region + ")  top folders: " + string.Join(" | ", tops.Select(f => f.Name)));

                        List<AccFolder> roots = string.IsNullOrEmpty(folderPath)
                            ? CloudModelList.WholeProjectRoots(tops)
                            : new List<AccFolder> { await acc.FindFolderAsync(project, folderPath).ConfigureAwait(false) };
                        if (roots.Count == 0 || roots[0] == null) throw new InvalidOperationException("Folder not found: " + folderPath);

                        var watch = Stopwatch.StartNew();
                        var models = new List<AccModel>();
                        foreach (AccFolder root in roots)
                        {
                            var progress = new FileProgress(report, root.Name);
                            models.AddRange(await acc.GetModelsBelowAsync(root, progress).ConfigureAwait(false));
                            sb.AppendLine("read " + root.Name + ": " + progress.Folders + " folders");
                        }

                        List<ModelListEntry> entries = CloudModelList.Decide(models);
                        int written = CloudModelList.Write(listPath, entries);
                        CloudModelList.WriteDetails(CloudModelList.DetailsPathFor(listPath), entries);
                        sb.AppendLine(CloudModelList.Summary(entries) + "  in " + watch.Elapsed.TotalSeconds.ToString("0") + " s");
                        sb.AppendLine("wrote " + written + " lines to " + listPath);
                        sb.AppendLine("model types: " + string.Join(", ", models.GroupBy(m => string.IsNullOrEmpty(m.ModelType) ? "(none)" : m.ModelType).Select(g => g.Key + "=" + g.Count())));
                        sb.AppendLine("cloud models by type and copy: " + string.Join(", ", models.Where(m => m.IsCloudModel)
                            .GroupBy(m => (string.IsNullOrEmpty(m.ModelType) ? "(none)" : m.ModelType) + (m.IsCopy ? "/copy" : "/original")).Select(g => g.Key + "=" + g.Count())));
                        sb.AppendLine("project GUIDs among the listed: " + string.Join(", ", entries.Where(e => e.Status == ModelListStatus.Listed)
                            .GroupBy(e => e.Model.ProjectGuid.ToLowerInvariant()).Select(g => g.Key + "=" + g.Count())));
                        sb.AppendLine("listed file names used more than once: " + entries.Where(e => e.Status == ModelListStatus.Listed)
                            .GroupBy(e => e.Model.Name, StringComparer.OrdinalIgnoreCase).Count(g => g.Count() > 1));
                    }
                    File.WriteAllText(report, "DONE" + Environment.NewLine + sb);
                }
                catch (Exception ex) { File.WriteAllText(report, "FAILED: " + ex + Environment.NewLine + sb); }
            });
            return "Started. Read " + report;
        }

        /// <summary>Folder-walk progress written to a file now and then (worker threads, no window).</summary>
        private sealed class FileProgress : IProgress<FolderScan>
        {
            private readonly string _file;
            private readonly string _name;
            private readonly object _gate = new object();
            public int Folders;

            public FileProgress(string file, string name) { _file = file; _name = name; }

            public void Report(FolderScan value)
            {
                lock (_gate)
                {
                    Folders = Math.Max(Folders, value.FoldersRead);
                    if (value.FoldersRead % 50 != 0) return;
                    try { File.WriteAllText(_file, "RUNNING - " + _name + ": " + value.FoldersRead + " folders read, " + value.ModelsFound + " .rvt found  (" + DateTime.Now.ToString("HH:mm:ss") + ")"); }
                    catch { /* the file is being read */ }
                }
            }
        }

        /// <summary>
        /// API experiment: GETs APS urls (relative to developer.api.autodesk.com) and writes status, timing
        /// and the start of each reply to raw.txt. "{p}" becomes the project's APS id, "{pf}" its Project
        /// Files folder id.
        /// </summary>
        public static string Raw(string projectName, string[] urls, int chars)
        {
            var sb = new StringBuilder();
            try
            {
                AutodeskSession.Initialize();
                string token = AutodeskSession.GetAccessToken();
                string projectId, projectFiles;
                using (var acc = new AccClient(() => token, "AB-LinkManager-dev"))
                {
                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    projectId = project?.Id;
                    projectFiles = acc.FindFolderAsync(project, "Project Files").GetAwaiter().GetResult()?.Id;
                }
                sb.AppendLine("project " + projectId + "  Project Files " + projectFiles);
                using (var http = new System.Net.Http.HttpClient { BaseAddress = new Uri("https://developer.api.autodesk.com/"), Timeout = TimeSpan.FromSeconds(120) })
                {
                    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    foreach (string raw in urls)
                    {
                        string url = raw.Replace("{p}", Uri.EscapeDataString(projectId ?? "")).Replace("{pf}", Uri.EscapeDataString(projectFiles ?? ""));
                        var watch = Stopwatch.StartNew();
                        var response = http.GetAsync(url).GetAwaiter().GetResult();
                        string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        sb.AppendLine("=== " + (int)response.StatusCode + " in " + watch.ElapsedMilliseconds + " ms, " + body.Length + " chars: " + url);
                        sb.AppendLine(body.Length > chars ? body.Substring(0, chars) : body);
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("FAILED: " + ex); }
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "raw.txt"), sb.ToString());
            return sb.Length > 1500 ? sb.ToString().Substring(0, 1500) : sb.ToString();
        }

        private static string Short(string guid) => string.IsNullOrEmpty(guid) ? "-" : guid.Substring(0, Math.Min(8, guid.Length));

        /// <summary>
        /// Why does a model not link? Prints where its cloud GUIDs point, then tries RevitLinkType.Create
        /// into a throwaway LOCAL host and reports the full exception. Also lists project ids. Writes diagnose.txt.
        /// </summary>
        public static string Diagnose(Autodesk.Revit.ApplicationServices.Application app, string projectName, string modelPath)
        {
            var sb = new StringBuilder();
            Document host = null;
            try
            {
                using (AccClient acc = DevClient())
                {
                    foreach (AccHub hub in acc.GetHubsAsync().GetAwaiter().GetResult())
                        foreach (AccProject p in acc.GetProjectsAsync(hub).GetAwaiter().GetResult())
                            sb.AppendLine("project " + p.Id + "  " + p.Name + "  (hub " + hub.Name + ")");

                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    int slash = modelPath.LastIndexOf('/');
                    AccFolder folder = acc.FindFolderAsync(project, modelPath.Substring(0, slash)).GetAwaiter().GetResult();
                    AccModel m = acc.GetFolderContentsAsync(folder).GetAwaiter().GetResult().Models
                        .First(x => ModelNames.Same(x.Name, modelPath.Substring(slash + 1)));
                    sb.AppendLine("model " + m.Name + " item " + m.ItemId);
                    sb.AppendLine("  projectGuid " + m.ProjectGuid + "  modelGuid " + m.ModelGuid + "  Revit " + m.RevitVersion);

                    ModelPath path = ModelPathUtils.ConvertCloudGUIDsToCloudPath("US", new Guid(m.ProjectGuid), new Guid(m.ModelGuid));
                    sb.AppendLine("  cloud path -> " + ModelPathUtils.ConvertModelPathToUserVisiblePath(path) + "  (CloudPath=" + path.CloudPath + ")");

                    host = app.NewProjectDocument(UnitSystem.Metric);
                    using (var t = new Transaction(host, "diagnose"))
                    {
                        t.Start();
                        try
                        {
                            LinkLoadResult r = RevitLinkType.Create(host, path, new RevitLinkOptions(false));
                            sb.AppendLine("  Create into a LOCAL non-workshared host: " + r.LoadResult);
                        }
                        catch (Exception ex) { sb.AppendLine("  Create threw: " + ex); }
                        t.RollBack();
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("FAILED: " + ex); }
            finally { try { host?.Close(false); } catch { } }
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "diagnose.txt"), sb.ToString());
            return sb.ToString();
        }

        /// <summary>
        /// How do cloud links expose their identity? Opens a cloud host in the background (never synced),
        /// prints what each link type answers to the candidate APIs, closes it. Writes explore.txt.
        /// </summary>
        public static string ExploreLinks(Autodesk.Revit.ApplicationServices.Application app, string projectName, string hostModel, string linkModel)
        {
            var sb = new StringBuilder();
            Document host = null;
            try
            {
                AccModel h, l;
                using (AccClient acc = DevClient())
                {
                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    Func<string, AccModel> find = path =>
                    {
                        int slash = path.LastIndexOf('/');
                        AccFolder folder = acc.FindFolderAsync(project, path.Substring(0, slash)).GetAwaiter().GetResult();
                        return acc.GetFolderContentsAsync(folder).GetAwaiter().GetResult().Models.First(x => ModelNames.Same(x.Name, path.Substring(slash + 1)));
                    };
                    h = find(hostModel);
                    l = find(linkModel);
                }
                var open = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DoNotDetach };
                open.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
                host = app.OpenDocumentFile(ModelPathUtils.ConvertCloudGUIDsToCloudPath(h.Project.Region, new Guid(h.ProjectGuid), new Guid(h.ModelGuid)), open);

                ElementId cloudId;
                using (var tx = new Transaction(host, "explore"))
                {
                    tx.Start();
                    LinkLoadResult made = RevitLinkType.Create(host, ModelPathUtils.ConvertCloudGUIDsToCloudPath(l.Project.Region, new Guid(l.ProjectGuid), new Guid(l.ModelGuid)), new RevitLinkOptions(false));
                    cloudId = made.ElementId;
                    RevitLinkInstance.Create(host, cloudId, ImportPlacement.Origin);
                    tx.Commit();
                    sb.AppendLine("linked " + l.Name + " as cloud link " + cloudId + ": " + made.LoadResult + "  (expected p=" + l.ProjectGuid + " m=" + l.ModelGuid + ")");
                }

                foreach (RevitLinkType t in new FilteredElementCollector(host).OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>().Where(x => x.Id == cloudId))
                {
                    sb.AppendLine("== " + t.Name + "  status=" + t.GetLinkedFileStatus() + " nested=" + t.IsNestedLink + " pathType=" + Try(() => t.PathType.ToString()));
                    sb.AppendLine("   IsExternalFileReference=" + Try(() => t.IsExternalFileReference().ToString()));
                    sb.AppendLine("   ExternalFileReference path=" + Try(() => ModelPathUtils.ConvertModelPathToUserVisiblePath(t.GetExternalFileReference().GetPath())));
                    try
                    {
                        foreach (var pair in t.GetExternalResourceReferences())
                        {
                            ExternalResourceReference r = pair.Value;
                            sb.AppendLine("   resource type=" + pair.Key.ToString() + " server=" + r.ServerId + " version=" + Try(() => r.Version) + " inSession=" + Try(() => r.InSessionPath));
                            foreach (var info in r.GetReferenceInformation()) sb.AppendLine("      " + info.Key + " = " + info.Value);
                        }
                    }
                    catch (Exception ex) { sb.AppendLine("   GetExternalResourceReferences: " + ex.Message); }
                    sb.AppendLine("   ExternalFileUtils=" + Try(() => ExternalFileUtils.IsExternalFileReference(host, t.Id).ToString()));
                    foreach (Parameter prm in t.Parameters)
                        sb.AppendLine("   param " + prm.Definition?.Name + " = " + Try(() => prm.AsValueString() ?? prm.AsString()));
                    foreach (RevitLinkInstance i in new FilteredElementCollector(host).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(i => i.GetTypeId() == t.Id).Take(1))
                    {
                        sb.AppendLine("   instance linkDoc=" + Try(() =>
                        {
                            Document ld = i.GetLinkDocument();
                            if (ld == null) return "(not loaded)";
                            ModelPath cp = ld.IsModelInCloud ? ld.GetCloudModelPath() : null;
                            return ld.Title + (cp == null ? "" : " cloud p=" + cp.GetProjectGUID() + " m=" + cp.GetModelGUID() + " region=" + cp.Region);
                        }));
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("FAILED: " + ex); }
            finally { try { host?.Close(false); } catch { } }
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "explore.txt"), sb.ToString());
            return sb.Length > 4000 ? sb.ToString().Substring(0, 4000) : sb.ToString();
        }

        private static string Try(Func<string> read)
        {
            try { return read(); }
            catch (Exception ex) { return "(" + ex.GetType().Name + ": " + ex.Message + ")"; }
        }

        /// <summary>An ACC client with a token read now, on the main thread (see the class remarks).</summary>
        private static AccClient DevClient()
        {
            AutodeskSession.Initialize();
            string token = AutodeskSession.GetAccessToken();
            return new AccClient(() => token, "AB-LinkManager-dev");
        }

        /// <summary>Revit 2026.3+ lists its cloud regions; earlier releases only know US and EMEA.</summary>
        private static string CloudRegions()
        {
            try
            {
                MethodInfo all = typeof(ModelPathUtils).GetMethod("GetAllCloudRegions", BindingFlags.Public | BindingFlags.Static);
                if (all == null) return "(GetAllCloudRegions not in this Revit)";
                return string.Join(", ", ((System.Collections.IEnumerable)all.Invoke(null, null)).Cast<object>());
            }
            catch (Exception ex) { return "(" + ex.Message + ")"; }
        }

        // ================================================================== the window, off screen

        private static UI.LinkManagerWindow _window;

        /// <summary>Opens the real window for a document, off screen (nothing is clicked, nothing changes).</summary>
        public static string ShowWindow(Document doc)
        {
            Infrastructure.RevitTask.Initialize();
            AutodeskSession.Initialize();
            _window?.Close();
            _window = new UI.LinkManagerWindow(new UIApplication(doc.Application), doc)
            {
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                Left = -30000,
                Top = 0,
                ShowActivated = false
            };
            _window.Show();
            return "Window open off screen for " + doc.Title + ". Render it with RenderWindow after a few seconds.";
        }

        private static Document _windowHost;

        /// <summary>
        /// Opens a cloud model in the background (never synced) and the window for it, off screen, then lists
        /// the models of <paramref name="folder"/> in the Link tab. Follow with DemoAdd and RenderWindow.
        /// </summary>
        public static string ShowWindowForCloud(Autodesk.Revit.ApplicationServices.Application app, string projectName, string hostModel, string folder)
        {
            AccModel h;
            using (AccClient acc = DevClient())
            {
                AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                int slash = hostModel.LastIndexOf('/');
                AccFolder f = acc.FindFolderAsync(project, hostModel.Substring(0, slash)).GetAwaiter().GetResult();
                h = acc.GetFolderContentsAsync(f).GetAwaiter().GetResult().Models.First(x => ModelNames.Same(x.Name, hostModel.Substring(slash + 1)));
            }
            var open = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DoNotDetach };
            open.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
            open.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets)); // as a user works
            _windowHost = app.OpenDocumentFile(ModelPathUtils.ConvertCloudGUIDsToCloudPath(h.Project.Region, new Guid(h.ProjectGuid), new Guid(h.ModelGuid)), open);
            string shown = ShowWindow(_windowHost);
            _demoFolder = folder;
            return shown;
        }

        private static string _demoFolder;

        /// <summary>Opens the demo folder in the Link tab, ticks <paramref name="count"/> models and adds them to the list.</summary>
        public static string DemoAdd(int count)
        {
            var tab = (UI.LinkTab)_window.FindName("LinkTab");
            var browser = (UI.AccBrowser)tab.FindName("Browser");
            if (_demoFolder != null)
            {
                _ = browser.OpenFolderAsync(_demoFolder);
                _demoFolder = null;
                return "Opening the folder - call DemoAdd again in a few seconds.";
            }
            browser.TickFirst(count);
            typeof(UI.LinkTab).GetMethod("Add_Click", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tab, new object[] { null, null });
            return "ticked and added " + count;
        }

        /// <summary>
        /// Reload From ACC on existing LOCAL links of the window's background cloud host: matches them by name
        /// below <paramref name="folder"/>, reloads them from ACC and checks they kept placement and workset.
        /// Runs in its own ExternalEvent; writes reloadfrom.txt. The host is never synced.
        /// </summary>
        public static string StartReloadFromLocal(string projectName, string folder, string[] linkNames)
        {
            if (_windowHost == null) return "Open a cloud host with ShowWindowForCloud first.";
            AutodeskSession.Initialize();
            string token = AutodeskSession.GetAccessToken();
            Document host = _windowHost;
            _event = ExternalEvent.Create(new Later(() =>
            {
                var sb = new StringBuilder();
                List<LinkInfo> links = LinkCatalog.Read(host).Where(l => l.Source != LinkSource.Cloud && linkNames.Any(n => ModelNames.Same(n, l.Name))).ToList();
                sb.AppendLine(links.Count + " local link(s) selected: " + string.Join(", ", links.Select(l => l.Name + " [" + l.StateText + ", " + l.Path + "]")));
                Dictionary<long, string> before = links.ToDictionary(l => l.TypeId, l => Placement(host, l.TypeId) + " ws=" + l.InstanceWorksets);

                List<AccModel> models;
                using (var acc = new AccClient(() => token, "AB-LinkManager-dev"))
                {
                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    models = acc.GetModelsBelowAsync(acc.FindFolderAsync(project, folder).GetAwaiter().GetResult()).GetAwaiter().GetResult();
                }
                List<ReloadMatch> matches = ReloadMatcher.Match(links.Select(l => l.Name), models);
                var targets = new List<ReloadTarget>();
                for (int i = 0; i < links.Count; i++)
                {
                    sb.AppendLine("match " + links[i].Name + ": " + matches[i].Summary + (matches[i].Chosen != null ? " -> " + matches[i].Chosen.Folder.Path + (matches[i].Chosen.IsCopy ? " (copy)" : "") : ""));
                    if (matches[i].Chosen == null) continue;
                    targets.Add(new ReloadTarget
                    {
                        TypeId = links[i].TypeId, LinkName = links[i].Name, NewModelName = matches[i].Chosen.Name,
                        Region = matches[i].Chosen.Project.Region, ProjectGuid = matches[i].Chosen.ProjectGuid, ModelGuid = matches[i].Chosen.ModelGuid
                    });
                }

                var watch = Stopwatch.StartNew();
                foreach (LinkActionResult r in LinkActions.ReloadFrom(host, HostModel.Read(host), targets)) sb.AppendLine((r.Ok ? "pass  " : "FAIL  ") + r);
                sb.AppendLine("reload from took " + watch.ElapsedMilliseconds + " ms");

                foreach (LinkInfo after in LinkCatalog.Read(host).Where(l => before.ContainsKey(l.TypeId)))
                {
                    string now = Placement(host, after.TypeId) + " ws=" + after.InstanceWorksets;
                    sb.AppendLine((after.Source == LinkSource.Cloud ? "pass  " : "FAIL  ") + after.Name + " is now " + after.Source + " " + after.StateText + " " + after.Path);
                    sb.AppendLine((now == before[after.TypeId] ? "pass  " : "FAIL  ") + "  placement and workset kept: " + now + (now == before[after.TypeId] ? "" : " (was " + before[after.TypeId] + ")"));
                }
                return sb.ToString();
            }, "reloadfrom.txt"));
            return "Raised (" + _event.Raise() + "). Result: " + Path.Combine(Folder, "reloadfrom.txt");
        }

        private static string Placement(Document doc, long typeId)
        {
            RevitLinkInstance i = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                .FirstOrDefault(x => Infrastructure.Compat.IdValue(x.GetTypeId()) == typeId);
            if (i == null) return "(not placed)";
            XYZ o = i.GetTotalTransform().Origin;
            return "at (" + o.X.ToString("0.###") + ", " + o.Y.ToString("0.###") + ", " + o.Z.ToString("0.###") + ") pinned=" + i.Pinned;
        }

        /// <summary>Runs a step in its own ExternalEvent and writes what it returns to a file.</summary>
        private sealed class Later : IExternalEventHandler
        {
            private readonly Func<string> _run;
            private readonly string _file;
            public Later(Func<string> run, string file) { _run = run; _file = file; }
            public string GetName() => "AB Link Manager dev step";
            public void Execute(UIApplication app)
            {
                string text;
                try { text = _run(); }
                catch (Exception ex) { text = "FAILED: " + ex; }
                File.WriteAllText(Path.Combine(Folder, _file), text);
            }
        }

        /// <summary>Renders every tab of the open window to PNG files in <paramref name="folder"/>.</summary>
        public static string RenderWindow(string folder)
        {
            if (_window == null) return "No window - call ShowWindow first.";
            Directory.CreateDirectory(folder);
            var tabs = (System.Windows.Controls.TabControl)_window.FindName("Tabs");
            var written = new List<string>();
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                _window.UpdateLayout();
                UI.UiPump.Flush();
                var root = (System.Windows.FrameworkElement)_window.Content;
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                string file = Path.Combine(folder, "tab" + i + ".png");
                using (var stream = File.Create(file)) png.Save(stream);
                written.Add(file);
            }
            tabs.SelectedIndex = 0;
            var status = (System.Windows.Controls.TextBlock)_window.FindName("StatusText");
            return "status: " + status?.Text + Environment.NewLine + string.Join(Environment.NewLine, written);
        }

        /// <summary>
        /// The Model List tab's real export (everything after the Save dialog) for one top folder of the
        /// project the tab shows, into <paramref name="listPath"/>. Returns at once; render the window to
        /// see the result. The user's remembered list folder is left as it was.
        /// </summary>
        public static string DemoModelList(string topFolder, string listPath)
        {
            if (_window == null) return "No window - call ShowWindow first.";
            var tab = (UI.ModelListTab)_window.FindName("ModelListTab");
            var browser = (UI.AccBrowser)tab.FindName("Browser");
            AccFolder folder = browser.TopFolders.FirstOrDefault(f => string.Equals(f.Name, topFolder, StringComparison.OrdinalIgnoreCase));
            if (folder == null) return "Top folder not found (open the Model List tab first): " + string.Join(" | ", browser.TopFolders.Select(f => f.Name).Take(12));
            string remembered = Infrastructure.UserSettings.ModelListFolder;
            _ = tab.ExportToAsync(listPath, new List<AccFolder> { folder }, folder.Path).ContinueWith(t =>
            {
                Infrastructure.UserSettings.ModelListFolder = remembered;
                Infrastructure.UserSettings.Save();
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
            return "Exporting " + folder.Path + " to " + listPath;
        }

        public static string CloseWindow()
        {
            _window?.Close();
            _window = null;
            if (_windowHost != null && _windowHost.IsValidObject) _windowHost.Close(false); // never synced
            _windowHost = null;
            return "closed";
        }

        // ================================================================== the live test

        /// <param name="projectName">ACC project to read the models from.</param>
        /// <param name="hostModel">The cloud model to link INTO, "Project Files/.../Name.rvt" - opened in the background, never synced.</param>
        /// <param name="modelA">First model to link (small models make the test quick).</param>
        /// <param name="modelB">Second model - used for the duplicate check and Reload From.</param>
        public static string Start(Autodesk.Revit.ApplicationServices.Application app, string projectName, string hostModel, string modelA, string modelB)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(ReportPath, "running since " + DateTime.Now.ToString("HH:mm:ss") + Environment.NewLine);
            AutodeskSession.Initialize();
            string token = AutodeskSession.GetAccessToken(); // on the main thread, before the test blocks it
            _event = ExternalEvent.Create(new Handler(token, projectName, hostModel, modelA, modelB));
            ExternalEventRequest r = _event.Raise();
            return "Raised (" + r + "). Report: " + ReportPath;
        }

        private sealed class Handler : IExternalEventHandler
        {
            private readonly string _token, _project, _folder, _a, _b;

            public Handler(string token, string project, string folder, string a, string b)
            {
                _token = token; _project = project; _folder = folder; _a = a; _b = b;
            }

            public string GetName() => "AB Link Manager dev harness";

            public void Execute(UIApplication uiapp)
            {
                var run = new Run(uiapp.Application);
                try { run.All(_token, _project, _folder, _a, _b); }
                catch (Exception ex) { run.Fail("UNHANDLED " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace); }
                finally
                {
                    run.CloseHost();
                    File.WriteAllText(ReportPath, run.Report());
                }
            }
        }

        private sealed class Run
        {
            private readonly Autodesk.Revit.ApplicationServices.Application _app;
            private readonly StringBuilder _log = new StringBuilder();
            private readonly Stopwatch _watch = Stopwatch.StartNew();
            private int _passed, _failed;
            private Document _host;

            public Run(Autodesk.Revit.ApplicationServices.Application app) { _app = app; }

            public void Pass(string what) { _passed++; Line("pass  " + what); }
            public void Fail(string what) { _failed++; Line("FAIL  " + what); }
            public void Info(string what) => Line("      " + what);
            public void Check(bool ok, string what) { if (ok) Pass(what); else Fail(what); }
            private void Line(string s) => _log.AppendLine(_watch.Elapsed.TotalSeconds.ToString("000.0") + "s  " + s);

            public string Report() =>
                "AB Link Manager live test - Revit " + _app.VersionNumber + " (" + _app.SubVersionNumber + ")" + Environment.NewLine +
                (_failed == 0 ? "ALL PASSED" : _failed + " FAILED") + " (" + _passed + " passed)" + Environment.NewLine + Environment.NewLine + _log;

            public void All(string token, string projectName, string hostModel, string nameA, string nameB)
            {
                Info("cloud regions in this Revit: " + CloudRegions());

                // ---- ACC: each model straight by its folder path, no tree walk
                AccModel hostFile, a, b;
                using (var acc = new AccClient(() => token, "AB-LinkManager-dev"))
                {
                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    Check(project != null, "ACC project found: " + projectName + (project != null ? " (hub " + project.HubName + ", region " + project.Region + ")" : ""));
                    if (project == null) return;
                    hostFile = FindModel(acc, project, null, hostModel);
                    a = FindModel(acc, project, null, nameA);
                    b = FindModel(acc, project, null, nameB);
                    Check(hostFile != null && a != null && b != null, "host and test models found on ACC");
                    if (hostFile == null || a == null || b == null) return;
                    foreach (AccModel m in new[] { hostFile, a, b })
                        Info(m.Name + " v" + m.VersionNumber + " Revit " + m.RevitVersion + (m.IsCopy ? " (copy - links its original)" : ""));
                }

                // ---- a LOCAL host is refused with a clear message (Revit's own rule)
                Document local = _app.NewProjectDocument(UnitSystem.Metric);
                try
                {
                    var probe = new List<LinkRequest> { Request(a, new LinkOptions()) };
                    LinkCreator.Link(local, HostModel.Read(local), probe, new LinkOptions(), r => { }, () => false);
                    Check(probe[0].Outcome == LinkOutcome.Failed && probe[0].Message == HostModel.NeedsCloudHost, "local host refused: " + probe[0].Message);
                }
                finally { local.Close(false); }

                // ---- the cloud host, opened in the background as a local copy (never synced)
                var watchOpen = Stopwatch.StartNew();
                ModelPath hostPath = ModelPathUtils.ConvertCloudGUIDsToCloudPath(hostFile.Project.Region, new Guid(hostFile.ProjectGuid), new Guid(hostFile.ModelGuid));
                var open = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DoNotDetach };
                open.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
                _host = _app.OpenDocumentFile(hostPath, open);
                HostModel host = HostModel.Read(_host);
                Check(host.IsCloud && host.IsWorkshared, "cloud host opened in " + watchOpen.ElapsedMilliseconds + " ms: " +
                      ModelPathUtils.ConvertModelPathToUserVisiblePath(hostPath) + " (region " + host.CloudRegion + ", " + LinkCatalog.Read(_host).Count + " existing links)");

                // ---- link both with a workset pattern
                var options = new LinkOptions { WorksetMode = WorksetMode.Pattern, WorksetPattern = "Z-Link-{Part1}-{FileName}", Pin = true, Placement = LinkPlacement.InternalOrigin };
                var requests = new List<LinkRequest> { Request(a, options), Request(b, options) };
                int progressCalls = 0;
                var watchLink = Stopwatch.StartNew();
                LinkCreator.Link(_host, host, requests, options, r => progressCalls++, () => false);
                foreach (LinkRequest r in requests) Check(r.Outcome == LinkOutcome.Linked, "linked " + r.Name + " -> " + r.Outcome + ": " + r.Message + Warnings(r));
                Info("linking took " + watchLink.ElapsedMilliseconds + " ms; progress callbacks: " + progressCalls + " (expected 4)");

                List<LinkInfo> links = LinkCatalog.Read(_host).Where(l => requests.Any(r => l.IsCloudModel(r.ProjectGuid, r.ModelGuid))).ToList();
                Check(links.Count == 2, "catalog shows the 2 new links (got " + links.Count + ")");
                foreach (LinkRequest r in requests)
                {
                    LinkInfo l = links.FirstOrDefault(x => x.IsCloudModel(r.ProjectGuid, r.ModelGuid));
                    Check(l != null, "catalog finds " + r.Name + " by cloud GUID");
                    if (l == null) continue;
                    Check(l.State == LinkState.Loaded && l.Source == LinkSource.Cloud, r.Name + ": loaded, cloud (" + l.StateText + ", " + l.Source + ", " + l.Path + ")");
                    Check(WorksetNames.Comparer.Equals(l.InstanceWorksets, r.Workset), r.Name + ": instance workset '" + l.InstanceWorksets + "' == '" + r.Workset + "'");
                    Info(r.Name + ": type workset = " + l.Workset + ", link name = " + l.Name);
                    Check(l.PinnedCount == 1 && !l.Attachment, r.Name + ": pinned, overlay");
                }

                // ---- duplicate
                var again = new List<LinkRequest> { Request(a, options) };
                LinkCreator.Link(_host, host, again, options, r => { }, () => false);
                Check(again[0].Outcome == LinkOutcome.Skipped, "linking A again is skipped: " + again[0].Message);

                List<long> ids = links.Select(l => l.TypeId).ToList();
                LinkInfo linkA = links.First(l => l.IsCloudModel(a.ProjectGuid, a.ModelGuid));

                // ---- edits (one Undo each)
                Results("unpin", LinkActions.SetPinned(_host, ids, false));
                Check(Ours(ids).All(l => l.PinnedCount == 0), "both unpinned");
                Results("attachment", LinkActions.SetAttachment(_host, ids, true));
                Check(Ours(ids).All(l => l.Attachment), "both attachment");
                Results("workset", LinkActions.SetWorkset(_host, ids, "Links - test"));
                // The type follows too, unless Revit refuses it (a link of the same name exists) - then the result says so.
                Check(Ours(ids).All(l => l.InstanceWorksets == "Links - test"), "placed links on 'Links - test' (types: " + string.Join(", ", Ours(ids).Select(l => l.Workset)) + ")");

                // ---- load family (outside transactions)
                Results("reload", LinkActions.Reload(_host, new[] { linkA.TypeId }));
                Results("unload", LinkActions.Unload(_host, new[] { linkA.TypeId }, forMeOnly: false));
                Check(State(linkA.TypeId) == LinkState.Unloaded, "A unloaded (" + State(linkA.TypeId) + ")");
                Results("reload after unload", LinkActions.Reload(_host, new[] { linkA.TypeId }));
                Check(State(linkA.TypeId) == LinkState.Loaded, "A loaded again (" + State(linkA.TypeId) + ")");
                Results("unload for me", LinkActions.Unload(_host, new[] { linkA.TypeId }, forMeOnly: true));
                Info("A after unload-for-me: " + State(linkA.TypeId));
                Results("reload after unload-for-me", LinkActions.Reload(_host, new[] { linkA.TypeId }));
                Info("A after reload: " + State(linkA.TypeId));

                // ---- Reload From: while B is still linked, Revit refuses (a model loads once) - said up front
                List<LinkActionResult> refused = LinkActions.ReloadFrom(_host, host, new[] { Target(linkA, b) });
                Check(!refused[0].Ok && refused[0].Message.Contains("already linked"), "reload A from B while B is linked is refused clearly: " + refused[0].Message);

                // ---- remove B, then Reload From: A -> B, and back
                LinkInfo linkB = links.First(l => l.IsCloudModel(b.ProjectGuid, b.ModelGuid));
                Results("remove B", LinkActions.Remove(_host, new[] { linkB.TypeId }));
                ids.Remove(linkB.TypeId);
                Results("reload A from B", LinkActions.ReloadFrom(_host, host, new[] { Target(linkA, b) }));
                LinkInfo afterSwap = LinkCatalog.Read(_host).First(l => l.TypeId == linkA.TypeId);
                Check(afterSwap.IsCloudModel(b.ProjectGuid, b.ModelGuid), "A's link now points at B (" + afterSwap.Name + ", " + afterSwap.Path + ")");
                Results("reload back from A", LinkActions.ReloadFrom(_host, host, new[] { Target(afterSwap, a) }));
                Check(LinkCatalog.Read(_host).First(l => l.TypeId == linkA.TypeId).IsCloudModel(a.ProjectGuid, a.ModelGuid), "link points at A again");

                // ---- remove
                Results("remove", LinkActions.Remove(_host, ids));
                Check(Ours(ids).Count == 0, "links removed");
            }

            /// <summary>"Name.rvt" in folderPath, or "Folder/Sub/Name.rvt" relative to Project Files.</summary>
            private AccModel FindModel(AccClient acc, AccProject project, string folderPath, string model)
            {
                int slash = model.LastIndexOf('/');
                string folder = slash < 0 ? folderPath ?? "Project Files" : model.Substring(0, slash);
                string name = slash < 0 ? model : model.Substring(slash + 1);
                var watch = Stopwatch.StartNew();
                AccFolder f = acc.FindFolderAsync(project, folder).GetAwaiter().GetResult();
                Check(f != null, "folder found by path in " + watch.ElapsedMilliseconds + " ms: " + folder);
                if (f == null) return null;
                return acc.GetFolderContentsAsync(f).GetAwaiter().GetResult().Models
                    .FirstOrDefault(m => m.IsCloudModel && ModelNames.Same(m.Name, name));
            }

            private static LinkRequest Request(AccModel m, LinkOptions o) => new LinkRequest
            {
                Name = m.Name, FolderPath = m.Folder.Path, ProjectName = m.Project.Name, Region = m.Project.Region,
                ProjectGuid = m.ProjectGuid, ModelGuid = m.ModelGuid,
                Workset = new WorksetPattern(o.WorksetPattern).Apply(m.Name, m.Folder.Name, m.Project.Name)
            };

            private static ReloadTarget Target(LinkInfo link, AccModel to) => new ReloadTarget
            {
                TypeId = link.TypeId, LinkName = link.Name, NewModelName = to.Name,
                Region = to.Project.Region, ProjectGuid = to.ProjectGuid, ModelGuid = to.ModelGuid
            };

            private List<LinkInfo> Ours(List<long> ids) => LinkCatalog.Read(_host).Where(l => ids.Contains(l.TypeId)).ToList();

            private LinkState State(long typeId) => LinkCatalog.Read(_host).First(l => l.TypeId == typeId).State;

            private void Results(string what, List<LinkActionResult> results)
            {
                foreach (LinkActionResult r in results) Check(r.Ok, what + ": " + r);
            }

            private static string Warnings(LinkRequest r) => r.Warnings.Count == 0 ? "" : " [warnings: " + string.Join(" / ", r.Warnings) + "]";

            public void CloseHost()
            {
                try
                {
                    if (_host != null && _host.IsValidObject) _host.Close(false);
                    Info("host closed without syncing or saving");
                }
                catch (Exception ex) { Fail("closing the host: " + ex.Message); }
            }
        }
    }
}
