using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AB.LinkManager.Addin.UI
{
    /// <summary>Base for row view models: raises PropertyChanged so grids update by themselves.</summary>
    internal abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    internal static class UiPump
    {
        /// <summary>
        /// Lets WPF repaint now. A batch runs inside ONE Revit API call (so the whole batch is one Undo),
        /// on the same thread as the window; without this the window would freeze until the end and then
        /// jump straight to "done". Called only between models, never inside a transaction. The window's
        /// content is disabled while busy, so the only input that can arrive is the Stop button.
        /// </summary>
        public static void Flush()
        {
            try { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { })); }
            catch { /* nothing to repaint */ }
        }
    }

    /// <summary>Small modal prompts built in code - no Revit API is called while they are open.</summary>
    internal static class Prompt
    {
        public static bool Confirm(Window owner, string title, string message)
        {
            return MessageBox.Show(owner, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        }

        public static void Info(Window owner, string title, string message)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>Asks for a text, with suggestions to pick from (editable). Null when cancelled.</summary>
        public static string Text(Window owner, string title, string label, string initial, IEnumerable<string> suggestions = null)
        {
            var window = new Window
            {
                Title = title,
                Owner = owner,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };

            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });

            var input = new ComboBox { IsEditable = true, Text = initial ?? string.Empty, MinHeight = 24 };
            foreach (string s in suggestions ?? Enumerable.Empty<string>()) input.Items.Add(s);
            panel.Children.Add(input);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
            ok.Click += (s, e) => window.DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            window.Content = panel;
            window.Loaded += (s, e) => input.Focus();
            return window.ShowDialog() == true ? (input.Text ?? string.Empty).Trim() : null;
        }
    }
}
