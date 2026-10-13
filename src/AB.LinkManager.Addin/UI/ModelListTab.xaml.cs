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
    /// "Model List": writes the workshared cloud models of an ACC project - the whole project or one
    /// folder with everything below it - as the text list batch tools read (see CloudModelList).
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
            Browser.Attach(session, allowTicks: false);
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

        private async Task ExportAsync(AccProject project, List<AccFolder> roots, string what)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save the cloud model list",
                Filter = "Model list (*.txt)|*.txt",
                FileName = CloudModelList.FileNameFor(project.Name)
            };
            if (Directory.Exists(UserSettings.ModelListFolder)) dialog.InitialDirectory = UserSettings.ModelListFolder;
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            await ExportToAsync(dialog.FileName, roots, what);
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
                int written = CloudModelList.Write(path, entries);
                string details = CloudModelList.DetailsPathFor(path);
                CloudModelList.WriteDetails(details, entries);

                UserSettings.ModelListFolder = Path.GetDirectoryName(path);
                UserSettings.Save();
                _lastList = path;
                OpenButton.Visibility = Visibility.Visible;
                ResultText.Text = CloudModelList.Summary(entries) + ".  Details: " + Path.GetFileName(details);
                ResultText.ToolTip = ResultText.Text;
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
