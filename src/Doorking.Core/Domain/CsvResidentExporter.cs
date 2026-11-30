using System.Globalization;
using System.Text.RegularExpressions;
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

/// <summary>
/// Parses resident/vendor CSV text using <see cref="CsvReader"/> without reflection (NativeAOT-safe).
/// Supports both simple CSV (<c>directoryCode,name,phone,entryCode,cards,type,note</c>) and DoorKing export CSV
/// (<c>DC,N,AC,P,EC,SL,H,FL,ER,DEVICE1..</c> or <c>Dir,Resident,AAC,PHONE,ENT,SL,H,FL,ER,Device,DEVICE2..</c>).
/// </summary>
public static partial class CsvResidentImporter
{
    [GeneratedRegex(@"[^a-z0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumericRegex();

    [GeneratedRegex(@"^(cards?|device\d*)$", RegexOptions.CultureInvariant)]
    private static partial Regex CardColumnRegex();

    [GeneratedRegex(@"[\s,;]+", RegexOptions.CultureInvariant)]
    private static partial Regex CardSplitRegex();

    [GeneratedRegex(@"\D", RegexOptions.CultureInvariant)]
    private static partial Regex NonDigitRegex();

    public static List<ResidentEditRequest> Parse(string? csvText)
    {
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return [];
        }

        var options = new CsvReaderOptions
        {
            HasHeader = true,
            SkipEmptyLines = true,
            TrimWhitespace = true,
            FormatProvider = CultureInfo.InvariantCulture,
            FieldCountMismatch = CsvFieldCountHandling.Allow,
            MissingField = CsvMissingFieldHandling.ReturnEmpty,
        };

        using var reader = CsvReader.FromText(csvText, options);
        reader.ReadHeader();

        var rawHeaders = reader.Headers;
        if (rawHeaders.Count == 0)
        {
            return [];
        }

        var headers = new string[rawHeaders.Count];
        for (var i = 0; i < rawHeaders.Count; i++)
        {
            headers[i] = NonAlphanumericRegex().Replace(rawHeaders[i].Trim().ToLowerInvariant(), string.Empty);
        }

        var codeCol = FindColumn(headers, "directorycode", "dir", "code", "dc");
        var nameCol = FindColumn(headers, "name", "resident", "n");
        var typeCol = FindColumn(headers, "type");
        var vendorCol = FindColumn(headers, "vendor");
        var hiddenCol = FindColumn(headers, "hidden", "h");
        var areaCodeCol = FindColumn(headers, "areacode", "aac", "ac");
        var phoneCol = FindColumn(headers, "phone", "phonenumber", "p");
        var entryCol = FindColumn(headers, "entrycode", "ent", "ec");
        var securityCol = FindColumn(headers, "securitylevel", "security", "sl");
        var floorCol = FindColumn(headers, "floor", "fl");
        var elevatorCol = FindColumn(headers, "elevatorref", "elevator", "er");
        var emailCol = FindColumn(headers, "email");
        var noteCol = FindColumn(headers, "residentnotes", "note", "notes");

        var cardCols = new List<int>();
        for (var i = 0; i < headers.Length; i++)
        {
            if (CardColumnRegex().IsMatch(headers[i]))
            {
                cardCols.Add(i);
            }
        }

        var rows = new List<ResidentEditRequest>();
        while (reader.Read())
        {
            var directoryCode = ReadCell(reader, codeCol);
            var name = ReadCell(reader, nameCol);
            if (string.IsNullOrEmpty(directoryCode) && string.IsNullOrEmpty(name))
            {
                continue;
            }

            var rawArea = NonDigitRegex().Replace(ReadCell(reader, areaCodeCol), string.Empty);
            var rawPhone = NonDigitRegex().Replace(ReadCell(reader, phoneCol), string.Empty);
            var (areaCode, phone) = SplitAreaAndPhone(rawArea, rawPhone);

            var cards = new List<string>();
            var seenCards = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cardCol in cardCols)
            {
                var cell = ReadCell(reader, cardCol);
                if (string.IsNullOrEmpty(cell))
                {
                    continue;
                }

                foreach (var token in CardSplitRegex().Split(cell))
                {
                    var trimmed = token.Trim();
                    if (trimmed.Length > 0 && seenCards.Add(trimmed))
                    {
                        cards.Add(trimmed);
                    }
                }
            }

            string? type = null;
            bool? vendor = null;
            var rawType = ReadCell(reader, typeCol);
            var rawVendor = ReadCell(reader, vendorCol);
            if (!string.IsNullOrEmpty(rawType))
            {
                var isVendor = string.Equals(rawType, "vendor", StringComparison.OrdinalIgnoreCase);
                type = isVendor ? "Vendor" : "Resident";
                vendor = isVendor;
            }
            else if (!string.IsNullOrEmpty(rawVendor))
            {
                var parsedVendor = ParseOptionalBool(rawVendor);
                if (parsedVendor.HasValue)
                {
                    vendor = parsedVendor.Value;
                    type = parsedVendor.Value ? "Vendor" : "Resident";
                }
            }

            var hidden = ParseOptionalBool(ReadCell(reader, hiddenCol));
            var entryCode = ReadCell(reader, entryCol);
            var securityLevel = ReadCell(reader, securityCol);
            var floor = ReadCell(reader, floorCol);
            var elevatorRef = ReadCell(reader, elevatorCol);
            var email = ReadCell(reader, emailCol);
            var note = ReadCell(reader, noteCol);

            rows.Add(new ResidentEditRequest
            {
                DirectoryCode = directoryCode,
                Name = name,
                Type = type,
                Vendor = vendor,
                Hidden = hidden,
                AreaCode = string.IsNullOrEmpty(areaCode) ? null : areaCode,
                Phone = string.IsNullOrEmpty(phone) ? null : phone,
                EntryCode = string.IsNullOrEmpty(entryCode) ? null : entryCode,
                SecurityLevel = string.IsNullOrEmpty(securityLevel) ? null : securityLevel,
                Floor = string.IsNullOrEmpty(floor) ? null : floor,
                ElevatorRef = string.IsNullOrEmpty(elevatorRef) ? null : elevatorRef,
                Cards = cards.Count > 0 ? cards : null,
                Email = string.IsNullOrEmpty(email) ? null : email,
                Note = string.IsNullOrEmpty(note) ? null : note,
            });
        }

        return rows;
    }

    private static int FindColumn(string[] headers, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            var idx = Array.IndexOf(headers, candidate);
            if (idx >= 0)
            {
                return idx;
            }
        }

        return -1;
    }

    private static string ReadCell(CsvReader reader, int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= reader.FieldCount)
        {
            return string.Empty;
        }

        return (reader.GetString(columnIndex) ?? string.Empty).Trim();
    }

    private static (string AreaCode, string Phone) SplitAreaAndPhone(string rawArea, string rawPhone)
    {
        if (!string.IsNullOrEmpty(rawArea))
        {
            return (rawArea, rawPhone);
        }

        if (rawPhone.Length == 11 && rawPhone[0] == '1')
        {
            return (rawPhone[..4], rawPhone[4..]);
        }

        if (rawPhone.Length == 10)
        {
            return (rawPhone[..3], rawPhone[3..]);
        }

        return (string.Empty, rawPhone);
    }

    private static bool? ParseOptionalBool(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (raw.Equals("y", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("1", StringComparison.Ordinal))
        {
            return true;
        }

        if (raw.Equals("n", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("no", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("0", StringComparison.Ordinal))
        {
            return false;
        }

        return null;
    }
}
