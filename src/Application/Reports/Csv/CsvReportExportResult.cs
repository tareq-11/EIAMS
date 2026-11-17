namespace Application.Reports.Csv;

public sealed record CsvReportExportResult(string FileName, byte[] Content, int TotalRows);
