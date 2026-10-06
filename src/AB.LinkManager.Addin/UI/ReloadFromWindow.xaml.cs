using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using AB.LinkManager.Addin.Revit;
using AB.LinkManager.Core;
using AB.LinkManager.Core.Acc;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// Chooses, for several links at once, the ACC model each should load from. Matching by name is
    /// automatic (ReloadMatcher); every pairing can be changed before anything happens.
    ///
    /// Modal, and it never calls Revit: it only reads ACC. The caller runs the actual Reload From
    /// (through RevitTask) with the returned Targets after the dialog has closed.
    /// </summary>
    public partial class ReloadFromWindow : Window
    {
        private readonly LinkSession _session;
        private readonly ObservableCollection<MatchRow> _rows = new ObservableCollection<MatchRow>();

        internal ReloadFromWindow(LinkSession session, IEnumerable<LinkInfo> links)
        {
            InitializeComponent();
            _session = session;
            foreach (LinkInfo link in links) _rows.Add(new MatchRow(link, session) { ChosenChanged = UpdateButton });
            MatchGrid.ItemsSource = _rows;
            Title = "Reload From ACC - " + _rows.Count + " link(s)";
            UpdateButton();

            Browser.Attach(session, allowTicks: false);
            Loaded += async (s, e) => await Browser.InitializeAsync();
        }

        /// <summary>What to reload, filled when the user presses Reload.</summary>
        internal List<ReloadTarget> Targets { get; } = new List<ReloadTarget>();

        private async void FindMatches_Click(object sender, RoutedEventArgs e)
        {
            if (Browser.SelectedFolder == null) { MessageBox.Show(this, "Select a folder on the left first.", Title); return; }
            IsEnabled = false;
            try
            {
                List<AccModel> models = await Browser.ModelsBelowSelectedFolderAsync();
                // Only models that can be linked here are candidates - never the host itself, copies or newer releases.
                List<ReloadMatch> matches = ReloadMatcher.Match(_rows.Select(r => r.LinkName), models.Where(m => _session.WhyNotLinkable(m) == null));
                for (int i = 0; i < _rows.Count; i++) _rows[i].Use(matches[i]);
                int found = _rows.Count(r => r.Chosen != null);
                MessageBox.Show(this, "Matched " + found + " of " + _rows.Count + " link(s) among " + models.Count + " model(s) in " +
                                      Browser.SelectedFolder.Path + ".", Title);
            }
            catch (System.Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { IsEnabled = true; UpdateButton(); }
        }

        private void UseHighlighted_Click(object sender, RoutedEventArgs e)
        {
            AccModel model = Browser.HighlightedModel;
            var rows = MatchGrid.SelectedItems.OfType<MatchRow>().ToList();
            if (model == null || rows.Count == 0)
            {
                MessageBox.Show(this, "Highlight the link(s) on the right and one model in the list on the left.", Title);
                return;
            }
            string why = _session.WhyNotLinkable(model);
            if (why != null)
            {
                MessageBox.Show(this, model.Name + " cannot be used: " + why + ".", Title);
                return;
            }
            foreach (MatchRow row in rows) row.Pick(model);
            UpdateButton();
        }

        private void Skip_Click(object sender, RoutedEventArgs e)
        {
            foreach (MatchRow row in MatchGrid.SelectedItems.OfType<MatchRow>()) row.Chosen = null;
            UpdateButton();
        }

        private void Reload_Click(object sender, RoutedEventArgs e)
        {
            Targets.Clear();
            foreach (MatchRow row in _rows.Where(r => r.WillReload))
            {
                Targets.Add(new ReloadTarget
                {
                    TypeId = row.Link.TypeId,
                    LinkName = row.LinkName,
                    NewModelName = row.Chosen.Name + " (" + row.Chosen.Folder?.Path + ")",
                    Region = row.Chosen.Project?.Region,
                    ProjectGuid = row.Chosen.ProjectGuid,
                    ModelGuid = row.Chosen.ModelGuid
                });
            }
            if (Targets.Count == 0) { MessageBox.Show(this, "No link has a new model chosen.", Title); return; }
            DialogResult = true;
        }

        private void UpdateButton()
        {
            int count = _rows.Count(r => r.WillReload);
            ReloadButton.Content = "Reload " + count + " link(s)";
            ReloadButton.IsEnabled = count > 0;
        }
    }

    /// <summary>One link and the ACC model it should load from.</summary>
    internal sealed class MatchRow : Observable
    {
        private AccModel _chosen;
        private string _note = "Press Find matches";

        private readonly LinkSession _session;

        public MatchRow(LinkInfo link, LinkSession session)
        {
            Link = link;
            _session = session;
        }

        public LinkInfo Link { get; }
        public string LinkName => Link.Name;
        public ObservableCollection<AccModel> Candidates { get; } = new ObservableCollection<AccModel>();
        /// <summary>Called whenever the choice changes, so the window can update its Reload button.</summary>
        public System.Action ChosenChanged { get; set; }

        public AccModel Chosen
        {
            get => _chosen;
            set
            {
                if (!Set(ref _chosen, value)) return;
                Note = value == null ? (Candidates.Count == 0 ? "No model chosen - left as it is" : "Skipped")
                     : IsAlreadyThere ? "Already loads from this model"
                     : LinkedAsOther != null ? "Already linked here as " + LinkedAsOther.Name + " - Revit loads a model once"
                     : Candidates.Count > 1 ? "Chosen from " + Candidates.Count + " models of this name" : "Will reload from this model";
                ChosenChanged?.Invoke();
            }
        }

        public bool IsAlreadyThere => _chosen != null && Link.IsCloudModel(_chosen.ProjectGuid, _chosen.ModelGuid);

        /// <summary>The chosen model is linked here already, as ANOTHER link - Revit loads a model only once.</summary>
        public LinkInfo LinkedAsOther => _chosen == null || IsAlreadyThere ? null
            : _session.Links.FirstOrDefault(l => l.TypeId != Link.TypeId && l.IsCloudModel(_chosen.ProjectGuid, _chosen.ModelGuid));

        public bool WillReload => _chosen != null && !IsAlreadyThere && LinkedAsOther == null;

        public string Note { get => _note; private set => Set(ref _note, value); }

        public void Use(ReloadMatch match)
        {
            Candidates.Clear();
            foreach (AccModel m in match.Candidates) Candidates.Add(m);
            _chosen = null;
            Chosen = match.Chosen;
            if (match.Chosen == null) Note = match.Summary;
        }

        public void Pick(AccModel model)
        {
            if (!Candidates.Contains(model)) Candidates.Add(model);
            Chosen = model;
        }
    }
}
