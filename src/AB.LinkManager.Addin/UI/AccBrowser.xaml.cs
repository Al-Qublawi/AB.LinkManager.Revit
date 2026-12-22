using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;
using AB.LinkManager.Core.Acc;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// Browse ACC: pick a project, open folders, list the Revit models in a folder (optionally with all
    /// its subfolders), search them and tick the ones you want.
    ///
    /// Self-contained and reusable: it only needs a LinkSession (for the ACC client and to know which
    /// models are already linked). It talks to ACC only - never to Revit - so it also works inside a
    /// modal dialog. Loading and errors are shown on its own status line.
    ///
    ///     browser.Attach(session, allowTicks: true);
    ///     await browser.InitializeAsync();
    ///     browser.TicksChanged += () => ...browser.TickedModels...;
    /// </summary>
    public partial class AccBrowser : UserControl
    {
        private LinkSession _session;
        private bool _allowTicks = true;
        private Func<AccModel, string> _whyNotTickable; // null = ticks are for linking into the host
        private Func<AccModel, string> _noteFor;
        private int _pendingReads;
        private FolderNode _selected;
        private CancellationTokenSource _scan; // the running subfolder walk, if any

        // One row per ACC item, kept while the browser lives - ticks survive switching folders.
        private readonly Dictionary<string, ModelRow> _rows = new Dictionary<string, ModelRow>(StringComparer.Ordinal);
        private List<ModelRow> _folderRows = new List<ModelRow>();
        private readonly ObservableCollection<ModelRow> _shown = new ObservableCollection<ModelRow>();
        private readonly ObservableCollection<FolderNode> _roots = new ObservableCollection<FolderNode>();

        public AccBrowser()
        {
            InitializeComponent();
            FolderTree.ItemsSource = _roots;
            ModelGrid.ItemsSource = _shown;
        }

        /// <summary>Raised when the set of ticked models changes.</summary>
        public event Action TicksChanged;

        internal AccProject SelectedProject => ProjectBox.SelectedItem as AccProject;
        internal AccFolder SelectedFolder => _selected?.Folder;

        /// <summary>The top folders of the selected project that the user can see (empty until they are read).</summary>
        internal IReadOnlyList<AccFolder> TopFolders => _roots.Select(n => n.Folder).ToList();
        internal bool IncludeSubfolders => SubfoldersBox.IsChecked == true;

        /// <summary>The model highlighted in the list (not ticked) - for picking one model by hand.</summary>
        internal AccModel HighlightedModel => (ModelGrid.SelectedItem as ModelRow)?.Model;

        internal IReadOnlyList<AccModel> TickedModels => _rows.Values.Where(r => r.IsTicked).Select(r => r.Model).ToList();

        /// <summary>
        /// Connects the browser. Ticks are for linking by default: only models that can be linked into the host
        /// and are not linked yet. For another purpose pass <paramref name="whyNotTickable"/> (the reason a
        /// model cannot be ticked, null when it can) and <paramref name="noteFor"/> (the Note of the others);
        /// the host and its links then play no part.
        /// </summary>
        internal void Attach(LinkSession session, bool allowTicks = true, Func<AccModel, string> whyNotTickable = null, Func<AccModel, string> noteFor = null)
        {
            _whyNotTickable = whyNotTickable;
            _noteFor = noteFor;
            _session = session;
            _allowTicks = allowTicks;
            if (!allowTicks)
            {
                TickColumn.Visibility = Visibility.Collapsed;
                TickBar.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>Lists every project the user can see and opens the host model's project (or the last one used).</summary>
        internal async Task InitializeAsync(AccProject preferred = null)
        {
            await LoadAsync("Reading your ACC projects...", async () =>
            {
                var projects = new List<AccProject>();
                foreach (AccHub hub in await _session.Acc.GetHubsAsync())
                    projects.AddRange(await _session.Acc.GetProjectsAsync(hub));

                ProjectBox.ItemsSource = projects;
                AccProject start = preferred ?? _session.HostProject;
                ProjectBox.SelectedItem =
                    projects.FirstOrDefault(p => p.Id == start?.Id)
                    ?? projects.FirstOrDefault(p => p.Id == UserSettings.LastProjectId)
                    ?? projects.FirstOrDefault();
                if (projects.Count == 0) SetBrowserStatus("Your Autodesk account has no ACC projects.", true);
            });
        }

        internal void ClearTicks()
        {
            foreach (ModelRow row in _rows.Values) row.IsTicked = false;
            UpdateCount();
            TicksChanged?.Invoke();
        }

        /// <summary>Re-marks rows after links were added or removed in the host model.</summary>
        internal void RefreshLinkedState()
        {
            foreach (ModelRow row in _rows.Values) MarkLinked(row);
            UpdateCount();
        }

        /// <summary>Every model below the selected folder (reads ACC as needed; cached after the first time).</summary>
        internal async Task<List<AccModel>> ModelsBelowSelectedFolderAsync()
        {
            if (SelectedFolder == null) return new List<AccModel>();
            return await _session.Acc.GetModelsBelowAsync(SelectedFolder, new Progress<FolderScan>(p =>
                SetBrowserStatus("Reading folders: " + p.FoldersRead + " read, " + p.ModelsFound + " model(s) found...")));
        }

        /// <summary>Lists the models of a top folder by name (for jumping to a known folder).</summary>
        internal async Task OpenFolderAsync(string topFolderName)
        {
            FolderNode node = _roots.FirstOrDefault(n => string.Equals(n.Name, topFolderName, StringComparison.OrdinalIgnoreCase));
            if (node == null) return;
            _selected = node;
            await ShowSelectedFolderAsync();
        }

        /// <summary>Ticks the first <paramref name="count"/> shown models that can be ticked.</summary>
        internal void TickFirst(int count) => SetTicks(_shown.Where(r => r.CanTick).Take(count), true);

        // ================================================================== project and folders

        private async void ProjectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            AccProject project = SelectedProject;
            _roots.Clear();
            _selected = null;
            ShowRows(new List<ModelRow>());
            if (project == null) return;
            UserSettings.LastProjectId = project.Id;

            await LoadAsync("Reading the folders of " + project.Name + "...", async () =>
            {
                foreach (AccFolder folder in await _session.Acc.GetTopFoldersAsync(project))
                    _roots.Add(new FolderNode(folder, ExpandAsync));
                // Most models live under "Project Files": open it straight away.
                FolderNode projectFiles = _roots.FirstOrDefault(n => string.Equals(n.Name, "Project Files", StringComparison.OrdinalIgnoreCase));
                if (projectFiles != null) projectFiles.IsExpanded = true;
                SetBrowserStatus(string.Empty);
            });
        }

        /// <summary>Loads a folder's subfolders the first time it is expanded.</summary>
        private async Task ExpandAsync(FolderNode node)
        {
            bool ok = await LoadAsync("Opening " + node.Name + "...", async () =>
            {
                AccFolderContents contents = await _session.Acc.GetFolderContentsAsync(node.Folder);
                node.SetChildren(contents.Folders.Select(f => new FolderNode(f, ExpandAsync)));
                SetBrowserStatus(string.Empty);
            });
            if (!ok) node.AllowRetry();
        }

        private async void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            _selected = FolderTree.SelectedItem as FolderNode;
            await ShowSelectedFolderAsync();
        }

        private async void SubfoldersBox_Click(object sender, RoutedEventArgs e)
        {
            FolderColumn.Visibility = IncludeSubfolders ? Visibility.Visible : Visibility.Collapsed;
            await ShowSelectedFolderAsync();
        }

        /// <summary>
        /// Lists the selected folder's models - or, with "Include subfolders", every model below it. A
        /// subfolder walk can take minutes on a large project, so its models appear as each folder is read,
        /// and selecting another folder (or unticking the box) stops it.
        /// </summary>
        private async Task ShowSelectedFolderAsync()
        {
            _scan?.Cancel();
            FolderNode node = _selected;
            ShowRows(new List<ModelRow>());
            if (node?.Folder == null) return;

            if (!IncludeSubfolders)
            {
                await LoadAsync("Reading " + node.Name + "...", async () =>
                {
                    List<AccModel> models = (await _session.Acc.GetFolderContentsAsync(node.Folder)).Models;
                    if (!ReferenceEquals(node, _selected) || IncludeSubfolders) return; // the user moved on meanwhile
                    ShowRows(models.Select(RowFor).ToList());
                    ReportFinished(models, null);
                });
                return;
            }

            var scan = _scan = new CancellationTokenSource();
            bool finished = false;
            var progress = new Progress<FolderScan>(p =>
            {
                if (finished || scan.IsCancellationRequested) return;
                AddRows(p.NewModels.Select(RowFor));
                SetBrowserStatus("Reading the folders below " + node.Name + ": " + p.FoldersRead + " read, " + p.ModelsFound +
                                 " model(s) so far - you can tick them already. Select another folder to stop.");
            });

            await LoadAsync("Reading the folders below " + node.Name + "...", async () =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                List<AccModel> models = await _session.Acc.GetModelsBelowAsync(node.Folder, progress, scan.Token);
                finished = true;
                if (scan.IsCancellationRequested) return;
                ShowRows(models.Select(RowFor).ToList()); // the complete list, sorted by folder
                ReportFinished(models, watch.Elapsed);
            });
        }

        private void ReportFinished(List<AccModel> models, TimeSpan? took)
        {
            int notCloud = models.Count(m => !m.IsCloudModel);
            SetBrowserStatus(
                (took.HasValue ? models.Count + " model(s) found in " + took.Value.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s. " : string.Empty) +
                (notCloud == 0 ? string.Empty
                    : notCloud + " .rvt file(s) were uploaded rather than published from Revit (not cloud models) and " +
                      (_whyNotTickable != null ? "cannot be ticked." : "cannot be linked from ACC.")));
        }

        // ================================================================== models

        private ModelRow RowFor(AccModel model)
        {
            if (!_rows.TryGetValue(model.ItemId, out ModelRow row))
            {
                row = new ModelRow(model)
                {
                    WhyNot = _whyNotTickable != null ? _whyNotTickable(model) : _session.WhyNotLinkable(model),
                    Remark = _noteFor?.Invoke(model)
                };
                row.TickChanged += () => { UpdateCount(); TicksChanged?.Invoke(); };
                _rows[model.ItemId] = row;
            }
            MarkLinked(row);
            return row;
        }

        private void MarkLinked(ModelRow row)
        {
            if (_whyNotTickable != null) return; // ticks are not for linking: a linked model can be ticked too
            LinkInfo link = _session.FindLink(row.Model.ProjectGuid, row.Model.ModelGuid, row.Model.Name);
            row.SetLinked(link);
        }

        private void ShowRows(List<ModelRow> rows)
        {
            _folderRows = rows;
            ApplySearch();
        }

        /// <summary>Appends rows while a folder walk is still running.</summary>
        private void AddRows(IEnumerable<ModelRow> rows)
        {
            foreach (ModelRow row in rows)
            {
                _folderRows.Add(row);
                if (MatchesSearch(row)) _shown.Add(row);
            }
            UpdateCount();
        }

        private bool MatchesSearch(ModelRow row)
        {
            string[] words = (SearchBox.Text ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string haystack = row.Name + " " + row.FolderPath;
            return words.All(w => haystack.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplySearch();
        }

        private void ApplySearch()
        {
            _shown.Clear();
            foreach (ModelRow row in _folderRows)
                if (MatchesSearch(row)) _shown.Add(row);
            UpdateCount();
        }

        private void TickAll_Click(object sender, RoutedEventArgs e) => SetTicks(_shown, true);

        private void UntickAll_Click(object sender, RoutedEventArgs e) => ClearTicks();

        /// <summary>Space ticks or unticks every selected row (select many with Shift/Ctrl first).</summary>
        private void ModelGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Space || !_allowTicks) return;
            var selected = ModelGrid.SelectedItems.OfType<ModelRow>().Where(r => r.CanTick).ToList();
            if (selected.Count == 0) return;
            SetTicks(selected, !selected.All(r => r.IsTicked));
            e.Handled = true;
        }

        private void SetTicks(IEnumerable<ModelRow> rows, bool ticked)
        {
            foreach (ModelRow row in rows.Where(r => r.CanTick).ToList()) row.SetTickedQuietly(ticked);
            UpdateCount();
            TicksChanged?.Invoke();
        }

        private void UpdateCount()
        {
            int ticked = _rows.Values.Count(r => r.IsTicked);
            CountText.Text = _shown.Count + " model(s) shown" + (_allowTicks ? "  ·  " + ticked + " ticked" : string.Empty);
        }

        // ================================================================== loading

        /// <summary>
        /// Runs an ACC read with a wait cursor; errors go to the browser's own status line. Reads may
        /// overlap (e.g. "Project Files" opening while the project loads) - each one is independent.
        /// Returns false when the read failed.
        /// </summary>
        private async Task<bool> LoadAsync(string status, Func<Task> work)
        {
            _pendingReads++;
            SetBrowserStatus(status);
            Cursor = Cursors.Wait;
            try
            {
                await work();
                return true;
            }
            catch (OperationCanceledException) { /* the user moved on - the next read sets the status */ }
            catch (AccException ex) { SetBrowserStatus(ex.Message, true); }
            catch (Exception ex)
            {
                Log.Error(status, ex);
                SetBrowserStatus(ex.Message, true);
            }
            finally
            {
                if (--_pendingReads == 0) Cursor = null;
            }
            return false;
        }

        private void SetBrowserStatus(string text, bool problem = false)
        {
            BrowserStatus.Text = text;
            BrowserStatus.Style = (Style)FindResource(problem ? "Problem" : "Hint");
        }
    }

    /// <summary>A folder in the tree. Children load the first time it is expanded.</summary>
    internal sealed class FolderNode : Observable
    {
        private static readonly FolderNode Placeholder = new FolderNode();
        private readonly Func<FolderNode, Task> _load;
        private bool _expanded;
        private bool _loaded;

        private FolderNode() { Name = "Loading..."; }

        public FolderNode(AccFolder folder, Func<FolderNode, Task> load)
        {
            Folder = folder;
            Name = folder.Name;
            _load = load;
            Children.Add(Placeholder); // shows the expand arrow
        }

        public AccFolder Folder { get; }
        public string Name { get; }
        public ObservableCollection<FolderNode> Children { get; } = new ObservableCollection<FolderNode>();

        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                if (!Set(ref _expanded, value) || !value || _loaded || _load == null) return;
                _loaded = true;
                _ = _load(this);
            }
        }

        /// <summary>After a failed read: collapse, so expanding again tries again.</summary>
        public void AllowRetry()
        {
            _loaded = false;
            Set(ref _expanded, false, nameof(IsExpanded));
        }

        public void SetChildren(IEnumerable<FolderNode> children)
        {
            Children.Clear();
            foreach (FolderNode child in children) Children.Add(child);
        }
    }

    /// <summary>One ACC model in the list.</summary>
    internal sealed class ModelRow : Observable
    {
        private bool _ticked;
        private LinkInfo _linkedAs;

        public ModelRow(AccModel model) { Model = model; }

        public event Action TickChanged;

        public AccModel Model { get; }
        public string Name => Model.Name;
        public string FolderPath => Model.Folder?.Path ?? string.Empty;
        public string VersionText => Model.VersionNumber > 0 ? "v" + Model.VersionNumber : "-";
        public string ModifiedText => Model.ModifiedUtc == DateTime.MinValue ? "-" : Model.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public string SizeText => Model.SizeBytes <= 0 ? "-" : (Model.SizeBytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

        public string RevitText => Model.RevitVersion > 0 ? Model.RevitVersion.ToString(CultureInfo.InvariantCulture) : "-";

        /// <summary>Why this model cannot be used here (LinkSession.WhyNotLinkable, or the tab's own rule); null when it can.</summary>
        public string WhyNot { get; set; }

        /// <summary>Something worth knowing about a model that can be used; null when there is nothing to say.</summary>
        public string Remark { get; set; }

        public bool CanTick => WhyNot == null && _linkedAs == null;
        public bool IsDimmed => !CanTick;

        public string Note =>
            WhyNot
            ?? (_linkedAs != null && _linkedAs.Source != LinkSource.Cloud ? "Linked from a " + (_linkedAs.Source == LinkSource.Server ? "Revit Server" : "local") + " path - Manage Links > Reload From ACC switches it"
            : _linkedAs != null ? "Linked" + (ModelNames.Same(_linkedAs.Name, Model.Name) ? string.Empty : " as " + _linkedAs.Name)
            : Remark ?? string.Empty);

        public bool IsTicked
        {
            get => _ticked;
            set
            {
                if (value && !CanTick) value = false;
                if (Set(ref _ticked, value)) TickChanged?.Invoke();
            }
        }

        /// <summary>Changes the tick without raising TickChanged - for bulk changes that notify once.</summary>
        public void SetTickedQuietly(bool ticked)
        {
            if (ticked && !CanTick) return;
            Set(ref _ticked, ticked, nameof(IsTicked));
        }

        public void SetLinked(LinkInfo link)
        {
            _linkedAs = link;
            if (link != null) SetTickedQuietly(false);
            Raise(nameof(CanTick));
            Raise(nameof(IsDimmed));
            Raise(nameof(Note));
        }
    }
}
