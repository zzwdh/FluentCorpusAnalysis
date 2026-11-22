using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace WordZ.App;

/// <summary>The displayed page is a real UI Automation table; row selection remains ListView's.</summary>
internal sealed class AccessibleResultTable : ListView
{
    public AccessibleResultTable()
    {
        // Cells must remain focusable for arrows and UI Automation. Treat the complete
        // table as one Tab scope, remembering its most recently focused descendant.
        TabFocusNavigation = KeyboardNavigationMode.Once;
    }

    public Func<IReadOnlyList<FrameworkElement>> Headers { get; set; } = () => [];
    public int TableColumnCount { get; set; }

    public AccessibleResultCell? CellAt(int row, int column)
    {
        if (row < 0 || row >= Items.Count) return null;
        var item = Items[row] as ListViewItem ?? ContainerFromIndex(row) as ListViewItem;
        var cells = item?.ContentTemplateRoot switch
        {
            ContentControl { Content: StackPanel templateCells } => templateCells,
            StackPanel templateCells => templateCells,
            _ => item?.Content as StackPanel
        };
        return cells is not null && column >= 0 && column < cells.Children.Count ? cells.Children[column] as AccessibleResultCell : null;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePeer(this);

    private sealed class TablePeer(AccessibleResultTable owner) : ListViewAutomationPeer(owner), IGridProvider, ITableProvider
    {
        protected override string GetClassNameCore() => nameof(AccessibleResultTable);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataGrid;
        protected override object GetPatternCore(PatternInterface patternInterface)
            => patternInterface is PatternInterface.Grid or PatternInterface.Table ? this : base.GetPatternCore(patternInterface);
        public int ColumnCount => owner.TableColumnCount;
        public int RowCount => owner.Items.Count;
        public RowOrColumnMajor RowOrColumnMajor => RowOrColumnMajor.RowMajor;
        public IRawElementProviderSimple GetItem(int row, int column)
        {
            if (row < 0 || row >= RowCount || column < 0 || column >= ColumnCount) throw new ArgumentOutOfRangeException(nameof(row));
            if (owner.CellAt(row, column) is null) { owner.ScrollIntoView(owner.Items[row]); owner.UpdateLayout(); }
            var cell = owner.CellAt(row, column) ?? throw new ArgumentOutOfRangeException(nameof(row));
            return ProviderFromPeer(CreatePeerForElement(cell));
        }
        public IRawElementProviderSimple[] GetColumnHeaders()
            => owner.Headers().Select(header => ProviderFromPeer(CreatePeerForElement(header))).ToArray();
        public IRawElementProviderSimple[] GetRowHeaders() => [];
    }
}

internal sealed class AccessibleResultCell : ContentControl
{
    public required AccessibleResultTable Table { get; init; }
    public int TableRow { get; init; }
    public int TableColumn { get; init; }
    public string CellValue { get; init; } = "";

    public AccessibleResultCell()
    {
        IsTabStop = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Content);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new CellPeer(this);

    private sealed class CellPeer(AccessibleResultCell owner) : FrameworkElementAutomationPeer(owner), IGridItemProvider, ITableItemProvider, IValueProvider
    {
        protected override string GetClassNameCore() => nameof(AccessibleResultCell);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataItem;
        protected override object GetPatternCore(PatternInterface patternInterface)
            => patternInterface is PatternInterface.GridItem or PatternInterface.TableItem or PatternInterface.Value ? this : base.GetPatternCore(patternInterface);
        // The cell exposes its complete value even when the visible text is trimmed.
        protected override IList<AutomationPeer> GetChildrenCore() => [];
        public int Row => owner.TableRow;
        public int Column => owner.TableColumn;
        public int RowSpan => 1;
        public int ColumnSpan => 1;
        public IRawElementProviderSimple ContainingGrid => ProviderFromPeer(CreatePeerForElement(owner.Table));
        public IRawElementProviderSimple[] GetColumnHeaderItems()
        {
            var headers = owner.Table.Headers();
            return Column < headers.Count ? [ProviderFromPeer(CreatePeerForElement(headers[Column]))] : [];
        }
        public IRawElementProviderSimple[] GetRowHeaderItems() => [];
        public bool IsReadOnly => true;
        public string Value => owner.CellValue;
        public void SetValue(string value) => throw new InvalidOperationException("Analysis results are read-only.");
    }
}
