using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ABAdvTools;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core.Acc;
using Microsoft.Win32;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// "Model List": writes the workshared cloud models of an ACC project - the whole project, one folder
    /// with everything below it, or just the ticked models - as the text list batch tools read (see CloudModelList).
    /// It only reads ACC; the open model is not involved, so it works from any model, local ones too.
    /// </summary>
    public partial class ModelListTab : UserControl
    {
        private LinkSession _session;
        private bool _started;
        private string _lastList;

        public ModelListTab()
        {
            InitializeComponent();
            // The projects are read the first time the tab is opened, not with the window.
            Loaded += async (s, e) =>
            {
                if (_started || _session == null) return;
                _started = true;
                await Browser.InitializeAsync();
            };
        }

        internal void Attach(LinkSession session)
        {
            _session = session;
            Browser.Attach(session, whyNotTickable: CloudModelList.WhyNotTickable, noteFor: CloudModelList.NoteFor);
            Browser.TicksChanged += UpdateTickedButton;
            UpdateTickedButton();
        }

        /// <summary>The button counts every tick, also of models in folders (or projects) not shown now - they are all exported.</summary>
        private void UpdateTickedButton()
        {
            int ticked = Browser.TickedModels.Count;
            TickedButton.IsEnabled = ticked > 0;
            TickedButton.Content = ticked > 0 ? "Export the ticked models (" + ticked + ")..." : "Export the ticked models...";
        }

        private async void ExportProject_Click(object sender, RoutedEventArgs e)
        {
            AccProject project = Browser.SelectedProject;
            if (project == null) { _session.SetStatus("Choose an ACC project first.", true); return; }
            List<AccFolder> roots = CloudModelList.WholeProjectRoots(Browser.TopFolders);
            if (roots.Count == 0) { _session.SetStatus("The folders of " + project.Name + " have not been read yet - try again in a moment.", true); return; }
            await ExportAsync(project, roots, project.Name);
        }

        private async void ExportFolder_Click(object sender, RoutedEventArgs e)
        {
            AccFolder folder = Browser.SelectedFolder;
            if (folder?.Project == null) { _session.SetStatus("Select a folder in the tree first.", true); return; }
            await ExportAsync(folder.Project, new List<AccFolder> { folder }, folder.Path);
        }

        private async void ExportTicked_Click(object sender, RoutedEventArgs e)
        {
            IReadOnlyList<AccModel> ticked = Browser.TickedModels;
            if (ticked.Count == 0) { _session.SetStatus("Tick the models to export first.", true); return; }
            string path = AskForFile(CloudModelList.FileNameForTicked(ticked));
            if (path != null) await ExportTickedToAsync(path, ticked);
        }

        private async Task ExportAsync(AccProject project, List<AccFolder> roots, string what)
        {
            string path = AskForFile(CloudModelList.FileNameFor(project.Name));
            if (path != null) await ExportToAsync(path, roots, what);
        }

        /// <summary>The file to write, starting in the folder used last; null when the user cancels.</summary>
        private string AskForFile(string suggestedName)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save the cloud model list",
                Filter = "Model list (*.txt)|*.txt",
                FileName = suggestedName
            };
            if (Directory.Exists(UserSettings.ModelListFolder)) dialog.InitialDirectory = UserSettings.ModelListFolder;
            return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }

        /// <summary>Writes the ticked models. ACC was read when they were listed, so nothing is read again.</summary>
        internal async Task ExportTickedToAsync(string path, IReadOnlyList<AccModel> ticked)
        {
            await _session.RunAsync("Saving the ticked models...", () =>
            {
                List<ModelListEntry> entries = CloudModelList.Ticked(ticked);
                int written = WriteFiles(path, entries, entries.Count + " ticked model(s)");
                _session.SetStatus("Saved " + written + " ticked model(s) to " + path);
                return Task.CompletedTask;
            });
        }

        /// <summary>Writes the list and its details file, remembers the folder and shows the result. Returns the models listed.</summary>
        private int WriteFiles(string path, List<ModelListEntry> entries, string summary)
        {
            int written = CloudModelList.Write(path, entries);
            string details = CloudModelList.DetailsPathFor(path);
            CloudModelList.WriteDetails(details, entries);

            UserSettings.ModelListFolder = Path.GetDirectoryName(path);
            UserSettings.Save();
            _lastList = path;
            OpenButton.Visibility = Visibility.Visible;
            ResultText.Text = summary + ".  Details: " + Path.GetFileName(details);
            ResultText.ToolTip = ResultText.Text;
            return written;
        }

        /// <summary>Reads the folders, decides and writes the list and its details file - the export after the file was chosen.</summary>
        internal async Task ExportToAsync(string path, List<AccFolder> roots, string what)
        {
            await _session.RunAsync("Reading the folders of " + what + "...", async () =>
            {
                var stop = new CancellationTokenSource();
                var models = new List<AccModel>();
                var watch = Stopwatch.StartNew();
                bool reading = true; // progress reports can still arrive after the walk has ended
                try
                {
                    foreach (AccFolder root in roots)
                    {
                        int before = models.Count;
                        var progress = new Progress<FolderScan>(p =>
                        {
                            if (!reading) return;
                            if (_session.StopRequested) { stop.Cancel(); return; }
                            _session.SetStatus("Reading " + root.Path + ": " + p.FoldersRead + " folder(s) read, " + (before + p.ModelsFound) +
                                               " .rvt found. A large project takes a few minutes - Stop cancels.");
                        });
                        models.AddRange(await _session.Acc.GetModelsBelowAsync(root, progress, stop.Token));
                    }
                }
                catch (OperationCanceledException)
                {
                    _session.SetStatus("Stopped - no list was written.");
                    return;
                }
                finally { reading = false; }

                List<ModelListEntry> entries = CloudModelList.Decide(models);
                int written = WriteFiles(path, entries, CloudModelList.Summary(entries));
                _session.SetStatus("Saved " + written + " model(s) of " + what + " to " + path + "  (" +
                                   watch.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s)");
            }, stoppable: true, stopLabel: "Stop");
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_lastList)) AdvToolsBrand.OpenFolder(Path.GetDirectoryName(_lastList));
        }
    }
}
