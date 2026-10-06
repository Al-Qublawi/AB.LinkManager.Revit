using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ABAdvTools;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// "Presets": saved link sets (*.ablinks) in a folder the user chooses. Shows each preset's models
    /// with their state in this model and links the missing ones with the preset's own options.
    /// </summary>
    public partial class PresetsTab : UserControl
    {
        private LinkSession _session;
        private readonly ObservableCollection<PresetRow> _models = new ObservableCollection<PresetRow>();

        public PresetsTab()
        {
            InitializeComponent();
            ModelGrid.ItemsSource = _models;
        }

        internal void Attach(LinkSession session)
        {
            _session = session;
            session.LinksChanged += ShowSelected;
        }

        /// <summary>Re-reads the presets folder, keeping the selection where possible.</summary>
        internal void Reload()
        {
            string folder = UserSettings.PresetFolder;
            FolderText.Text = folder;
            string selected = (PresetList.SelectedItem as PresetFile)?.Path;

            var files = new List<PresetFile>();
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (string path in Directory.GetFiles(folder, "*" + LinkPreset.FileExtension).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        try { files.Add(new PresetFile(path, LinkPreset.Load(path))); }
                        catch (Exception ex) { Log.Warn("Preset " + path + " not read: " + ex.Message); files.Add(PresetFile.Broken(path, ex.Message)); }
                    }
                }
            }
            catch (Exception ex) { _session?.SetStatus("Presets folder not read: " + ex.Message, true); }

            PresetList.ItemsSource = files;
            PresetList.SelectedItem = files.FirstOrDefault(f => f.Path == selected) ?? files.FirstOrDefault();
            if (files.Count == 0) ShowSelected();
        }

        private void PresetList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelected();

        private void ShowSelected()
        {
            _models.Clear();
            var file = PresetList.SelectedItem as PresetFile;
            LinkPreset preset = file?.Preset;
            if (preset == null)
            {
                OptionsText.Text = file?.Problem ?? "No preset selected.";
                LinkButton.IsEnabled = false;
                return;
            }

            LinkOptions o = preset.Options;
            OptionsText.Text = (preset.Description.Length > 0 ? preset.Description + Environment.NewLine : string.Empty) +
                LinkOptions.Describe(o.Placement) + "  ·  " + (o.Attachment ? "Attachment" : "Overlay") + "  ·  " + (o.Pin ? "pinned" : "not pinned") +
                "  ·  workset: " + (o.WorksetMode == WorksetMode.Pattern ? "pattern " + o.WorksetPattern : o.WorksetMode == WorksetMode.Named ? o.WorksetName : "active");

            foreach (PresetModel m in preset.Models)
            {
                LinkInfo linked = _session.FindLink(m.ProjectGuid, m.ModelGuid, m.Name);
                string workset = m.Workset.Length > 0 ? m.Workset : _session.WorksetFor(o, m.Name, LastFolder(m.FolderPath), m.ProjectName);
                _models.Add(new PresetRow(m, workset, linked));
            }
            int missing = _models.Count(r => r.CanLink);
            LinkButton.Content = missing == 0 ? "All models are linked" : "Link the " + missing + " missing model(s)";
            LinkButton.IsEnabled = missing > 0 && _session.Host.CanLinkFromAcc;
            LinkButton.ToolTip = _session.Host.CanLinkFromAcc ? null : Revit.HostModel.NeedsCloudHost;
        }

        private async void Link_Click(object sender, RoutedEventArgs e)
        {
            LinkPreset preset = (PresetList.SelectedItem as PresetFile)?.Preset;
            List<PresetRow> rows = _models.Where(r => r.CanLink).ToList();
            if (preset == null || rows.Count == 0) return;

            var requests = rows.Select(r => r.ToRequest()).ToList();
            var rowOf = requests.Select((req, i) => new { req, row = rows[i] }).ToDictionary(x => x.req, x => x.row);

            await _session.RunAsync("Linking " + rows.Count + " model(s) from " + preset.Name + "...", async () =>
            {
                await _session.LinkAsync(requests, preset.Options, request => rowOf[request].Show(request));
                int linked = requests.Count(r => r.Outcome == LinkOutcome.Linked);
                int failed = requests.Count(r => r.Outcome == LinkOutcome.Failed);
                _session.SetStatus(preset.Name + ": linked " + linked + (failed > 0 ? ", failed " + failed + " (see the list)" : string.Empty) + ".", failed > 0);
            }, stoppable: true);

            // Keep the results on screen; ShowSelected (after LinksChanged) rebuilt rows - re-show outcomes.
            foreach (LinkRequest r in requests)
            {
                PresetRow row = _models.FirstOrDefault(m => m.Model.ModelGuid == r.ModelGuid);
                row?.Show(r);
            }
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (!(PresetList.SelectedItem is PresetFile file)) return;
            if (!Prompt.Confirm(_session.Window, "Delete preset", "Delete the preset \"" + file.Name + "\"?" + Environment.NewLine + file.Path)) return;
            try
            {
                File.Delete(file.Path);
                Reload();
                _session.SetStatus("Preset deleted.");
            }
            catch (Exception ex) { _session.SetStatus("Not deleted: " + ex.Message, true); }
        }

        private void ChangeFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Folder for AB Link Manager presets (a shared folder lets a team use the same presets)",
                SelectedPath = UserSettings.PresetFolder
            })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                UserSettings.PresetFolder = dialog.SelectedPath;
                UserSettings.Save();
            }
            Reload();
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e) => AdvToolsBrand.OpenFolder(UserSettings.PresetFolder);

        private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

        private static string LastFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            int slash = path.LastIndexOf('/');
            return (slash >= 0 ? path.Substring(slash + 1) : path).Trim();
        }
    }

    /// <summary>A preset file in the list (or one that could not be read).</summary>
    internal sealed class PresetFile
    {
        public PresetFile(string path, LinkPreset preset)
        {
            Path = path;
            Preset = preset;
            Name = preset.Name;
            Summary = preset.Models.Count + " model(s)" +
                      (preset.SavedUtc > DateTime.MinValue ? "  ·  " + preset.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty) +
                      (preset.SavedBy.Length > 0 ? "  ·  " + preset.SavedBy : string.Empty);
        }

        private PresetFile(string path, string problem)
        {
            Path = path;
            Name = System.IO.Path.GetFileNameWithoutExtension(path);
            Summary = "Cannot be read";
            Problem = "This preset file cannot be read: " + problem;
        }

        public static PresetFile Broken(string path, string problem) => new PresetFile(path, problem);

        public string Path { get; }
        public LinkPreset Preset { get; }
        public string Name { get; }
        public string Summary { get; }
        public string Problem { get; }
    }

    /// <summary>One model of a preset, with its state in this model.</summary>
    internal sealed class PresetRow : Observable
    {
        private string _stateText;
        private LinkOutcome _outcome;

        public PresetRow(PresetModel model, string workset, LinkInfo linked)
        {
            Model = model;
            Workset = workset;
            CanLink = model.HasCloudIdentity && linked == null;
            _stateText = !model.HasCloudIdentity ? "No cloud identity in the preset - cannot link"
                       : linked != null ? "Linked" + (ModelNames.Same(linked.Name, model.Name) ? string.Empty : " as " + linked.Name)
                       : "Missing - will be linked";
            _outcome = linked != null ? LinkOutcome.Linked : LinkOutcome.Pending;
        }

        public PresetModel Model { get; }
        public string Name => Model.Name;
        public string ProjectName => Model.ProjectName;
        public string Workset { get; }
        public bool CanLink { get; }

        public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
        public LinkOutcome Outcome { get => _outcome; private set => Set(ref _outcome, value); }

        public LinkRequest ToRequest() => new LinkRequest
        {
            Name = Model.Name,
            FolderPath = Model.FolderPath,
            ProjectName = Model.ProjectName,
            Region = Model.Region,
            ProjectGuid = Model.ProjectGuid,
            ModelGuid = Model.ModelGuid,
            Workset = Workset
        };

        public void Show(LinkRequest request)
        {
            Outcome = request.Outcome;
            StateText = request.Outcome == LinkOutcome.Running ? "Linking..." : request.Message;
        }
    }
}
