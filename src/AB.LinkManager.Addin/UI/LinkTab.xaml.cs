using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;
using AB.LinkManager.Core.Acc;
using Microsoft.Win32;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// "Link from ACC": tick models in the browser, add them to the list, choose how to link (placement,
    /// overlay/attachment, pin, workset rule), and link them all as one Undo step.
    /// </summary>
    public partial class LinkTab : UserControl
    {
        private LinkSession _session;
        private bool _ready; // ignore option events raised while the controls are being filled
        private readonly ObservableCollection<QueueRow> _queue = new ObservableCollection<QueueRow>();

        public LinkTab()
        {
            InitializeComponent();
            QueueGrid.ItemsSource = _queue;

            foreach (LinkPlacement p in Enum.GetValues(typeof(LinkPlacement)))
                PlacementBox.Items.Add(new ComboBoxItem { Content = LinkOptions.Describe(p), Tag = p });

            foreach (string token in WorksetPattern.Tokens)
            {
                var button = new Button { Content = token, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 4, 4), MinHeight = 20, FontSize = 11 };
                button.Click += (s, e) => InsertToken(token);
                TokenPanel.Children.Add(button);
            }

            _queue.CollectionChanged += (s, e) => UpdateButtons();
        }

        internal void Attach(LinkSession session)
        {
            _session = session;
            Browser.Attach(session);
            Browser.TicksChanged += UpdateButtons;
            session.LinksChanged += OnLinksChanged;
            ShowOptions(UserSettings.LinkOptions);
            _ready = true;
            UpdateButtons();
        }

        internal async System.Threading.Tasks.Task InitializeAsync() => await Browser.InitializeAsync();

        internal void SaveSettings() => UserSettings.LinkOptions = CurrentOptions();

        private void OnLinksChanged()
        {
            Browser.RefreshLinkedState();
            HostBanner.Visibility = _session.Host.CanLinkFromAcc ? Visibility.Collapsed : Visibility.Visible;
            HostBannerText.Text = Revit.HostModel.NeedsCloudHost + " You can still browse ACC, prepare the list and save it as a preset.";

            bool workshared = _session.Host.IsWorkshared;
            WorksetPanel.Visibility = workshared ? Visibility.Visible : Visibility.Collapsed;
            NotWorksharedText.Visibility = workshared ? Visibility.Collapsed : Visibility.Visible;
            ActiveRadio.Content = "The active workset" + (string.IsNullOrEmpty(_session.Host.ActiveWorkset) ? string.Empty : " (" + _session.Host.ActiveWorkset + ")");

            string typed = NamedBox.Text;
            NamedBox.ItemsSource = _session.Host.Worksets;
            NamedBox.Text = typed;
            UpdateWorksets();
        }

        // ================================================================== the list

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            int added = 0;
            foreach (AccModel model in Browser.TickedModels)
            {
                if (_queue.Any(r => r.ModelGuid == model.ModelGuid && r.ProjectGuid == model.ProjectGuid)) continue;
                _queue.Add(QueueRow.From(model));
                added++;
            }
            Browser.ClearTicks();
            UpdateWorksets();
            _session.SetStatus(added == 0 ? "Those models are already in the list." : added + " model(s) added to the list.");
        }

        private void RemoveSelected_Click(object sender, RoutedEventArgs e)
        {
            foreach (QueueRow row in QueueGrid.SelectedItems.OfType<QueueRow>().ToList()) _queue.Remove(row);
        }

        private void QueueGrid_KeyDown(object sender, KeyEventArgs e)
        {
            // Delete removes rows - but not while a workset cell is being edited.
            if (e.Key == Key.Delete && !(e.OriginalSource is TextBox)) RemoveSelected_Click(sender, e);
        }

        private void Clear_Click(object sender, RoutedEventArgs e) => _queue.Clear();

        private void UpdateButtons()
        {
            if (!_ready) return;
            int ticked = Browser.TickedModels.Count;
            AddButton.Content = ticked == 0 ? "Add ticked to the list" : "Add " + ticked + " ticked to the list";
            AddButton.IsEnabled = ticked > 0;

            int toLink = _queue.Count(r => r.Outcome != LinkOutcome.Linked && r.Outcome != LinkOutcome.Skipped);
            LinkButton.Content = toLink == 1 ? "Link 1 model" : "Link " + toLink + " models";
            LinkButton.IsEnabled = toLink > 0 && PatternProblem.Text.Length == 0 && _session.Host.CanLinkFromAcc;
        }

        // ================================================================== options

        private void ShowOptions(LinkOptions o)
        {
            PlacementBox.SelectedItem = PlacementBox.Items.OfType<ComboBoxItem>().First(i => (LinkPlacement)i.Tag == o.Placement);
            (o.Attachment ? AttachmentRadio : OverlayRadio).IsChecked = true;
            PinBox.IsChecked = o.Pin;
            NamedBox.Text = o.WorksetName;
            PatternBox.Text = o.WorksetPattern;
            (o.WorksetMode == WorksetMode.Named ? NamedRadio : o.WorksetMode == WorksetMode.Pattern ? PatternRadio : ActiveRadio).IsChecked = true;
        }

        private LinkOptions CurrentOptions() => new LinkOptions
        {
            Placement = (PlacementBox.SelectedItem as ComboBoxItem)?.Tag is LinkPlacement p ? p : LinkPlacement.InternalOrigin,
            Attachment = AttachmentRadio.IsChecked == true,
            Pin = PinBox.IsChecked == true,
            WorksetMode = NamedRadio.IsChecked == true ? WorksetMode.Named : PatternRadio.IsChecked == true ? WorksetMode.Pattern : WorksetMode.Active,
            WorksetName = NamedBox.Text ?? string.Empty,
            WorksetPattern = PatternBox.Text ?? string.Empty
        };

        private void Options_Changed(object sender, RoutedEventArgs e) => UpdateWorksets();

        private void PatternBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateWorksets();

        private void DefaultPattern_Click(object sender, RoutedEventArgs e)
        {
            PatternBox.Text = WorksetPattern.Default;
            PatternRadio.IsChecked = true;
        }

        private void InsertToken(string token)
        {
            int at = PatternBox.CaretIndex;
            PatternBox.Text = PatternBox.Text.Insert(at, token);
            PatternBox.CaretIndex = at + token.Length;
            PatternBox.Focus();
            PatternRadio.IsChecked = true;
        }

        /// <summary>Recomputes every row's workset (except rows the user typed by hand) and the preview.</summary>
        private void UpdateWorksets()
        {
            if (!_ready) return;
            LinkOptions options = CurrentOptions();

            var pattern = new WorksetPattern(options.WorksetPattern);
            string problem = options.WorksetMode == WorksetMode.Pattern ? pattern.Problem()
                           : options.WorksetMode == WorksetMode.Named ? WorksetNames.Problem(options.WorksetName)
                           : null;
            PatternProblem.Text = problem ?? string.Empty;

            QueueRow sample = _queue.FirstOrDefault();
            PatternPreview.Text = "Example: " + pattern.Apply(sample?.Name ?? "PRJ-ZZ-XX-M3-A-0001.rvt", sample?.FolderName ?? "Arch", sample?.ProjectName ?? "Project");

            foreach (QueueRow row in _queue.Where(r => !r.WorksetTyped))
                row.SetWorksetQuietly(_session.WorksetFor(options, row.Name, row.FolderName, row.ProjectName));
            UpdateButtons();
        }

        // ================================================================== run

        private async void Link_Click(object sender, RoutedEventArgs e)
        {
            List<QueueRow> rows = _queue.Where(r => r.Outcome != LinkOutcome.Linked && r.Outcome != LinkOutcome.Skipped).ToList();
            string bad = rows.Select(r => r.Workset).Where(w => w.Length > 0).Select(WorksetNames.Problem).FirstOrDefault(p => p != null);
            if (bad != null) { _session.SetStatus(bad, true); return; }

            LinkOptions options = CurrentOptions();
            SaveSettings();
            var requests = rows.Select(r => r.ToRequest()).ToList();
            var rowOf = requests.Select((req, i) => new { req, row = rows[i] }).ToDictionary(x => x.req, x => x.row);

            await _session.RunAsync("Linking " + rows.Count + " model(s)...", async () =>
            {
                await _session.LinkAsync(requests, options, request => rowOf[request].Show(request));

                int linked = requests.Count(r => r.Outcome == LinkOutcome.Linked);
                int failed = requests.Count(r => r.Outcome == LinkOutcome.Failed);
                int skipped = requests.Count(r => r.Outcome == LinkOutcome.Skipped || r.Outcome == LinkOutcome.Cancelled);
                _session.SetStatus("Linked " + linked + (failed > 0 ? ", failed " + failed : string.Empty) +
                                   (skipped > 0 ? ", skipped " + skipped : string.Empty) +
                                   (linked > 0 ? ". One Undo (Ctrl+Z) removes them all." : "."), failed > 0);
            }, stoppable: true);
            UpdateButtons();
        }

        private void SavePreset_Click(object sender, RoutedEventArgs e)
        {
            if (_queue.Count == 0) { _session.SetStatus("Add models to the list first - a preset saves the list and the options.", true); return; }
            var preset = new LinkPreset { Options = CurrentOptions() };
            foreach (QueueRow row in _queue) preset.Models.Add(row.ToPresetModel());
            PresetStore.SaveWithPrompt(_session, preset);
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_queue.Count == 0) { _session.SetStatus("The list is empty - nothing to report.", true); return; }
            var dialog = new SaveFileDialog { Filter = "CSV for Excel (*.csv)|*.csv", FileName = "Link report - " + _session.Host.Title + ".csv" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                Csv.Write(dialog.FileName,
                    new[] { "Model", "Folder", "Project", "Workset", "Result", "Message", "Warnings" },
                    _queue.Select(r => new[] { r.Name, r.FolderPath, r.ProjectName, r.Workset, r.Outcome.ToString(), r.Message, string.Join(" | ", r.Warnings) }));
                _session.SetStatus("Report saved: " + dialog.FileName);
            }
            catch (Exception ex) { _session.SetStatus("Report not saved: " + ex.Message, true); }
        }
    }

    /// <summary>One model in the "to link" list.</summary>
    internal sealed class QueueRow : Observable
    {
        private string _workset = string.Empty;
        private LinkOutcome _outcome = LinkOutcome.Pending;
        private string _message = string.Empty;

        public string Name { get; private set; }
        public string FolderPath { get; private set; }
        public string FolderName { get; private set; }
        public string ProjectName { get; private set; }
        public string Region { get; private set; }
        public string ProjectGuid { get; private set; }
        public string ModelGuid { get; private set; }
        public string AccProjectId { get; private set; }
        public string AccItemId { get; private set; }
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>True once the user typed this row's workset - the pattern no longer changes it.</summary>
        public bool WorksetTyped { get; private set; }

        public static QueueRow From(AccModel m) => new QueueRow
        {
            Name = m.Name,
            FolderPath = m.Folder?.Path ?? string.Empty,
            FolderName = m.Folder?.Name ?? string.Empty,
            ProjectName = m.Project?.Name ?? string.Empty,
            Region = m.Project?.Region ?? string.Empty,
            ProjectGuid = m.ProjectGuid,
            ModelGuid = m.ModelGuid,
            AccProjectId = m.Project?.Id ?? string.Empty,
            AccItemId = m.ItemId
        };

        public string Workset
        {
            get => _workset;
            set { if (Set(ref _workset, WorksetNames.Sanitize(value))) WorksetTyped = true; }
        }

        public void SetWorksetQuietly(string workset) => Set(ref _workset, workset ?? string.Empty, nameof(Workset));

        public LinkOutcome Outcome { get => _outcome; private set => Set(ref _outcome, value); }
        public string Message { get => _message; private set => Set(ref _message, value); }

        public string ResultText => Outcome == LinkOutcome.Pending ? string.Empty : Outcome == LinkOutcome.Running ? "Linking..." : Message;
        public string ResultDetail => Warnings.Count == 0 ? Message : Message + Environment.NewLine + "Warnings:" + Environment.NewLine + string.Join(Environment.NewLine, Warnings);

        public LinkRequest ToRequest() => new LinkRequest
        {
            Name = Name,
            FolderPath = FolderPath,
            ProjectName = ProjectName,
            Region = Region,
            ProjectGuid = ProjectGuid,
            ModelGuid = ModelGuid,
            Workset = Workset
        };

        public PresetModel ToPresetModel() => new PresetModel
        {
            Name = Name,
            FolderPath = FolderPath,
            ProjectName = ProjectName,
            Region = Region,
            ProjectGuid = ProjectGuid,
            ModelGuid = ModelGuid,
            AccProjectId = AccProjectId,
            AccItemId = AccItemId,
            Workset = WorksetTyped ? Workset : string.Empty
        };

        /// <summary>Copies the progress of a running request into the row.</summary>
        public void Show(LinkRequest request)
        {
            Outcome = request.Outcome;
            Message = request.Message;
            Warnings.Clear();
            Warnings.AddRange(request.Warnings);
            Raise(nameof(ResultText));
            Raise(nameof(ResultDetail));
        }
    }

    /// <summary>Saving presets into the presets folder, shared by the Link and Manage tabs.</summary>
    internal static class PresetStore
    {
        public static void SaveWithPrompt(LinkSession session, LinkPreset preset)
        {
            Window owner = session.Window;
            string name = Prompt.Text(owner, "Save as preset", "Preset name (" + preset.Models.Count + " model(s)):", session.Host.Title + " links");
            if (string.IsNullOrWhiteSpace(name)) return;

            string fileName = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();
            if (fileName.Length == 0) { session.SetStatus("That name cannot be a file name.", true); return; }
            try
            {
                Directory.CreateDirectory(UserSettings.PresetFolder);
                string path = Path.Combine(UserSettings.PresetFolder, fileName + LinkPreset.FileExtension);
                if (File.Exists(path) && !Prompt.Confirm(owner, "Save as preset", "A preset called \"" + fileName + "\" exists. Replace it?")) return;

                preset.Name = name.Trim();
                preset.SavedUtc = DateTime.UtcNow;
                preset.SavedBy = Environment.UserName;
                preset.Save(path);
                session.SetStatus("Preset saved: " + path);
                session.Window.PresetsTab.Reload();
            }
            catch (Exception ex) { session.SetStatus("Preset not saved: " + ex.Message, true); }
        }
    }
}
