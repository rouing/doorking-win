using System.Globalization;
using CsvHelper;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Exports residents to RFC 4180 CSV using <see cref="CsvWriter"/> without reflection (NativeAOT-safe).
/// </summary>
public static class CsvResidentExporter
{
    private static readonly string[] HeaderColumns =
    [
        "DirectoryCode",
        "Name",
        "Type",
        "Hidden",
        "AreaCode",
        "Phone",
        "EntryCode",
        "SecurityLevel",
        "Floor",
        "ElevatorRef",
        "Cards",
        "Email",
        "Note",
    ];

    public static string Export(IEnumerable<ResidentRowDto> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var options = new CsvWriterOptions
        {
            FormatProvider = CultureInfo.InvariantCulture,
            NewLine = "\n",
        };
        using var csv = CsvWriter.Create(writer, options);

        csv.WriteHeader(HeaderColumns);

        foreach (var row in rows)
        {
            csv.WriteField(row.DirectoryCode);
            csv.WriteField(row.Name);
            csv.WriteField(row.Type);
            csv.WriteField(row.Hidden ? "true" : "false");
            csv.WriteField(row.AreaCode);
            csv.WriteField(row.Phone);
            csv.WriteField(row.EntryCode);
            csv.WriteField(row.SecurityLevel ?? string.Empty);
            csv.WriteField(row.Floor ?? string.Empty);
            csv.WriteField(row.ElevatorRef ?? string.Empty);
            csv.WriteField(string.Join("; ", row.Cards));
            csv.WriteField(row.Email ?? string.Empty);
            csv.WriteField(row.Note ?? string.Empty);
            csv.EndRecord();
        }

        csv.Flush();
        return writer.ToString();
    }
}
