using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core.Acc;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>
    /// The one window: four tabs over a shared LinkSession. The window owns "busy": while a step runs,
    /// the tabs are disabled, the status bar says what is happening, and errors end up in the status bar
    /// (and the log) instead of escaping into Revit.
    /// </summary>
    public partial class LinkManagerWindow : Window
    {
        private readonly LinkSession _session;
        private bool _busy;
        private bool _stopRequested;
        private const string DefaultStopLabel = "Stop after this model";

        internal LinkManagerWindow(UIApplication uiapp, Document doc)
        {
            InitializeComponent();
            _session = new LinkSession(this, uiapp, doc);

            VersionText.Text = "v" + App.Version;
            CreditsText.Text = App.Credits;
            Title = App.ProductName + " - " + doc.Title;
            if (UserSettings.WindowWidth >= MinWidth) Width = UserSettings.WindowWidth;
            if (UserSettings.WindowHeight >= MinHeight) Height = UserSettings.WindowHeight;

            LinkTab.Attach(_session);
            ManageTab.Attach(_session);
            PresetsTab.Attach(_session);
            ModelListTab.Attach(_session);
            _session.LinksChanged += UpdateHeader;

            Loaded += async (s, e) => await StartAsync();
            Closing += OnClosing;
            Closed += (s, e) => _session.Dispose();
        }

        internal bool StopRequested => _stopRequested;

        internal bool IsFor(Document doc) => _session.Doc.IsValidObject && _session.Doc.Equals(doc);

        internal void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>Closes unless a step is running. False when it stays open.</summary>
        internal bool TryClose()
        {
            if (_busy) { BringToFront(); return false; }
            Close();
            return true;
        }

        private async Task StartAsync()
        {
            await RunAsync("Reading the links in this model...", async () =>
            {
                await _session.RefreshAsync();
                SetStatus("Found " + _session.Links.Count + " link(s). Connecting to ACC...");
            });

            // ACC second: the Manage tab is useful even when ACC cannot be reached.
            await RunAsync("Connecting to ACC...", async () =>
            {
                await _session.FindHostProjectAsync();
                UpdateHeader();
                await LinkTab.InitializeAsync();
                PresetsTab.Reload();
                SetStatus("Ready.");
            });
        }

        private void UpdateHeader()
        {
            string where = _session.HostProject != null
                ? "ACC: " + _session.HostProject.HubName + " / " + _session.HostProject.Name
                : _session.Host.IsCloud ? "ACC project: " + _session.Host.CloudProjectName : "Local model (not on ACC)";
            HostText.Text = "Linking into: " + _session.Host.Title + "    ·    " + where +
                            "    ·    " + _session.Links.Count + " link(s)" + (_session.Host.IsWorkshared ? "" : "    ·    not workshared");
        }

        // ------------------------------------------------------------------ busy and status

        /// <summary>
        /// Runs one step of work. While it runs the tabs are disabled (so a second step cannot start), and
        /// anything it throws becomes a red status line - it never reaches Revit.
        /// </summary>
        internal async Task RunAsync(string status, Func<Task> work, bool stoppable = false, string stopLabel = null)
        {
            if (_busy) return;
            _busy = true;
            _stopRequested = false;
            Tabs.IsEnabled = false;
            StopButton.Visibility = stoppable ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            StopButton.IsEnabled = true;
            StopButton.Content = stopLabel ?? DefaultStopLabel;
            SetStatus(status);
            try
            {
                await work();
            }
            catch (AccException ex)
            {
                SetStatus(ex.Message, true);
                Log.Warn("ACC: " + ex.Message);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message, true);
                Log.Error(status, ex);
            }
            finally
            {
                _busy = false;
                Tabs.IsEnabled = true;
                StopButton.Visibility = System.Windows.Visibility.Collapsed;
            }
        }

        internal void SetStatus(string text, bool problem = false)
        {
            StatusText.Text = text;
            StatusText.Foreground = problem ? (System.Windows.Media.Brush)FindResource("Bad") : System.Windows.SystemColors.ControlTextBrush;
            StatusText.ToolTip = text;
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            _stopRequested = true;
            StopButton.IsEnabled = false;
            SetStatus("Stopping after the current model...");
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                SetStatus("Please wait - a step is still running (use Stop for a batch).", true);
                return;
            }
            if (WindowState == WindowState.Normal)
            {
                UserSettings.WindowWidth = ActualWidth;
                UserSettings.WindowHeight = ActualHeight;
            }
            LinkTab.SaveSettings();
            UserSettings.Save();
        }
    }
}
