using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="LogPaneViewModel"/>; the output follows new lines while it is scrolled to the end.</summary>
public sealed partial class LogPane : UserControl
{
    private LogPaneViewModel? _watched;

    public LogPane()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_watched is not null)
            {
                _watched.Lines.CollectionChanged -= OnLinesChanged;
            }

            _watched = DataContext as LogPaneViewModel;
            if (_watched is not null)
            {
                _watched.Lines.CollectionChanged += OnLinesChanged;
            }
        };
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add)
        {
            return;
        }

        var atEnd = LogScroll.Offset.Y >= LogScroll.Extent.Height - LogScroll.Viewport.Height - 24;
        if (atEnd)
        {
            Dispatcher.UIThread.Post(LogScroll.ScrollToEnd, DispatcherPriority.Background);
        }
    }
}
