using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Single authoritative editable row for Device Association.
/// Carries an immutable <see cref="Id"/> and saved <see cref="Original"/> snapshot alongside the
/// live editable values so validation errors, conflicts, and redraws never lose typing or identity.
/// </summary>
public sealed class DeviceAssociationRow
{
    public DeviceAssociationRow(DeviceRangeDto? original, string name, string from, string to)
    {
        Id = Guid.NewGuid();
        Original = original is null
            ? null
            : new DeviceRangeDto
            {
                Name = (original.Name ?? string.Empty).Trim(),
                From = (original.From ?? string.Empty).Trim(),
                To = (original.To ?? string.Empty).Trim(),
            };
        Name = name ?? string.Empty;
        From = from ?? string.Empty;
        To = to ?? string.Empty;
    }

    public Guid Id { get; }
    public DeviceRangeDto? Original { get; set; }
    public string Name { get; set; }
    public string From { get; set; }
    public string To { get; set; }
    public bool IsRemoved { get; set; }

    public DeviceRangeDto ToDto() => new()
    {
        Name = Name.Trim(),
        From = From.Trim(),
        To = To.Trim(),
    };

    public bool MatchesSaved(DeviceRangeDto saved) =>
        Original is not null
        && string.Equals((Original.Name ?? string.Empty).Trim(), (saved.Name ?? string.Empty).Trim(), StringComparison.Ordinal)
        && string.Equals((Original.From ?? string.Empty).Trim(), (saved.From ?? string.Empty).Trim(), StringComparison.Ordinal)
        && string.Equals((Original.To ?? string.Empty).Trim(), (saved.To ?? string.Empty).Trim(), StringComparison.Ordinal);

    public bool IsDirty =>
        IsRemoved
        || Original is null
        || !string.Equals(Name.Trim(), (Original.Name ?? string.Empty).Trim(), StringComparison.Ordinal)
        || !string.Equals(From.Trim(), (Original.From ?? string.Empty).Trim(), StringComparison.Ordinal)
        || !string.Equals(To.Trim(), (Original.To ?? string.Empty).Trim(), StringComparison.Ordinal);
}

/// <summary>
/// Single authoritative editable row for Alert Extra Recipients.
/// Carries an immutable <see cref="Id"/> and saved <see cref="Original"/> snapshot alongside the
/// live editable values so duplicate checks, removals, conflicts, and redraws match by identity.
/// </summary>
public sealed class AlertRecipientRow
{
    public AlertRecipientRow(AlertExtraRecipient? original, string email, string? label, IEnumerable<string> categories)
    {
        Id = Guid.NewGuid();
        Original = original is null
            ? null
            : new AlertExtraRecipient
            {
                Email = (original.Email ?? string.Empty).Trim(),
                Label = original.Label,
                Categories = [.. original.Categories],
            };
        Email = email ?? string.Empty;
        Label = label ?? string.Empty;
        Categories = [.. categories];
    }

    public Guid Id { get; }
    public AlertExtraRecipient? Original { get; set; }
    public string? LastServerRevision { get; set; }
    public string Email { get; set; }
    public string Label { get; set; }
    public List<string> Categories { get; set; }
    public bool IsRemoved { get; set; }

    public AlertExtraRecipient ToDto() => new()
    {
        Email = Email.Trim(),
        Label = string.IsNullOrWhiteSpace(Label) ? null : Label.Trim(),
        Categories = [.. Categories],
    };

    public bool MatchesSaved(AlertExtraRecipient saved) =>
        Original is not null
        && string.Equals(Original.Email.Trim(), saved.Email.Trim(), StringComparison.OrdinalIgnoreCase);

    public bool IsOriginalEqualTo(AlertExtraRecipient saved) =>
        MatchesSaved(saved)
        && string.Equals((Original?.Label ?? string.Empty).Trim(), (saved.Label ?? string.Empty).Trim(), StringComparison.Ordinal)
        && Original!.Categories.OrderBy(c => c, StringComparer.Ordinal)
            .SequenceEqual(saved.Categories.OrderBy(c => c, StringComparer.Ordinal), StringComparer.Ordinal);

    public bool IsDirty =>
        IsRemoved
        || Original is null
        || !string.Equals(Email.Trim(), Original.Email.Trim(), StringComparison.OrdinalIgnoreCase)
        || !string.Equals(Label.Trim(), (Original.Label ?? string.Empty).Trim(), StringComparison.Ordinal)
        || !Categories.OrderBy(c => c, StringComparer.Ordinal)
            .SequenceEqual(Original.Categories.OrderBy(c => c, StringComparer.Ordinal), StringComparer.Ordinal);
}
