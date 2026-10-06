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
    /// Safety: it never touches a model the user has open. Start() creates its own throwaway workshared
    /// host in %LOCALAPPDATA%\Temp\ABLinkDev, links ACC models into it, exercises every action, and closes
    /// it without saving. ACC is only READ.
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
                    if (folder == null) return "Folder not found: " + folderPath;

                    var watch = Stopwatch.StartNew();
                    List<AccModel> models = acc.GetModelsBelowAsync(folder).GetAwaiter().GetResult();
                    sb.AppendLine(models.Count + " .rvt (" + models.Count(m => m.IsCloudModel) + " cloud models) in " + watch.ElapsedMilliseconds + " ms");
                    foreach (AccModel m in models.Where(m => m.IsCloudModel).OrderByDescending(m => m.RevitVersion).ThenBy(m => m.SizeBytes).Take(max))
                        sb.AppendLine((m.SizeBytes / 1048576.0).ToString("0.0") + " MB  v" + m.VersionNumber + "  R" + m.RevitVersion +
                                      "  p" + Short(m.ProjectGuid) + " m" + Short(m.ModelGuid) + "  " + m.Folder.Path + " / " + m.Name);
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

        // ================================================================== the live test

        /// <param name="projectName">ACC project to read models from.</param>
        /// <param name="folderPath">Folder holding both models, e.g. "Project Files/WIP/Arch".</param>
        /// <param name="modelA">First model (small models make the test quick).</param>
        /// <param name="modelB">Second model - used for the duplicate check and Reload From.</param>
        public static string Start(Autodesk.Revit.ApplicationServices.Application app, string projectName, string folderPath, string modelA, string modelB)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(ReportPath, "running since " + DateTime.Now.ToString("HH:mm:ss") + Environment.NewLine);
            AutodeskSession.Initialize();
            string token = AutodeskSession.GetAccessToken(); // on the main thread, before the test blocks it
            _event = ExternalEvent.Create(new Handler(token, projectName, folderPath, modelA, modelB));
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

            public void All(string token, string projectName, string folderPath, string nameA, string nameB)
            {
                Info("cloud regions in this Revit: " + CloudRegions());

                // ---- ACC: straight to the folder by its path, no tree walk
                AccModel a, b;
                using (var acc = new AccClient(() => token, "AB-LinkManager-dev"))
                {
                    AccProject project = acc.FindProjectByNameAsync(projectName).GetAwaiter().GetResult();
                    Check(project != null, "ACC project found: " + projectName + (project != null ? " (hub " + project.HubName + ", region " + project.Region + ")" : ""));
                    if (project == null) return;

                    a = FindModel(acc, project, folderPath, nameA);
                    b = FindModel(acc, project, folderPath, nameB);
                    Check(a != null && b != null, "test models found: " + nameA + ", " + nameB);
                    if (a == null || b == null) return;
                    Info("A: " + a.Name + " v" + a.VersionNumber + " Revit " + a.RevitVersion + " " + a.VersionId);
                    Info("B: " + b.Name + " v" + b.VersionNumber + " Revit " + b.RevitVersion);
                }

                // ---- throwaway workshared host
                string hostPath = Path.Combine(Folder, "host-" + DateTime.Now.ToString("HHmmss") + ".rvt");
                _host = _app.NewProjectDocument(UnitSystem.Metric);
                _host.SaveAs(hostPath, new SaveAsOptions { OverwriteExistingFile = true });
                _host.EnableWorksharing("Shared Levels and Grids", "Workset1");
                var asCentral = new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1 };
                asCentral.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
                _host.SaveAs(hostPath, asCentral);
                Check(_host.IsWorkshared, "throwaway workshared host created: " + hostPath);

                HostModel host = HostModel.Read(_host);
                Info("region for a model in a '" + a.Project.Region + "' hub: " + host.RegionFor(a.Project.Region) + "; host Revit " + host.RevitVersion);

                // ---- link both with a workset pattern
                var options = new LinkOptions { WorksetMode = WorksetMode.Pattern, WorksetPattern = "Z-Link-{Part1}-{FileName}", Pin = true, Placement = LinkPlacement.InternalOrigin };
                var requests = new List<LinkRequest> { Request(a, options), Request(b, options) };
                int progressCalls = 0;
                var watchLink = Stopwatch.StartNew();
                LinkCreator.Link(_host, host, requests, options, r => progressCalls++, () => false);
                foreach (LinkRequest r in requests) Check(r.Outcome == LinkOutcome.Linked, "linked " + r.Name + " -> " + r.Outcome + ": " + r.Message + Warnings(r));
                Info("linking took " + watchLink.ElapsedMilliseconds + " ms; progress callbacks: " + progressCalls + " (expected 4)");

                List<LinkInfo> links = LinkCatalog.Read(_host);
                Check(links.Count == 2, "catalog shows 2 links (got " + links.Count + ")");
                foreach (LinkRequest r in requests)
                {
                    LinkInfo l = links.FirstOrDefault(x => x.IsCloudModel(r.ProjectGuid, r.ModelGuid));
                    Check(l != null, "catalog finds " + r.Name + " by cloud GUID");
                    if (l == null) continue;
                    Check(l.State == LinkState.Loaded && l.Source == LinkSource.Cloud, r.Name + ": loaded, cloud (" + l.StateText + ", " + l.Source + ", " + l.Path + ")");
                    Check(WorksetNames.Comparer.Equals(l.InstanceWorksets, r.Workset), r.Name + ": instance workset '" + l.InstanceWorksets + "' == '" + r.Workset + "'");
                    Info(r.Name + ": type workset = " + l.Workset + ", link name = " + l.Name);
                    Check(l.PinnedCount == 1 && !l.Attachment, r.Name + ": pinned, overlay");
                    VersionUrnOf(l);
                }

                // ---- duplicate
                var again = new List<LinkRequest> { Request(a, options) };
                LinkCreator.Link(_host, host, again, options, r => { }, () => false);
                Check(again[0].Outcome == LinkOutcome.Skipped, "linking A again is skipped: " + again[0].Message);

                List<long> ids = links.Select(l => l.TypeId).ToList();
                LinkInfo linkA = links.First(l => l.IsCloudModel(a.ProjectGuid, a.ModelGuid));

                // ---- edits (one Undo each)
                Results("unpin", LinkActions.SetPinned(_host, ids, false));
                Check(LinkCatalog.Read(_host).All(l => l.PinnedCount == 0), "all unpinned");
                Results("attachment", LinkActions.SetAttachment(_host, ids, true));
                Check(LinkCatalog.Read(_host).All(l => l.Attachment), "all attachment");
                Results("workset", LinkActions.SetWorkset(_host, ids, "Links - test"));
                Check(LinkCatalog.Read(_host).All(l => l.InstanceWorksets == "Links - test" && l.Workset == "Links - test"), "type + instances on 'Links - test'");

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

                // ---- Reload From: A -> B, then back
                Results("reload A from B", LinkActions.ReloadFrom(_host, host, new[] { Target(linkA, b) }));
                LinkInfo afterSwap = LinkCatalog.Read(_host).First(l => l.TypeId == linkA.TypeId);
                Check(afterSwap.IsCloudModel(b.ProjectGuid, b.ModelGuid), "A's link now points at B (" + afterSwap.Name + ", " + afterSwap.Path + ")");
                Results("reload back from A", LinkActions.ReloadFrom(_host, host, new[] { Target(afterSwap, a) }));
                Check(LinkCatalog.Read(_host).First(l => l.TypeId == linkA.TypeId).IsCloudModel(a.ProjectGuid, a.ModelGuid), "link points at A again");

                // ---- remove
                Results("remove", LinkActions.Remove(_host, ids));
                Check(LinkCatalog.Read(_host).Count == 0, "all links removed");
            }

            /// <summary>"Name.rvt" in folderPath, or "Folder/Sub/Name.rvt" relative to Project Files.</summary>
            private AccModel FindModel(AccClient acc, AccProject project, string folderPath, string model)
            {
                int slash = model.LastIndexOf('/');
                string folder = slash < 0 ? folderPath : model.Substring(0, slash);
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

            private LinkState State(long typeId) => LinkCatalog.Read(_host).First(l => l.TypeId == typeId).State;

            private void Results(string what, List<LinkActionResult> results)
            {
                foreach (LinkActionResult r in results) Check(r.Ok, what + ": " + r);
            }

            private static string Warnings(LinkRequest r) => r.Warnings.Count == 0 ? "" : " [warnings: " + string.Join(" / ", r.Warnings) + "]";

            /// <summary>Does a cloud link's path say WHICH version is loaded? (decides an "out of date" column)</summary>
            private void VersionUrnOf(LinkInfo l)
            {
                try
                {
                    var type = (RevitLinkType)_host.GetElement(Infrastructure.Compat.ToId(l.TypeId));
                    ModelPath p = type.GetExternalFileReference().GetPath();
                    // Documented, but not public in the API assembly - probed by reflection, test only.
                    MethodInfo m = typeof(ModelPath).GetMethod("GetVersionUrn", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    Info(l.Name + ": GetVersionUrn() = " + (m == null ? "(no such method)" : "'" + m.Invoke(p, null) + "'"));
                }
                catch (Exception ex) { Info(l.Name + ": GetVersionUrn failed: " + ex.Message); }
            }

            public void CloseHost()
            {
                try
                {
                    if (_host != null && _host.IsValidObject) _host.Close(false);
                    Info("throwaway host closed without saving");
                }
                catch (Exception ex) { Fail("closing the host: " + ex.Message); }
            }
        }
    }
}
