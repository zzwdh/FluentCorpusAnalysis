using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private int _activeResultColumn;
    private int _resultKeyboardAnchor = -1;

    private async Task HandleResultGridKeyAsync(KeyRoutedEventArgs e)
    {
        if (_resultList is not AccessibleResultTable table || table.Items.Count == 0) return;
        var control = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        var shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
        AccessibleResultCell? focused = null;
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is AccessibleResultCell cell) { focused = cell; break; }
            if (ReferenceEquals(node, table)) break;
        }
        var row = focused?.TableRow ?? Math.Max(0, table.SelectedIndex);
        var column = Math.Clamp(focused?.TableColumn ?? _activeResultColumn, 0, Math.Max(0, _columnOrder.Count - 1));
        if (focused is not null && e.Key == VirtualKey.Enter && table.Items[row] is ListViewItem { Tag: ResultRow sourceRow })
        {
            e.Handled = true;
            try { await LocateRowAsync(sourceRow); } catch (Exception ex) { ShowError(ex); }
            return;
        }
        if (control && e.Key == VirtualKey.Space)
        {
            e.Handled = true;
            var selected = table.Items[row];
            if (table.SelectedItems.Contains(selected)) table.SelectedItems.Remove(selected); else table.SelectedItems.Add(selected);
            return;
        }
        if (control && e.Key == VirtualKey.C)
        {
            e.Handled = true;
            if (shift && table.CellAt(row, column) is { } current)
            {
                var package = new DataPackage(); package.SetText(current.CellValue); Clipboard.SetContent(package);
                Notify(L("已复制单元格。", "Copied cell."));
            }
            else
            {
                if (table.SelectedItems.Count == 0) table.SelectedIndex = row;
                try { await CopySelectedRowsAsync(); } catch (Exception ex) { ShowError(ex); }
            }
            return;
        }
        if (e.Key == VirtualKey.F2)
        {
            e.Handled = true;
            if (table.Headers().ElementAtOrDefault(column) is Control header) header.Focus(FocusState.Keyboard);
            return;
        }
        var move = true;
        switch (e.Key)
        {
            case VirtualKey.Left: column--; break;
            case VirtualKey.Right: column++; break;
            case VirtualKey.Up: row--; break;
            case VirtualKey.Down: row++; break;
            case VirtualKey.Home: column = 0; if (control) row = 0; break;
            case VirtualKey.End: column = _columnOrder.Count - 1; if (control) row = table.Items.Count - 1; break;
            case VirtualKey.PageUp:
                if (_pageIndex > 0) { ChangeResultPage(-1); row = 0; }
                break;
            case VirtualKey.PageDown:
                if ((_pageIndex + 1) * PageSize < _visibleRows.Count) { ChangeResultPage(1); row = 0; }
                break;
            default: move = false; break;
        }
        if (!move) return;
        e.Handled = true;
        row = Math.Clamp(row, 0, table.Items.Count - 1);
        column = Math.Clamp(column, 0, _columnOrder.Count - 1);
        _activeResultColumn = column;
        if (shift)
        {
            if (_resultKeyboardAnchor < 0 || _resultKeyboardAnchor >= table.Items.Count)
                _resultKeyboardAnchor = Math.Clamp(focused?.TableRow ?? table.SelectedIndex, 0, table.Items.Count - 1);
            if (!control) table.SelectedItems.Clear();
            for (var selected = Math.Min(_resultKeyboardAnchor, row); selected <= Math.Max(_resultKeyboardAnchor, row); selected++)
                if (!table.SelectedItems.Contains(table.Items[selected])) table.SelectedItems.Add(table.Items[selected]);
        }
        else if (!control) { table.SelectedIndex = row; _resultKeyboardAnchor = row; }
        table.ScrollIntoView(table.Items[row]);
        table.CellAt(row, column)?.StartBringIntoView();
        table.CellAt(row, column)?.Focus(FocusState.Keyboard);
    }
}
