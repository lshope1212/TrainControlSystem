using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Services;
using CTC.TestUI.Wpf.SampleData;
using CTC.Wpf.ViewModels;

namespace CTC.Wpf.Tests;

/// <summary>
/// The real CTC window (XAML included): the Automatic/Manual selector is bound to CTC's operating mode, each
/// mode shows its own tabs, the Manual Dispatch form binds without errors, and Dispatched Trains stays.
/// </summary>
[TestClass]
public class MainWindowOperatingModeTests
{
    private sealed class NullMessageSender : IMessageSender
    {
        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class => Task.CompletedTask;
    }

    /// <summary>Collects WPF data-binding errors, which WPF otherwise only writes to the debug output.</summary>
    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Errors.Add(message);
            }
        }
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && match(typed))
            {
                return typed;
            }

            if (Find(child, match) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

    private static string[] VisibleTabs(TabControl tabs) =>
        tabs.Items.OfType<TabItem>().Where(tab => tab.Visibility == Visibility.Visible).Select(tab => (string)tab.Header).ToArray();

    [STATestMethod]
    public void ModeSelector_SwitchesCtcMode_AndTheTabsEachModeOffers()
    {
        var listener = new BindingErrorListener();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

        var service = new CTCService(new NullMessageSender());
        var viewModel = new MainWindowViewModel(service);
        service.ApplyTrackLayout(SampleTrackLayout.Create());
        var window = new MainWindow(viewModel) { Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            window.Show();
            Pump();

            var tabs = Find<TabControl>(window, tab => tab.Items.OfType<TabItem>().Any(item => (string)item.Header == "Manual Dispatch"))!;
            Assert.IsNotNull(tabs);
            var automatic = Find<RadioButton>(window, radio => Equals(radio.Content, "Automatic"))!;
            var manual = Find<RadioButton>(window, radio => Equals(radio.Content, "Manual"))!;

            Assert.IsTrue(automatic.IsChecked, "Automatic is the start-up mode.");
            CollectionAssert.AreEqual(new[] { "Schedule Builder", "Dispatch Queue", "Dispatched Trains" }, VisibleTabs(tabs));
            Assert.AreEqual("Schedule Builder", ((TabItem)tabs.SelectedItem).Header);

            manual.IsChecked = true;
            Pump();

            Assert.AreEqual(CtcOperatingMode.Manual, service.OperatingMode);
            Assert.IsFalse(automatic.IsChecked);
            CollectionAssert.AreEqual(new[] { "Manual Dispatch", "Dispatched Trains" }, VisibleTabs(tabs));
            Assert.AreEqual("Manual Dispatch", ((TabItem)tabs.SelectedItem).Header, "The hidden Schedule Builder does not stay selected.");

            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => (string)tab.Header == "Dispatched Trains");
            Pump();
            Assert.AreEqual(OperationsTab.DispatchedTrains, viewModel.SelectedOperationsTab);

            automatic.IsChecked = true;
            Pump();
            Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);
            CollectionAssert.AreEqual(new[] { "Schedule Builder", "Dispatch Queue", "Dispatched Trains" }, VisibleTabs(tabs));
            Assert.AreEqual("Dispatched Trains", ((TabItem)tabs.SelectedItem).Header);

            // Show the Manual Dispatch form itself, so all of its bindings are evaluated.
            manual.IsChecked = true;
            Pump();
            Assert.AreEqual("Dispatched Trains", ((TabItem)tabs.SelectedItem).Header, "Offered in both modes, so it stays selected.");
            viewModel.SelectedOperationsTab = OperationsTab.ManualDispatch;
            Pump();
            Assert.AreEqual("Manual Dispatch", ((TabItem)tabs.SelectedItem).Header);
            window.UpdateLayout();
            Pump();
            Assert.IsNotNull(Find<Button>(window, button => Equals(button.Content, "Dispatch Train")));

            Assert.IsEmpty(listener.Errors, string.Join(Environment.NewLine, listener.Errors));

            // The listener does see binding errors: a deliberately broken one is reported.
            var probe = new TextBlock();
            probe.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("NoSuchProperty") { Source = viewModel });
            Assert.IsNotEmpty(listener.Errors, "The binding-error listener is not receiving WPF's binding errors.");
        }
        finally
        {
            window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }
    }
}
