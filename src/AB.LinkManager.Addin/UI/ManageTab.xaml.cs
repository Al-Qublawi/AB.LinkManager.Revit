using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Addin.Revit;
using AB.LinkManager.Core;
using Autodesk.Revit.DB;
using Microsoft.Win32;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// "Manage Links": every Revit link in the model, with actions on the selected rows. Each action is
    /// one RevitTask call that returns a result per link, shown in the "Last action" column.
    /// </summary>
    public partial class ManageTab : UserControl
    {
        private LinkSession _session;
        private readonly ObservableCollection<LinkRow> _rows = new ObservableCollection<LinkRow>();

        // Results of the last action, by link element id - kept across the refresh that follows every
        // action (by id, because Reload From can rename a link).
        private Dictionary<long, LinkActionResult> _lastResults = new Dictionary<long, LinkActionResult>();

        public ManageTab()
        {
            InitializeComponent();
            LinkGrid.ItemsSource = _rows;
        }

        internal void Attach(LinkSession session)
        {
            _session = session;
            session.LinksChanged += ShowLinks;
        }

        private void ShowLinks()
        {
            var selectedIds = new HashSet<long>(SelectedLinks().Select(l => l.TypeId));
            string[] words = (FilterBox.Text ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

            _rows.Clear();
            foreach (LinkInfo link in _session.Links)
            {
                var row = new LinkRow(link, _lastResults.TryGetValue(link.TypeId, out LinkActionResult r) ? r : null);
                if (words.All(w => row.SearchText.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) _rows.Add(row);
            }
            foreach (LinkRow row in _rows.Where(r => selectedIds.Contains(r.Link.TypeId))) LinkGrid.SelectedItems.Add(row);

            UnloadForMeButton.IsEnabled = _session.Host.IsWorkshared;
            UpdateCount();
        }

        private List<LinkInfo> SelectedLinks() => LinkGrid.SelectedItems.OfType<LinkRow>().Select(r => r.Link).ToList();

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterHint.Visibility = string.IsNullOrEmpty(FilterBox.Text) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            if (_session != null) ShowLinks();
        }

        private void LinkGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCount();

        private void UpdateCount()
        {
            int broken = _session.Links.Count(l => l.State == LinkState.NotFound);
            CountText.Text = _session.Links.Count + " link(s)" + (broken > 0 ? "  ·  " + broken + " not found" : string.Empty) +
                             "  ·  " + LinkGrid.SelectedItems.Count + " selected";
        }

        // ================================================================== actions

        private async void Refresh_Click(object sender, RoutedEventArgs e) =>
            await _session.RunAsync("Reading the links...", async () =>
            {
                await _session.RefreshAsync();
                _session.SetStatus(_session.Links.Count + " link(s).");
            });

        private async void Reload_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmClearsUndo("Reload")) return;
            await ApplyAsync("Reloading", (doc, ids) => LinkActions.Reload(doc, ids));
        }

        private async void ReloadFrom_Click(object sender, RoutedEventArgs e)
        {
            List<LinkInfo> links = SelectedLinks();
            if (links.Count == 0) { _session.SetStatus("Select the links to reload from ACC first.", true); return; }
            if (!_session.Host.CanLinkFromAcc) { _session.SetStatus(HostModel.NeedsCloudHost, true); return; }

            var dialog = new ReloadFromWindow(_session, links) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Targets.Count == 0) return;
            List<ReloadTarget> targets = dialog.Targets;

            await _session.RunAsync("Reloading " + targets.Count + " link(s) from ACC...", async () =>
            {
                HostModel host = _session.Host;
                List<LinkActionResult> results = await RevitTask.Run(app => LinkActions.ReloadFrom(_session.Doc, host, targets));
                await FinishAsync("Reloaded from ACC", results);
            });
        }

        private async void Unload_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmClearsUndo("Unload (for everyone)")) return;
            await ApplyAsync("Unloading", (doc, ids) => LinkActions.Unload(doc, ids, forMeOnly: false));
        }

        private async void UnloadForMe_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmClearsUndo("Unload for me")) return;
            await ApplyAsync("Unloading for you", (doc, ids) => LinkActions.Unload(doc, ids, forMeOnly: true));
        }

        private async void Workset_Click(object sender, RoutedEventArgs e)
        {
            if (!_session.Host.IsWorkshared) { _session.SetStatus("This model is not workshared.", true); return; }
            List<LinkInfo> links = SelectedLinks();
            if (links.Count == 0) { _session.SetStatus("Select the links first.", true); return; }

            string name = Prompt.Text(_session.Window, "Workset for links",
                "Put the " + links.Count + " selected link(s) - type and placed instances - on this workset. A new name creates the workset:",
                links[0].Workset, _session.Host.Worksets);
            if (string.IsNullOrWhiteSpace(name)) return;
            await ApplyAsync("Setting the workset", (doc, ids) => LinkActions.SetWorkset(doc, ids, name));
        }

        private async void Pin_Click(object sender, RoutedEventArgs e) => await ApplyAsync("Pinning", (doc, ids) => LinkActions.SetPinned(doc, ids, true));
        private async void Unpin_Click(object sender, RoutedEventArgs e) => await ApplyAsync("Unpinning", (doc, ids) => LinkActions.SetPinned(doc, ids, false));
        private async void Overlay_Click(object sender, RoutedEventArgs e) => await ApplyAsync("Setting Overlay", (doc, ids) => LinkActions.SetAttachment(doc, ids, false));
        private async void Attachment_Click(object sender, RoutedEventArgs e) => await ApplyAsync("Setting Attachment", (doc, ids) => LinkActions.SetAttachment(doc, ids, true));

        private async void Remove_Click(object sender, RoutedEventArgs e)
        {
            List<LinkInfo> links = SelectedLinks();
            if (links.Count == 0) { _session.SetStatus("Select the links to remove first.", true); return; }
            string names = string.Join(Environment.NewLine, links.Take(12).Select(l => "  " + l.Name)) + (links.Count > 12 ? Environment.NewLine + "  ..." : string.Empty);
            if (!Prompt.Confirm(_session.Window, "Remove links",
                "Remove " + links.Count + " link(s) and every placed copy from this model?" + Environment.NewLine + Environment.NewLine + names +
                Environment.NewLine + Environment.NewLine + "One Ctrl+Z in Revit brings them back.")) return;
            await ApplyAsync("Removing", (doc, ids) => LinkActions.Remove(doc, ids));
        }

        private async void Select_Click(object sender, RoutedEventArgs e)
        {
            List<long> ids = SelectedLinks().Select(l => l.TypeId).ToList();
            if (ids.Count == 0) { _session.SetStatus("Select the links first.", true); return; }
            await _session.RunAsync("Selecting...", async () =>
            {
                int count = await RevitTask.Run(app =>
                {
                    var uidoc = app.ActiveUIDocument;
                    if (uidoc == null || !uidoc.Document.Equals(_session.Doc))
                        throw new InvalidOperationException("Switch Revit to \"" + _session.Host.Title + "\" first - selection works in the active model.");
                    return LinkActions.Select(uidoc, ids);
                });
                _session.SetStatus(count + " placed link(s) selected in Revit.");
            });
        }

        private void SavePreset_Click(object sender, RoutedEventArgs e)
        {
            List<LinkInfo> cloud = SelectedLinks().Where(l => l.Source == LinkSource.Cloud).ToList();
            if (cloud.Count == 0)
            {
                _session.SetStatus("Select ACC (cloud) links first - a preset saves cloud links so another model can link the same ones.", true);
                return;
            }

            // Each model keeps the workset it is on here, so applying the preset elsewhere rebuilds the same set-up.
            var preset = new LinkPreset { Options = UserSettings.LinkOptions };
            foreach (LinkInfo link in cloud)
            {
                preset.Models.Add(new PresetModel
                {
                    Name = link.Name,
                    ProjectName = link.CloudProjectName ?? string.Empty,
                    Region = link.Region,
                    ProjectGuid = link.ProjectGuid,
                    ModelGuid = link.ModelGuid,
                    AccProjectId = link.AccProjectId,
                    AccItemId = link.AccItemId,
                    FolderPath = FolderOf(link.Path),
                    Workset = (link.InstanceWorksets.Split(';').FirstOrDefault() ?? link.Workset).Trim()
                });
            }
            PresetStore.SaveWithPrompt(_session, preset);
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog { Filter = "CSV for Excel (*.csv)|*.csv", FileName = "Links - " + _session.Host.Title + ".csv" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                Csv.Write(dialog.FileName,
                    new[] { "Link", "Status", "Source", "Path", "Type workset", "Instance worksets", "Placed", "Pinned", "Reference", "Project GUID", "Model GUID" },
                    _session.Links.Select(l => new[]
                    {
                        l.Name, l.StateText, l.Source.ToString(), l.Path, l.Workset, l.InstanceWorksets,
                        l.InstanceCount.ToString(), l.PinnedText, l.Attachment ? "Attachment" : "Overlay", l.ProjectGuid, l.ModelGuid
                    }));
                _session.SetStatus("Exported " + _session.Links.Count + " link(s) to " + dialog.FileName);
            }
            catch (Exception ex) { _session.SetStatus("Not exported: " + ex.Message, true); }
        }

        // ================================================================== helpers

        /// <summary>Runs an action on the selected links through RevitTask, then shows a result per link.</summary>
        private async Task ApplyAsync(string verb, Func<Document, List<long>, List<LinkActionResult>> action)
        {
            List<long> ids = SelectedLinks().Select(l => l.TypeId).ToList();
            if (ids.Count == 0) { _session.SetStatus("Select the links first (Ctrl+A selects all).", true); return; }

            await _session.RunAsync(verb + " " + ids.Count + " link(s)...", async () =>
            {
                _session.EnsureDocument();
                List<LinkActionResult> results = await RevitTask.Run(app => action(_session.Doc, ids));
                await FinishAsync(verb, results);
            });
        }

        private async Task FinishAsync(string verb, List<LinkActionResult> results)
        {
            _lastResults = results.Where(r => r.TypeId >= 0).GroupBy(r => r.TypeId).ToDictionary(g => g.Key, g => g.Last());
            await _session.RefreshAsync();

            int failed = results.Count(r => !r.Ok);
            string summary = verb + ": " + (results.Count - failed) + " done" + (failed > 0 ? ", " + failed + " failed - see Last action" : string.Empty) + ".";
            // A failure without a link name (e.g. "not workshared") is the whole answer.
            LinkActionResult general = results.FirstOrDefault(r => r.TypeId < 0);
            _session.SetStatus(general != null ? general.Message : summary, failed > 0);
            foreach (LinkActionResult r in results) Log.Info(verb + ": " + r);
        }

        /// <summary>"Autodesk Docs://Project/Folder/Sub/Model.rvt" -> "Folder / Sub".</summary>
        private static string FolderOf(string cloudPath)
        {
            string project = ModelNames.CloudProjectName(cloudPath);
            if (project == null) return string.Empty;
            string rest = cloudPath.Substring(cloudPath.IndexOf("://", StringComparison.Ordinal) + 3 + project.Length).Trim('/');
            int slash = rest.LastIndexOf('/');
            return slash < 0 ? string.Empty : rest.Substring(0, slash).Replace("/", " / ");
        }

        private bool ConfirmClearsUndo(string action)
        {
            if (SelectedLinks().Count == 0) return true; // ApplyAsync explains
            return Prompt.Confirm(_session.Window, action,
                action + " " + SelectedLinks().Count + " link(s)?" + Environment.NewLine + Environment.NewLine +
                "Revit clears its Undo history when links are loaded or unloaded - earlier steps cannot be undone afterwards.");
        }
    }

    /// <summary>One link row; LinkInfo plus the result of the last action on it.</summary>
    internal sealed class LinkRow
    {
        public LinkRow(LinkInfo link, LinkActionResult result)
        {
            Link = link;
            Result = result?.Message ?? string.Empty;
            ResultOk = result?.Ok;
        }

        public LinkInfo Link { get; }
        public string Name => Link.Name;
        public string StateText => Link.StateText;
        public string SourceText => Link.Source == LinkSource.Cloud ? "ACC" : Link.Source.ToString();
        public string Path => Link.Path;
        public string WorksetText => string.IsNullOrEmpty(Link.InstanceWorksets) || Link.InstanceWorksets == Link.Workset
            ? Link.Workset : Link.InstanceWorksets + "  (type: " + Link.Workset + ")";
        public int InstanceCount => Link.InstanceCount;
        public string PinnedText => Link.PinnedText;
        public string ReferenceText => Link.Attachment ? "Attachment" : "Overlay";
        public string Result { get; }
        public bool? ResultOk { get; }

        public string SearchText => string.Join(" ", Name, StateText, SourceText, Path, WorksetText);
    }
}
