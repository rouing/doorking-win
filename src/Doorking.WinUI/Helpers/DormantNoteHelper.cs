using Doorking.Core.Domain;
using Doorking.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Helpers;

/// <summary>
/// Shared WinUI builders and binders for informational dormant-value <see cref="InfoBar"/> notices,
/// matching the <c>AccountHiddenStaffGatesInfoBar</c> pattern (<c>Severity="Informational"</c>, <c>IsClosable="False"</c>).
/// </summary>
public static class DormantNoteHelper
{
    public const string DefaultTitle = "Stored settings not currently in use";

    /// <summary>Creates a non-closable informational <see cref="InfoBar"/> with the given title and message.</summary>
    public static InfoBar CreateInfoBar(string title, string message, string? automationId = null)
    {
        var bar = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = false,
            IsOpen = true,
            Title = title,
            Message = message,
        };
        if (!string.IsNullOrWhiteSpace(automationId))
        {
            AutomationProperties.SetAutomationId(bar, automationId);
        }

        return bar;
    }

    /// <summary>Creates a non-closable informational <see cref="InfoBar"/> for one or more <see cref="DormantNoteDto"/> items, or <see langword="null"/> when empty.</summary>
    public static InfoBar? CreateInfoBar(
        IEnumerable<DormantNoteDto>? notes,
        string? title = null,
        string? automationId = null)
    {
        var list = CollectValidNotes(notes);
        if (list.Count == 0)
        {
            return null;
        }

        var (resolvedTitle, resolvedMessage) = FormatHeadingAndMessage(list, title);
        return CreateInfoBar(resolvedTitle, resolvedMessage, automationId);
    }

    /// <summary>Binds <paramref name="notes"/> onto an existing <see cref="InfoBar"/>, collapsing it when empty.</summary>
    public static void BindNotes(
        InfoBar? infoBar,
        IEnumerable<DormantNoteDto>? notes,
        string? defaultTitle = null)
    {
        var list = CollectValidNotes(notes);
        if (list.Count == 0)
        {
            BindMessage(infoBar, string.Empty, null);
            return;
        }

        var (resolvedTitle, resolvedMessage) = FormatHeadingAndMessage(list, defaultTitle);
        BindMessage(infoBar, resolvedTitle, resolvedMessage);
    }

    /// <summary>Binds a single plain message onto an existing <see cref="InfoBar"/>, collapsing it when blank.</summary>
    public static void BindMessage(InfoBar? infoBar, string title, string? message)
    {
        if (infoBar is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            infoBar.Title = string.Empty;
            infoBar.Message = string.Empty;
            infoBar.IsOpen = false;
            infoBar.Visibility = Visibility.Collapsed;
            return;
        }

        infoBar.Severity = InfoBarSeverity.Informational;
        infoBar.IsClosable = false;
        infoBar.Title = title;
        infoBar.Message = message.Trim();
        infoBar.IsOpen = true;
        infoBar.Visibility = Visibility.Visible;
    }

    private static List<DormantNoteDto> CollectValidNotes(IEnumerable<DormantNoteDto>? notes)
    {
        if (notes is null)
        {
            return [];
        }

        var list = new List<DormantNoteDto>();
        foreach (var note in notes)
        {
            if (note is not null && !string.IsNullOrWhiteSpace(note.Message))
            {
                list.Add(note);
            }
        }

        return list;
    }

    private static (string Title, string Message) FormatHeadingAndMessage(
        List<DormantNoteDto> notes,
        string? defaultTitle)
    {
        if (notes.Count == 1)
        {
            var single = notes[0];
            var title = !string.IsNullOrWhiteSpace(defaultTitle)
                ? defaultTitle
                : !string.IsNullOrWhiteSpace(single.Label)
                    ? $"{single.Label.Trim()} (stored, not in use)"
                    : DefaultTitle;
            return (title, single.Message.Trim());
        }

        return (
            string.IsNullOrWhiteSpace(defaultTitle) ? DefaultTitle : defaultTitle,
            SettingDormancyEvaluator.FormatNotesMessage(notes));
    }
}
