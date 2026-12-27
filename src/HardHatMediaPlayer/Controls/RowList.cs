using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using HardHatMediaPlayer.ViewModels;

namespace HardHatMediaPlayer.Controls;

/// <summary>
/// The library list. Rows are exposed to screen readers and UI Automation by their label
/// and can be activated (Invoke), the same as clicking them.
/// </summary>
public sealed class RowList : ListBox
{
    /// <summary>Card width for the space available: two in a narrow panel, more as it gets wider.</summary>
    public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(nameof(CardWidth), typeof(double), typeof(RowList), new PropertyMetadata(130.0));
    public double CardWidth { get => (double)GetValue(CardWidthProperty); private set => SetValue(CardWidthProperty, value); }

    /// <summary>The width of headings and other full-width rows among the cards.</summary>
    public static readonly DependencyProperty FullWidthProperty = DependencyProperty.Register(nameof(FullWidth), typeof(double), typeof(RowList), new PropertyMetadata(260.0));
    public double FullWidth { get => (double)GetValue(FullWidthProperty); private set => SetValue(FullWidthProperty, value); }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        // Room for the padding and a scroll bar, so cards don't rearrange when it appears.
        var width = Math.Max(120, sizeInfo.NewSize.Width - Padding.Left - Padding.Right - 14);
        FullWidth = width;
        CardWidth = Math.Floor(width / Math.Max(2, Math.Floor(width / 190)));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RowListPeer(this);

    private sealed class RowListPeer : ListBoxAutomationPeer
    {
        public RowListPeer(ListBox owner) : base(owner) { }

        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new RowPeer(item, this);
    }

    private sealed class RowPeer : ListBoxItemAutomationPeer, IInvokeProvider
    {
        public RowPeer(object item, SelectorAutomationPeer owner) : base(item, owner) { }

        protected override string GetNameCore() => Item switch
        {
            ItemRow row => row.Label,
            SectionRow section => section.Title,
            QueueItem queued => queued.Title,
            _ => base.GetNameCore(),
        };

        protected override string GetItemStatusCore() => Item is QueueItem { IsCurrent: true } ? "Now playing" : base.GetItemStatusCore();

        public override object GetPattern(PatternInterface pattern) =>
            pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);

        public void Invoke()
        {
            // Deferred like WPF's own button peers, so a row that opens a dialog doesn't block the automation client.
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            if (Item is PanelRow row) dispatcher.BeginInvoke(row.Activate);
            else if (Item is QueueItem { Play: { } play }) dispatcher.BeginInvoke(play);
        }
    }
}
