using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Views;

public sealed partial class HistoryControl : UserControl, INotifyPropertyChanged
{
    [Flags]
    private enum SyncFlags
    {
        None = 0,
        Status = 1 << 0,
        Events = 1 << 1,
        Pulls = 1 << 2,
        LoginAuditStatus = 1 << 3,
        LoginAuditItems = 1 << 4,
        EmailsStatus = 1 << 5,
        EmailItems = 1 << 6,
        All = Status | Events | Pulls | LoginAuditStatus | LoginAuditItems | EmailsStatus | EmailItems,
    }

    private readonly HistoryViewModel _vm;
    private readonly DialogService _dialogService;

    private int _syncQueued;
    private int _pendingSyncFlags;

    private string _loadedPhone = string.Empty;
    private string _activeTab = "events";
    private bool _isBusy;
    private bool _isLoadingLoginAudit;
    private string _loginAuditErrorText = string.Empty;
    private bool _isLoadingEmails;
    private string _emailsErrorText = string.Empty;
    private string _emailLogDescriptionText = "Recent outbound emails for this gate (administrators only).";
    private string _emailLogEmptyText = "No outbound emails recorded for this gate.";
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public HistoryControl()
    {
        var services = App.CurrentApp.Services;
        _vm = services.GetRequiredService<HistoryViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<HistoryEventDto> EventItems { get; } = [];
    public ObservableCollection<PullArchiveEntryDto> PullItems { get; } = [];
    public ObservableCollection<LoginAuditEntryDto> LoginAuditItems { get; } = [];
    public ObservableCollection<OutboxEmailInfo> EmailItems { get; } = [];

    public bool IsEventsTab => string.Equals(_activeTab, "events", StringComparison.Ordinal);
    public bool IsPullsTab => string.Equals(_activeTab, "pulls", StringComparison.Ordinal);

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public bool IsLoadingLoginAudit
    {
        get => _isLoadingLoginAudit;
        private set
        {
            if (SetField(ref _isLoadingLoginAudit, value))
            {
                OnPropertyChanged(nameof(IsLoginAuditEmpty));
            }
        }
    }

    public string LoginAuditErrorText
    {
        get => _loginAuditErrorText;
        private set
        {
            if (SetField(ref _loginAuditErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsLoginAuditEmpty));
            }
        }
    }

    public bool IsLoginAuditEmpty =>
        !IsLoadingLoginAudit
        && string.IsNullOrWhiteSpace(LoginAuditErrorText)
        && LoginAuditItems.Count == 0
        && _vm.LoginAuditLoaded;

    public bool IsLoadingEmails
    {
        get => _isLoadingEmails;
        private set
        {
            if (SetField(ref _isLoadingEmails, value))
            {
                OnPropertyChanged(nameof(IsEmailsEmpty));
            }
        }
    }

