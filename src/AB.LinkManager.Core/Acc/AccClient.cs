using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace AB.LinkManager.Core.Acc
{
    /// <summary>
    /// Reads hubs, projects, folders and Revit models from Autodesk Construction Cloud through the APS
    /// Data Management REST API, with the signed-in user's own token and permissions.
    ///
    /// The client knows nothing about Revit: it asks <c>getToken</c> for a bearer token before every
    /// request (Revit refreshes the session token by itself, so it is never cached here). Inside Revit
    /// the token comes from AutodeskSession; elsewhere any OAuth token with data:read will do.
    ///
    ///     using (var acc = new AccClient(() => token, "MyTool/1.0"))
    ///     {
    ///         var project = await acc.FindProjectByNameAsync("My Project");
    ///         var top = await acc.GetTopFoldersAsync(project);
    ///         var models = await acc.GetModelsBelowAsync(top[0]);
    ///     }
    ///
    /// Folder listings are cached for the life of the client; ClearCache() forgets them.
    /// Originally written by Zhequan Zhang for BIM Link Manager; restructured for AB Link Manager.
    /// </summary>
    public sealed class AccClient : IDisposable
    {
        private const string BaseUrl = "https://developer.api.autodesk.com/";
        private const int ParallelFolderReads = 6;

        private readonly HttpClient _http;
        private readonly Func<string> _getToken;
        private readonly ConcurrentDictionary<string, AccFolderContents> _folderCache =
            new ConcurrentDictionary<string, AccFolderContents>(StringComparer.Ordinal);

        private readonly Action _tokenRejected;

        /// <param name="getToken">Returns a bearer token; called before every request, from any thread.</param>
        /// <param name="userAgent">Identifies the calling tool in APS logs.</param>
        /// <param name="tokenRejected">Called when ACC answers 401, before one retry - a token provider that
        /// caches can drop its copy here.</param>
        public AccClient(Func<string> getToken, string userAgent, Action tokenRejected = null)
        {
            _getToken = getToken ?? throw new ArgumentNullException(nameof(getToken));
            _tokenRejected = tokenRejected;
            _http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(60) };
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.api+json"));
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (!string.IsNullOrEmpty(userAgent)) _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }

        public void ClearCache() => _folderCache.Clear();

        // ================================================================== hubs and projects

        public async Task<List<AccHub>> GetHubsAsync(CancellationToken ct = default)
        {
            var hubs = new List<AccHub>();
            foreach (object page in await GetPagesAsync("project/v1/hubs", ct).ConfigureAwait(false))
                hubs.AddRange(AccParser.Hubs(page));
            return hubs;
        }

        public async Task<List<AccProject>> GetProjectsAsync(AccHub hub, CancellationToken ct = default)
        {
            var projects = new List<AccProject>();
            if (hub == null) return projects;
            string url = "project/v1/hubs/" + Uri.EscapeDataString(hub.Id) + "/projects";
            foreach (object page in await GetPagesAsync(url, ct).ConfigureAwait(false))
                projects.AddRange(AccParser.Projects(page, hub));
            return projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The project with this name in any hub the user can see, or null. Revit's cloud path names
        /// the project but not the hub, and Revit's project GUID is not the APS project id, so the name
        /// is the dependable key. Never falls back to "the first project": a wrong project means wrong
        /// model GUIDs and links that cannot be found.
        /// </summary>
        public async Task<AccProject> FindProjectByNameAsync(string projectName, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(projectName)) return null;
            foreach (AccHub hub in await GetHubsAsync(ct).ConfigureAwait(false))
            {
                foreach (AccProject project in await GetProjectsAsync(hub, ct).ConfigureAwait(false))
                {
                    if (string.Equals(project.Name, projectName.Trim(), StringComparison.OrdinalIgnoreCase)) return project;
                }
            }
            return null;
        }

        // ================================================================== folders and models

        public async Task<List<AccFolder>> GetTopFoldersAsync(AccProject project, CancellationToken ct = default)
        {
            if (project == null) return new List<AccFolder>();
            string url = "project/v1/hubs/" + Uri.EscapeDataString(project.HubId)
                + "/projects/" + Uri.EscapeDataString(project.Id) + "/topFolders";
            var folders = new List<AccFolder>();
            foreach (object page in await GetPagesAsync(url, ct).ConfigureAwait(false))
                folders.AddRange(AccParser.Folders(page, project, null));
            return folders;
        }

        /// <summary>
        /// A folder by its path from a top folder, e.g. "Project Files/Design/Arch" (case-insensitive,
        /// "/" between levels). Reads one folder per level - no tree walk. Null when a level is missing.
        /// </summary>
        public async Task<AccFolder> FindFolderAsync(AccProject project, string path, CancellationToken ct = default)
        {
            string[] parts = (path ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            if (project == null || parts.Length == 0) return null;

            AccFolder folder = (await GetTopFoldersAsync(project, ct).ConfigureAwait(false))
                .FirstOrDefault(f => string.Equals(f.Name, parts[0], StringComparison.OrdinalIgnoreCase));
            for (int i = 1; i < parts.Length && folder != null; i++)
            {
                AccFolderContents contents = await GetFolderContentsAsync(folder, ct).ConfigureAwait(false);
                folder = contents.Folders.FirstOrDefault(f => string.Equals(f.Name, parts[i], StringComparison.OrdinalIgnoreCase));
            }
            return folder;
        }

        /// <summary>Subfolders and .rvt models directly inside a folder (cached).</summary>
        public async Task<AccFolderContents> GetFolderContentsAsync(AccFolder folder, CancellationToken ct = default)
        {
            if (folder?.Project == null) return new AccFolderContents();
            if (_folderCache.TryGetValue(folder.Id, out AccFolderContents cached)) return cached;

            string url = "data/v1/projects/" + Uri.EscapeDataString(folder.Project.Id)
                + "/folders/" + Uri.EscapeDataString(folder.Id) + "/contents";
            var contents = new AccFolderContents();
            foreach (object page in await GetPagesAsync(url, ct).ConfigureAwait(false))
                AccParser.FolderContents(page, folder, contents);

            contents.Folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            contents.Models.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _folderCache[folder.Id] = contents;
            return contents;
        }

        /// <summary>
        /// Every .rvt model in a folder and all its subfolders.
        ///
        /// Folders are read a few at a time in parallel, and each folder's models are reported through
        /// <paramref name="progress"/> as soon as they arrive, so a window can show them while the rest is
        /// still being read. Large ACC projects hold thousands of folders and APS has no recursive listing
        /// that also returns folder paths (its folder search returns only the parent folder's id), so a
        /// whole-project walk takes minutes - stream it, and cancel through <paramref name="ct"/>.
        /// Folder listings are cached, so a second walk of the same tree is instant.
        /// </summary>
        public async Task<List<AccModel>> GetModelsBelowAsync(AccFolder root, IProgress<FolderScan> progress = null, CancellationToken ct = default)
        {
            var models = new ConcurrentBag<AccModel>();
            var pending = new List<AccFolder> { root };
            int read = 0;
            using (var gate = new SemaphoreSlim(ParallelFolderReads))
            {
                while (pending.Count > 0)
                {
                    var next = new ConcurrentBag<AccFolder>();
                    await Task.WhenAll(pending.Select(async folder =>
                    {
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            AccFolderContents contents = await GetFolderContentsAsync(folder, ct).ConfigureAwait(false);
                            foreach (AccModel m in contents.Models) models.Add(m);
                            foreach (AccFolder f in contents.Folders) next.Add(f);
                            progress?.Report(new FolderScan(Interlocked.Increment(ref read), models.Count, contents.Models));
                        }
                        finally { gate.Release(); }
                    })).ConfigureAwait(false);
                    pending = next.ToList();
                }
            }
            return models
                .OrderBy(m => m.Folder?.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // ================================================================== versions

        /// <summary>A version by its id (URN) - tells which item it belongs to and its number.</summary>
        public async Task<AccVersion> GetVersionAsync(string projectId, string versionId, CancellationToken ct = default)
        {
            string url = "data/v1/projects/" + Uri.EscapeDataString(projectId) + "/versions/" + Uri.EscapeDataString(versionId);
            return AccParser.Version(Json.Get(await GetJsonAsync(url, ct).ConfigureAwait(false), "data"));
        }

        /// <summary>The latest version of an item.</summary>
        public async Task<AccVersion> GetTipAsync(string projectId, string itemId, CancellationToken ct = default)
        {
            string url = "data/v1/projects/" + Uri.EscapeDataString(projectId) + "/items/" + Uri.EscapeDataString(itemId) + "/tip";
            AccVersion tip = AccParser.Version(Json.Get(await GetJsonAsync(url, ct).ConfigureAwait(false), "data"));
            if (tip != null && string.IsNullOrEmpty(tip.ItemId)) tip.ItemId = itemId;
            return tip;
        }

        // ================================================================== HTTP

        /// <summary>Follows links.next until the last page.</summary>
        private async Task<List<object>> GetPagesAsync(string url, CancellationToken ct)
        {
            var pages = new List<object>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (!string.IsNullOrEmpty(url) && seen.Add(url))
            {
                object page = await GetJsonAsync(url, ct).ConfigureAwait(false);
                pages.Add(page);
                url = AccParser.NextPage(page);
            }
            return pages;
        }

        private async Task<object> GetJsonAsync(string url, CancellationToken ct)
        {
            for (int attempt = 1; ; attempt++)
            {
                string token = GetToken();
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    HttpResponseMessage response;
                    try
                    {
                        response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                    }
                    catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
                    {
                        throw new AccException("ACC did not answer in time. Check the internet connection and try again.", 0, ex);
                    }
                    catch (HttpRequestException ex)
                    {
                        throw new AccException("Could not reach ACC: " + ex.Message, 0, ex);
                    }

                    using (response)
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        int status = (int)response.StatusCode;

                        // Token expired between reads: get a fresh one and try once more.
                        if (status == 401 && attempt == 1 && _tokenRejected != null)
                        {
                            _tokenRejected();
                            continue;
                        }

                        // Rate limited: wait as told (or a little) and retry a few times.
                        if (status == 429 && attempt < 4)
                        {
                            TimeSpan wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * attempt);
                            await Task.Delay(wait, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (!response.IsSuccessStatusCode) throw new AccException(Explain(status, url, body), status);

                        try { return Json.Parse(body); }
                        catch (FormatException ex) { throw new AccException("ACC sent a reply that is not valid JSON (" + url + ").", status, ex); }
                    }
                }
            }
        }

        private string GetToken()
        {
            string token;
            try { token = _getToken(); }
            catch (Exception ex) { throw new AccException(ex.Message, 0, ex); }
            if (string.IsNullOrWhiteSpace(token))
                throw new AccException("You are not signed in to Autodesk. Sign in from Revit (top right corner), then try again.");
            return token;
        }

        private static string Explain(int status, string url, string body)
        {
            switch (status)
            {
                case (int)HttpStatusCode.Unauthorized:
                    return "ACC refused the sign-in (401). Sign out of Autodesk in Revit, sign in again, and retry.";
                case (int)HttpStatusCode.Forbidden:
                    return "You do not have permission to see this in ACC (403).";
                case (int)HttpStatusCode.NotFound:
                    return "ACC could not find it (404) - it may have been moved or deleted.";
                default:
                    string detail = string.IsNullOrEmpty(body) ? string.Empty : ": " + (body.Length > 300 ? body.Substring(0, 300) + "..." : body);
                    return "ACC answered " + status.ToString(CultureInfo.InvariantCulture) + " for " + url + detail;
            }
        }

        public void Dispose() => _http.Dispose();
    }

    /// <summary>
    /// Turns APS JSON:API replies into data classes. Separate from the HTTP code so it can be tested
    /// with recorded replies.
    /// </summary>
    internal static class AccParser
    {
        public static IEnumerable<AccHub> Hubs(object page)
        {
            foreach (object el in Json.Arr(page, "data"))
            {
                string id = Json.Str(el, "id");
                if (string.IsNullOrEmpty(id)) continue;
                yield return new AccHub
                {
                    Id = id,
                    Name = Json.Str(el, "attributes", "name"),
                    Region = Json.Str(el, "attributes", "region")
                };
            }
        }

        public static IEnumerable<AccProject> Projects(object page, AccHub hub)
        {
            foreach (object el in Json.Arr(page, "data"))
            {
                string id = Json.Str(el, "id");
                if (string.IsNullOrEmpty(id)) continue;
                yield return new AccProject
                {
                    Id = id,
                    Name = Json.Str(el, "attributes", "name"),
                    HubId = hub.Id,
                    HubName = hub.Name,
                    Region = hub.Region
                };
            }
        }

        public static IEnumerable<AccFolder> Folders(object page, AccProject project, AccFolder parent)
        {
            foreach (object el in Json.Arr(page, "data"))
            {
                if (Json.Str(el, "type") != "folders") continue;
                AccFolder folder = Folder(el, project, parent);
                if (folder != null) yield return folder;
            }
        }

        /// <summary>
        /// Adds one page of a folder listing to <paramref name="into"/>. Items carry only a pointer to
        /// their tip version; the version itself (name, size, cloud GUIDs) is in "included".
        /// </summary>
        public static void FolderContents(object page, AccFolder folder, AccFolderContents into)
        {
            var versions = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (object v in Json.Arr(page, "included"))
            {
                string id = Json.Str(v, "id");
                if (Json.Str(v, "type") == "versions" && !string.IsNullOrEmpty(id)) versions[id] = v;
            }

            foreach (object el in Json.Arr(page, "data"))
            {
                string type = Json.Str(el, "type");
                if (type == "folders")
                {
                    AccFolder sub = Folder(el, folder.Project, folder);
                    if (sub != null) into.Folders.Add(sub);
                    continue;
                }
                if (type != "items") continue;

                string itemId = Json.Str(el, "id");
                string tipId = Json.Str(el, "relationships", "tip", "data", "id");
                if (string.IsNullOrEmpty(itemId) || tipId == null || !versions.TryGetValue(tipId, out object version)) continue;

                AccModel model = Model(itemId, version, folder);
                if (model != null) into.Models.Add(model);
            }
        }

        public static AccModel Model(string itemId, object version, AccFolder folder)
        {
            string name = Json.Str(version, "attributes", "name") ?? Json.Str(version, "attributes", "displayName");
            if (string.IsNullOrEmpty(name) || !name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) return null;

            return new AccModel
            {
                ItemId = itemId,
                VersionId = Json.Str(version, "id"),
                VersionNumber = (int)(Json.Long(version, "attributes", "versionNumber") ?? 0),
                Name = name,
                SizeBytes = Json.Long(version, "attributes", "storageSize") ?? 0,
                ModifiedUtc = Date(Json.Str(version, "attributes", "lastModifiedTime")),
                ModifiedBy = Json.Str(version, "attributes", "lastModifiedUserName"),
                ProjectGuid = Json.Str(version, "attributes", "extension", "data", "projectGuid"),
                ModelGuid = Json.Str(version, "attributes", "extension", "data", "modelGuid"),
                ModelType = Json.Str(version, "attributes", "extension", "data", "modelType"),
                RevitVersion = (int)(Json.Long(version, "attributes", "extension", "data", "revitProjectVersion") ?? 0),
                OriginalItemId = Json.Str(version, "attributes", "extension", "data", "originalItemUrn"),
                Folder = folder
            };
        }

        public static AccVersion Version(object data)
        {
            if (data == null) return null;
            return new AccVersion
            {
                Id = Json.Str(data, "id"),
                ItemId = Json.Str(data, "relationships", "item", "data", "id"),
                VersionNumber = (int)(Json.Long(data, "attributes", "versionNumber") ?? 0),
                ModifiedUtc = Date(Json.Str(data, "attributes", "lastModifiedTime"))
            };
        }

        /// <summary>links.next is a string in some APS replies and {"href": ...} in others.</summary>
        public static string NextPage(object page)
        {
            object next = Json.Get(page, "links", "next");
            return next as string ?? Json.Str(next, "href");
        }

        private static AccFolder Folder(object el, AccProject project, AccFolder parent)
        {
            string id = Json.Str(el, "id");
            if (string.IsNullOrEmpty(id)) return null;
            return new AccFolder
            {
                Id = id,
                Name = Json.Str(el, "attributes", "displayName") ?? Json.Str(el, "attributes", "name"),
                Project = project,
                Parent = parent
            };
        }

        private static DateTime Date(string text) =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime d)
                ? d : DateTime.MinValue;
    }
}
