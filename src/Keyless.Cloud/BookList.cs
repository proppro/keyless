using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Keyless.App;

// VirtualizingStackPanel recycles rows while scrolling, but drops its pool on
// an ItemsSource reset. Reuse detached rows across filters of the same book.
internal sealed class BookList : ListBox
{
    private readonly Stack<ListBoxItem> _spare = new();
    private bool _filtering;
    private bool _scrolled;

    public BookList() => AddHandler(ScrollViewer.ScrollChangedEvent,
        new ScrollChangedEventHandler((_, e) => _scrolled = e.VerticalOffset > 0));

    internal void Replace(IEnumerable? rows, bool sameBook = false)
    {
        if (!sameBook) _spare.Clear();
        _filtering = sameBook;
        try { ItemsSource = rows; }
        finally { _filtering = false; }
        if (sameBook && _scrolled && Items.Count > 0) ScrollIntoView(Items[0]);
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        base.ClearContainerForItemOverride(element, item);
        if (_filtering && element is ListBoxItem row && _spare.Count < 16)
            _spare.Push(row);
    }

    protected override DependencyObject GetContainerForItemOverride()
    {
        while (_spare.TryPop(out var row))
            if (VisualTreeHelper.GetParent(row) == null && row.Parent == null) return row;
        return base.GetContainerForItemOverride();
    }
}
