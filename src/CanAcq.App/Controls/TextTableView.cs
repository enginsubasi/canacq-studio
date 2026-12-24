using Avalonia.Media;

namespace CanAcq.App.Controls;

/// <summary>A plain table of texts. Rows marked as important are tinted.</summary>
public sealed class TextTableView : RowsView
{
    private IReadOnlyList<RowColumn> _columns = [new("", 100)];
    private IReadOnlyList<(string[] Cells, bool Marked)> _rows = [];
    private string _emptyText = "";

    protected override IReadOnlyList<RowColumn> Columns => _columns;
    protected override long RowCount => _rows.Count;
    protected override string EmptyText => _emptyText;

    public void Setup(string emptyText, params RowColumn[] columns)
    {
        _emptyText = emptyText;
        _columns = columns;
        UpdateRows();
    }

    public void Show(IReadOnlyList<(string[] Cells, bool Marked)> rows)
    {
        _rows = rows;
        UpdateRows();
    }

    protected override void DrawRows(DrawingContext context, long first, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var (cells, marked) = _rows[(int)first + i];
            DrawRowBackground(context, i, first + i == SelectedRow ? "Selection" : marked ? "Warning" : null);
            for (var c = 0; c < cells.Length; c++) DrawCell(context, i, c, cells[c]);
        }
    }
}
