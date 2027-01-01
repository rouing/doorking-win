using System.Globalization;
using System.Text.RegularExpressions;
using CsvHelper;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;

namespace Doorking.Core.Domain;

/// <summary>
/// Exports residents to RFC 4180 CSV using <see cref="CsvWriter"/> without reflection (NativeAOT-safe).
/// </summary>
public static partial class CsvResidentExporter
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

    private static readonly string[] HeaderColumns1812 =
    [
        "DirectoryCode",
        "DeviceOnly",
        "Name",
        "Phone",
        "DeviceType",
        "DeviceNumber",
        "EntryCode",
        "TimeZone",
        "RelayMode",
        "Email",
        "Note",
    ];

    [GeneratedRegex("^'*(?:[\\t\\r\\n]|[\\t\\r\\n ]*[=+\\-@])")]
    private static partial Regex FormulaTriggerRegex();

    // Neutralizes spreadsheet formula injection by prefixing cells that start with formula triggers.
    public static string SanitizeFormulaCell(string? value) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : FormulaTriggerRegex().IsMatch(value)
                ? $"'{value}"
                : value;

    // Exact inverse of SanitizeFormulaCell: strips one leading apostrophe only when the remainder would have triggered sanitization.
    public static string UnsanitizeFormulaCell(string? value)
    {
        if (string.IsNullOrEmpty(value) || value[0] != '\'')
        {
            return value ?? string.Empty;
        }

        var rest = value[1..];
        return FormulaTriggerRegex().IsMatch(rest) ? rest : value;
    }

    public static string Export(IEnumerable<ResidentRowDto> rows, bool isSeries1812 = false)
    {
        ArgumentNullException.ThrowIfNull(rows);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var options = new CsvWriterOptions
        {
            FormatProvider = CultureInfo.InvariantCulture,
            NewLine = "\n",
        };
        using var csv = CsvWriter.Create(writer, options);

        if (isSeries1812)
        {
            csv.WriteHeader(HeaderColumns1812);
            var ordered = rows
                .OrderBy(r => r.SlotIndex ?? Series1812ResidentHelper.ParseSlotKey(r.DirectoryCode) ?? int.MaxValue)
                .ThenBy(r => r.DirectoryCode, StringComparer.Ordinal);

            foreach (var row in ordered)
            {
                var tzText = row.TimeZones is { Count: > 0 }
                    ? string.Join(" ", row.TimeZones.Select(tz => $"T{tz}"))
                    : string.Empty;

                csv.WriteField(SanitizeFormulaCell(row.DirectoryCode));
                csv.WriteField(row.DeviceOnly == true ? "true" : "false");
                csv.WriteField(SanitizeFormulaCell(row.Name));
                csv.WriteField(SanitizeFormulaCell(row.Phone));
                csv.WriteField(SanitizeFormulaCell(row.DevType));
                csv.WriteField(SanitizeFormulaCell(row.DeviceNumber));
                csv.WriteField(SanitizeFormulaCell(row.EntryCode));
                csv.WriteField(SanitizeFormulaCell(tzText));
                csv.WriteField(SanitizeFormulaCell(row.RelayMode));
                csv.WriteField(SanitizeFormulaCell(row.Email));
                csv.WriteField(SanitizeFormulaCell(row.Note));
                csv.EndRecord();
            }

            csv.Flush();
            return writer.ToString();
        }

        csv.WriteHeader(HeaderColumns);

        foreach (var row in rows)
        {
            csv.WriteField(SanitizeFormulaCell(row.DirectoryCode));
            csv.WriteField(SanitizeFormulaCell(row.Name));
            csv.WriteField(SanitizeFormulaCell(row.Type));
            csv.WriteField(row.Hidden ? "true" : "false");
            csv.WriteField(SanitizeFormulaCell(row.AreaCode));
            csv.WriteField(SanitizeFormulaCell(row.Phone));
            csv.WriteField(SanitizeFormulaCell(row.EntryCode));
            csv.WriteField(SanitizeFormulaCell(row.SecurityLevel));
            csv.WriteField(SanitizeFormulaCell(row.Floor));
            csv.WriteField(SanitizeFormulaCell(row.ElevatorRef));
            csv.WriteField(SanitizeFormulaCell(string.Join("; ", row.Cards)));
            csv.WriteField(SanitizeFormulaCell(row.Email));
            csv.WriteField(SanitizeFormulaCell(row.Note));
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

    [GeneratedRegex(@"[\s-]+", RegexOptions.CultureInvariant)]
    private static partial Regex DevTypeSeparatorRegex();

    public static List<ResidentEditRequest> Parse(string? csvText, bool isSeries1812 = false)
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

        var codeCol = FindColumn(headers, "directorycode", "slot", "dir", "code", "dc");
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
        var deviceOnlyCol = FindColumn(headers, "deviceonly");
        var devTypeCol = FindColumn(headers, "devicetype", "devtype");
        var deviceNumberCol = FindColumn(headers, "devicenumber", "devnumber", "devnum");
        var timeZoneCol = FindColumn(headers, "timezone", "timezones", "tz");
        var relayModeCol = FindColumn(headers, "relaymode", "mode");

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
            var entryCode = ReadCell(reader, entryCol);
            var deviceNumber = ReadCell(reader, deviceNumberCol);

            if (isSeries1812)
            {
                if (string.IsNullOrEmpty(directoryCode)
                    && string.IsNullOrEmpty(name)
                    && string.IsNullOrEmpty(deviceNumber)
                    && string.IsNullOrEmpty(entryCode))
                {
                    continue;
                }

                var rawPhone1812 = ReadCell(reader, phoneCol);
                var email1812 = ReadCell(reader, emailCol);
                var note1812 = ReadCell(reader, noteCol);
                var rawDeviceOnly = ParseOptionalBool(ReadCell(reader, deviceOnlyCol));
                var slotIndex = Series1812ResidentHelper.ParseSlotKey(directoryCode);
                var deviceOnly = slotIndex.HasValue
                    ? slotIndex.Value >= Series1812ResidentHelper.DirSlots
                    : rawDeviceOnly == true;

                var devType = DevTypeSeparatorRegex().Replace(ReadCell(reader, devTypeCol).ToLowerInvariant(), "_");
                if (string.IsNullOrEmpty(devType) && string.IsNullOrEmpty(deviceNumber) && !string.IsNullOrEmpty(entryCode))
                {
                    devType = "access_code";
                    deviceNumber = entryCode;
                }

                var timeZones = ParseTimeZones(ReadCell(reader, timeZoneCol));
                var rawRelayMode = ReadCell(reader, relayModeCol).ToLowerInvariant();
                var relayMode = rawRelayMode is "momentary" or "hold" ? rawRelayMode : null;

                rows.Add(new ResidentEditRequest
                {
                    DirectoryCode = directoryCode,
                    SlotIndex = slotIndex,
                    DeviceOnly = deviceOnly ? true : null,
                    Name = string.IsNullOrEmpty(name) ? null : name,
                    Phone = string.IsNullOrEmpty(rawPhone1812) ? null : rawPhone1812,
                    DevType = string.IsNullOrEmpty(devType) ? null : devType,
                    DeviceNumber = string.IsNullOrEmpty(deviceNumber) ? null : deviceNumber,
                    EntryCode = string.IsNullOrEmpty(entryCode) ? null : entryCode,
                    TimeZones = timeZones.Count > 0 ? timeZones : null,
                    RelayMode = relayMode,
                    Email = string.IsNullOrEmpty(email1812) ? null : email1812,
                    Note = string.IsNullOrEmpty(note1812) ? null : note1812,
                });
                continue;
            }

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
            var securityLevel = ReadCell(reader, securityCol);
            var floor = ReadCell(reader, floorCol);
            var elevatorRef = ReadCell(reader, elevatorCol);
            var email = ReadCell(reader, emailCol);
            var note = ReadCell(reader, noteCol);

            rows.Add(new ResidentEditRequest
            {
                DirectoryCode = directoryCode,
                Name = string.IsNullOrEmpty(name) ? null : name,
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

    private static List<int> ParseTimeZones(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<int>();
        var seen = new HashSet<int>();
        foreach (var token in CardSplitRegex().Split(raw))
        {
            var trimmed = token.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (trimmed[0] is 'T' or 't')
            {
                trimmed = trimmed[1..];
            }

            if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var tz)
                && tz is >= 0 and <= 6
                && seen.Add(tz))
            {
                result.Add(tz);
            }
        }

        return result;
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

        return CsvResidentExporter.UnsanitizeFormulaCell(reader.GetString(columnIndex)).Trim();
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