    public string EmailsErrorText
    {
        get => _emailsErrorText;
        private set
        {
            if (SetField(ref _emailsErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsEmailsEmpty));
            }
        }
    }

    public string EmailLogDescriptionText
    {
        get => _emailLogDescriptionText;
        private set => SetField(ref _emailLogDescriptionText, value ?? string.Empty);
    }

    public string EmailLogEmptyText
    {
        get => _emailLogEmptyText;
        private set => SetField(ref _emailLogEmptyText, value ?? string.Empty);
    }

    public bool IsEmailsEmpty =>
        !IsLoadingEmails
        && string.IsNullOrWhiteSpace(EmailsErrorText)
        && EmailItems.Count == 0
        && _vm.EmailsLoaded;

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string BannerText
    {
        get => _bannerText;
        private set
        {
            if (SetField(ref _bannerText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerText);

    public async Task EnsureLoadedAsync(string gatePhone)
    {
        if (string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        if (string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPhone = gatePhone;
        await _vm.LoadAsync(gatePhone);
        ApplySync(SyncFlags.All);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Events.CollectionChanged += OnEventsCollectionChanged;
        _vm.PastPulls.CollectionChanged += OnPullsCollectionChanged;
        _vm.LoginAudit.CollectionChanged += OnLoginAuditCollectionChanged;
        _vm.Emails.CollectionChanged += OnEmailsCollectionChanged;
        ApplySync(SyncFlags.All);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Events.CollectionChanged -= OnEventsCollectionChanged;
        _vm.PastPulls.CollectionChanged -= OnPullsCollectionChanged;
        _vm.LoginAudit.CollectionChanged -= OnLoginAuditCollectionChanged;
        _vm.Emails.CollectionChanged -= OnEmailsCollectionChanged;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingSyncFlags, 0);
    }

    private void OnEventsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Events);

    private void OnPullsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Pulls);

    private void OnLoginAuditCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.LoginAuditItems);

    private void OnEmailsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.EmailItems);

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = e.PropertyName switch
        {
            nameof(HistoryViewModel.IsLoading)
                or nameof(HistoryViewModel.IsBusy)
                or nameof(HistoryViewModel.ErrorMessage)
                or nameof(HistoryViewModel.BannerMessage) => SyncFlags.Status,
            nameof(HistoryViewModel.IsLoadingLoginAudit)
                or nameof(HistoryViewModel.LoginAuditError)
                or nameof(HistoryViewModel.LoginAuditLoaded) => SyncFlags.LoginAuditStatus,
            nameof(HistoryViewModel.EmailsLoading)
                or nameof(HistoryViewModel.EmailsError)
                or nameof(HistoryViewModel.EmailsLoaded)
                or nameof(HistoryViewModel.EmailEnabled) => SyncFlags.EmailsStatus,
            _ => SyncFlags.None,
        };

        ScheduleSync(flags);
    }

    private void ScheduleSync(SyncFlags flags)
    {
        if (flags == SyncFlags.None)
        {
            return;
        }

        Interlocked.Or(ref _pendingSyncFlags, (int)flags);
        if (Interlocked.Exchange(ref _syncQueued, 1) == 0)
        {
            UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, DrainPendingSync, "HistoryControl.DrainPendingSync");
        }
    }

    private void DrainPendingSync()
    {
        Interlocked.Exchange(ref _syncQueued, 0);
        var raw = Interlocked.Exchange(ref _pendingSyncFlags, 0);
        if (raw == 0)
        {
            return;
        }

        ApplySync((SyncFlags)raw);
    }

    private void ApplySync(SyncFlags flags)
    {
        if (!IsLoaded)
        {
            return;
        }

        if ((flags & SyncFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsBusy;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;
        }

        if ((flags & SyncFlags.Events) != 0)
        {
            UiDispatcherHelper.SyncCollection(EventItems, _vm.Snapshot(_vm.Events));
        }

        if ((flags & SyncFlags.Pulls) != 0)
        {
            UiDispatcherHelper.SyncCollection(PullItems, _vm.Snapshot(_vm.PastPulls));
        }

        if ((flags & SyncFlags.LoginAuditStatus) != 0)
        {
            IsLoadingLoginAudit = _vm.IsLoadingLoginAudit;
            LoginAuditErrorText = _vm.LoginAuditError ?? string.Empty;
            OnPropertyChanged(nameof(IsLoginAuditEmpty));
        }

        if ((flags & SyncFlags.LoginAuditItems) != 0)
        {
            UiDispatcherHelper.SyncCollection(LoginAuditItems, _vm.Snapshot(_vm.LoginAudit));
            OnPropertyChanged(nameof(IsLoginAuditEmpty));
        }

        if ((flags & SyncFlags.EmailsStatus) != 0)
        {
            IsLoadingEmails = _vm.EmailsLoading;
            EmailsErrorText = _vm.EmailsError ?? string.Empty;
            EmailLogDescriptionText = _vm.EmailsLoaded && !_vm.EmailEnabled
                ? "SMTP email delivery is currently disabled on this server."
                : "Recent outbound emails for this gate (administrators only).";
            EmailLogEmptyText = _vm.EmailsLoaded && !_vm.EmailEnabled
                ? "Email delivery is not configured on this server."
                : "No outbound emails recorded for this gate.";
            OnPropertyChanged(nameof(IsEmailsEmpty));
        }

        if ((flags & SyncFlags.EmailItems) != 0)
        {
            UiDispatcherHelper.SyncCollection(EmailItems, _vm.Snapshot(_vm.Emails));
            OnPropertyChanged(nameof(IsEmailsEmpty));
        }
    }

    private async void OnLoginAuditExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadLoginAuditAsync();
            ApplySync(SyncFlags.LoginAuditStatus | SyncFlags.LoginAuditItems);
        }, msg => LoginAuditErrorText = msg, "HistoryControl.OnLoginAuditExpanding");
    }

    private async void OnRefreshLoginAuditClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadLoginAuditAsync(force: true);
            ApplySync(SyncFlags.LoginAuditStatus | SyncFlags.LoginAuditItems);
        }, msg => LoginAuditErrorText = msg, "HistoryControl.OnRefreshLoginAuditClick");
    }

    private async void OnEmailLogExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadEmailsAsync();
            ApplySync(SyncFlags.EmailsStatus | SyncFlags.EmailItems);
        }, msg => EmailsErrorText = msg, "HistoryControl.OnEmailLogExpanding");
    }

    private async void OnRefreshEmailLogClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadEmailsAsync(force: true);
            ApplySync(SyncFlags.EmailsStatus | SyncFlags.EmailItems);
        }, msg => EmailsErrorText = msg, "HistoryControl.OnRefreshEmailLogClick");
    }

    private void OnTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            _activeTab = tag;
            OnPropertyChanged(nameof(IsEventsTab));
            OnPropertyChanged(nameof(IsPullsTab));
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadAsync();
            if (LoginAuditExpander.IsExpanded)
            {
                await _vm.LoadLoginAuditAsync(force: true);
            }

            if (EmailDeliveryLogExpander.IsExpanded)
            {
                await _vm.LoadEmailsAsync(force: true);
            }

            ApplySync(SyncFlags.All);
        }, msg => ErrorText = msg, "HistoryControl.OnRefreshClick");
    }

    private async void OnRevertEventClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: HistoryEventDto ev })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Revert Change",
                        Content = new TextBlock
                        {
                            Text = $"Revert \"{ev.Summary}\" in the working copy? You will still need to send changes to the gate to apply the revert.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Revert",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "RevertHistoryConfirmDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.RevertEventAsync(ev.Id);
            ApplySync(SyncFlags.Status | SyncFlags.Events);
        }, msg => ErrorText = msg, "HistoryControl.OnRevertEventClick");
    }

    private async void OnDiffPullClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PullArchiveEntryDto pull })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var diff = await _vm.DiffPullAsync(pull.Id);
            ApplySync(SyncFlags.Status);
            if (diff is null)
            {
                return;
            }

            var listStack = new StackPanel { Spacing = 8, MinWidth = 460 };
            if (diff.Changes.Count == 0)
            {
                listStack.Children.Add(new TextBlock
                {
                    Text = "No differences between this archived pull and the current working copy.",
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            else
            {
                foreach (var change in diff.Changes)
                {
                    var itemStack = new StackPanel { Spacing = 4 };
                    var titleBlock = new TextBlock
                    {
                        Text = XamlHelpers.FormatSendChangeSummary(change.Label, change.Change),
                        TextWrapping = TextWrapping.Wrap,
                    };
                    if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongStyleObj)
                        && strongStyleObj is Style strongStyle)
                    {
                        titleBlock.Style = strongStyle;
                    }

                    itemStack.Children.Add(titleBlock);

                    foreach (var field in change.Fields)
                    {
                        var fieldBlock = new TextBlock
                        {
                            Text = XamlHelpers.FormatFieldDiff(field.Field, field.From, field.To),
                            TextWrapping = TextWrapping.Wrap,
                        };
                        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
                            && captionStyleObj is Style captionStyle)
                        {
                            fieldBlock.Style = captionStyle;
                        }

                        itemStack.Children.Add(fieldBlock);
                    }

                    var border = new Border { Padding = new Thickness(10, 8, 10, 8), Child = itemStack };
                    if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
                        && cardStyleObj is Style cardStyle)
                    {
                        border.Style = cardStyle;
                    }

                    listStack.Children.Add(border);
                }
            }

            await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = $"Pull Diff · {XamlHelpers.FormatLocalDateTime(pull.PulledAt)}",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 460,
                            Content = listStack,
                        },
                        CloseButtonText = "Close",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "PullDiffDialog");
                    return dialog;
                });
        }, msg => ErrorText = msg, "HistoryControl.OnDiffPullClick");
    }

    private async void OnRestorePullClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PullArchiveEntryDto pull })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var localTime = XamlHelpers.FormatLocalDateTime(pull.PulledAt);
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Restore Archived Pull",
                        Content = new TextBlock
                        {
                            Text = $"Restore the archived pull from {localTime} ({pull.ResidentsCount} residents) into the working copy? You can preview and send it to the gate afterward.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Restore",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "RestorePullConfirmDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.RestorePullAsync(pull.Id);
            ApplySync(SyncFlags.Status | SyncFlags.Events | SyncFlags.Pulls);
        }, msg => ErrorText = msg, "HistoryControl.OnRestorePullClick");
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.BannerMessage = null;
        BannerText = string.Empty;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
