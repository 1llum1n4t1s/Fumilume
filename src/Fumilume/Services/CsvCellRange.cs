namespace Fumilume.Services;

public readonly record struct CsvCellRange(
    int Row,
    int Column,
    int RowCount,
    int ColumnCount);
