using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Helpers;
using Doorking.Core.Models;

namespace Doorking.Core.Network;

/// <summary>
/// AOT-safe HTTP client for the DoorKing Fastify REST API.
/// </summary>
public sealed class DoorkingApiClient
{
    public const string ServerChangedMessage = "The server changed before this was finished. Please sign in again.";

    private readonly HttpClient _httpClient;
    private readonly ISessionStore _sessionStore;

    public DoorkingApiClient(HttpClient httpClient, ISessionStore sessionStore)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
    }

    internal (string? ServerUrl, string? Token) CurrentSessionIdentity
    {
        get
        {
            var current = _sessionStore.Current;
            return (current.ServerUrl, current.Token);
        }
    }

    public Uri ResolveUrl(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        if (Uri.TryCreate(relativePath, UriKind.Absolute, out var absolute)
            && (absolute.Scheme == Uri.UriSchemeHttps || absolute.Scheme == Uri.UriSchemeHttp))
        {
            return absolute;
        }

        return ResolveUrl(_sessionStore.Current.ServerUrl, relativePath);
    }

    private static Uri ResolveUrl(string serverUrl, string relativePath)
    {
        var normalizedBase = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (string.IsNullOrEmpty(normalizedBase) || !Uri.TryCreate(normalizedBase + "/", UriKind.Absolute, out var baseUri))
        {
            throw new InvalidOperationException("Server URL is not configured.");
        }

        var trimmedPath = relativePath.TrimStart('/');
        return new Uri(baseUri, trimmedPath);
    }

    // Requests with sign-in secrets name their server, because a link can change the current one at any await.
    private static string OnServer(string serverUrl, string path) => ResolveUrl(serverUrl, path).AbsoluteUri;

    /// <summary>For the later steps of something that started on <paramref name="serverUrl"/>.</summary>
    private string OnCurrentServer(string serverUrl, string path)
    {
        RequireCurrentServer(serverUrl);
        return OnServer(serverUrl, path);
    }

    private void RequireCurrentServer(string serverUrl)
    {
        if (!ServerUrlHelper.OriginsMatch(_sessionStore.Current.ServerUrl, serverUrl))
        {
            throw new InvalidOperationException(ServerChangedMessage);
        }
    }

    // --- Session & Auth ---

    public Task<VersionInfoDto> GetVersionAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/version", DoorkingJsonContext.Default.VersionInfoDto, ct);

    public Task<SessionResponse> GetSessionAsync(CancellationToken ct = default) =>
        GetSessionAsync(gateSlug: null, ct);

    public Task<SessionResponse> GetSessionAsync(string? gateSlug, CancellationToken ct = default) =>
        GetSessionAsync(_sessionStore.Current.ServerUrl, gateSlug, ct);

    public Task<SessionResponse> GetSessionAsync(string serverUrl, string? gateSlug, CancellationToken ct = default)
    {
        var trimmed = gateSlug?.Trim();
        var path = string.IsNullOrEmpty(trimmed)
            ? "api/session"
            : $"api/session?gate={Uri.EscapeDataString(trimmed)}";
        return SendJsonAsync(HttpMethod.Get, OnServer(serverUrl, path), DoorkingJsonContext.Default.SessionResponse, ct);
    }

    /// <summary>
    /// Ends every kind of sign-in: saves the token for the server that issued it and loads the session.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app has moved to another server. The token is dropped.</exception>
    public async Task<SessionResponse> CompleteSignInAsync(string serverUrl, string token, CancellationToken ct = default)
    {
        // Stays on the caller's context, so that no link can come between the last check and the caller.
        await _sessionStore.UpdateAsync(current => current.WithSignIn(serverUrl, token), ct);
        RequireSignIn();
        var session = await GetSessionAsync(serverUrl, gateSlug: null, ct);
        RequireSignIn();
        return session;

        void RequireSignIn()
        {
            if (!_sessionStore.Current.IsSignIn(serverUrl, token))
            {
                throw new InvalidOperationException(ServerChangedMessage);
            }
        }
    }

    public Task<AuthLookupResponse> LookupAuthAsync(string serverUrl, string identifier, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/auth/lookup"),
            new AuthLookupRequest(identifier),
            DoorkingJsonContext.Default.AuthLookupRequest,
            DoorkingJsonContext.Default.AuthLookupResponse,
            ct);

    public Task<LoginResponse> SignInAsync(string serverUrl, string user, string password, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/session"),
            new LoginRequest(user, password),
            DoorkingJsonContext.Default.LoginRequest,
            DoorkingJsonContext.Default.LoginResponse,
            ct);

    public Task<OkResponse> SignOutAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete, "api/session", DoorkingJsonContext.Default.OkResponse, ct);

    public Task<LoginResponse> FirstSetupAsync(string serverUrl, FirstSetupRequest body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/setup"),
            body,
            DoorkingJsonContext.Default.FirstSetupRequest,
            DoorkingJsonContext.Default.LoginResponse,
            ct);
    }

    public Task<OkResponse> RequestPasswordResetAsync(string serverUrl, string identifier, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/password-reset/request"),
            new PasswordResetRequestBody(identifier),
            DoorkingJsonContext.Default.PasswordResetRequestBody,
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public async Task<SsoStartResponse> StartSsoAsync(
        string serverUrl,
        string provider,
        bool native = true,
        CancellationToken ct = default)
    {
        var start = await SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/sso/start"),
            new SsoStartRequest(provider, native),
            DoorkingJsonContext.Default.SsoStartRequest,
            DoorkingJsonContext.Default.SsoStartResponse,
            ct);
        RequireCurrentServer(serverUrl);
        return start;
    }

    public Task<LoginResponse> ExchangeNativeSsoAsync(
        BrowserSignIn signIn,
        string code,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        return SendJsonAsync(
            HttpMethod.Post,
            OnCurrentServer(signIn.ServerUrl, "api/sso/native-exchange"),
            new NativeSsoExchangeRequest(code, signIn.Verifier),
            DoorkingJsonContext.Default.NativeSsoExchangeRequest,
            DoorkingJsonContext.Default.LoginResponse,
            ct);
    }

    public async Task<SocialStartResponse> StartSocialAsync(
        string serverUrl,
        string provider,
        string? invite = null,
        bool native = true,
        string? gateSlug = null,
        CancellationToken ct = default)
    {
        var start = await SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/social/start"),
            new SocialStartRequest(
                provider,
                invite: string.IsNullOrWhiteSpace(invite) ? null : invite.Trim(),
                native: native,
                gateSlug: string.IsNullOrWhiteSpace(gateSlug) ? null : gateSlug.Trim()),
            DoorkingJsonContext.Default.SocialStartRequest,
            DoorkingJsonContext.Default.SocialStartResponse,
            ct);
        RequireCurrentServer(serverUrl);
        return start;
    }

    public Task<SocialNativeExchangeResponse> ExchangeSocialNativeAsync(
        BrowserSignIn signIn,
        string code,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        return SendJsonAsync(
            HttpMethod.Post,
            OnCurrentServer(signIn.ServerUrl, "api/social/native-exchange"),
            new SocialNativeExchangeRequest(code, signIn.Verifier),
            DoorkingJsonContext.Default.SocialNativeExchangeRequest,
            DoorkingJsonContext.Default.SocialNativeExchangeResponse,
            ct);
    }

    public async Task<InviteCheckResponse> CheckInviteAsync(
        string serverUrl,
        string token,
        CancellationToken ct = default)
    {
        if (!ServerUrlHelper.TryParseServerUri(serverUrl, out var baseUri) || baseUri is null)
        {
            throw new ArgumentException("Invalid server URL.", nameof(serverUrl));
        }

        var url = new Uri(new Uri(baseUri.ToString().TrimEnd('/') + "/"), "api/invite/check");
        using var request = CreateJsonRequest(
            HttpMethod.Post,
            url,
            new InviteCheckRequest(token),
            DoorkingJsonContext.Default.InviteCheckRequest);
        return await SendAndDeserializeAsync(request, DoorkingJsonContext.Default.InviteCheckResponse, ct)
            .ConfigureAwait(false);
    }

    public Task<LoginResponse> AcceptInviteAsync(
        string serverUrl,
        string token,
        string password,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/invite"),
            new AcceptInviteRequest(token, password),
            DoorkingJsonContext.Default.AcceptInviteRequest,
            DoorkingJsonContext.Default.LoginResponse,
            ct);

    public Task<OkResponse> ChangePasswordAsync(
        string? currentPassword,
        string newPassword,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Put,
            "api/me/password",
            new ChangePasswordRequest(currentPassword, newPassword),
            DoorkingJsonContext.Default.ChangePasswordRequest,
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<StepUpResponse> ConfirmStepUpWithPasswordAsync(
        string serverUrl,
        string password,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnCurrentServer(serverUrl, "api/me/step-up"),
            new StepUpPasswordRequest(password),
            DoorkingJsonContext.Default.StepUpPasswordRequest,
            DoorkingJsonContext.Default.StepUpResponse,
            ct);

    public Task<JsonElement> GetPasskeyLoginOptionsAsync(string serverUrl, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            OnServer(serverUrl, "api/passkey/options"),
            DoorkingJsonContext.Default.JsonElement,
            ct);

    public Task<LoginResponse> VerifyPasskeyLoginAsync(
        string serverUrl,
        JsonElement response,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnCurrentServer(serverUrl, "api/passkey/session"),
            new PasskeyAssertionRequest(response),
            DoorkingJsonContext.Default.PasskeyAssertionRequest,
            DoorkingJsonContext.Default.LoginResponse,
            ct);

    public Task<JsonElement> GetPasskeyRegisterOptionsAsync(
        string serverUrl,
        string? password = null,
        string? approval = null,
        CancellationToken ct = default)
    {
        var body = new PasskeyRegisterOptionsRequest(
            password: string.IsNullOrEmpty(password) ? null : password,
            approval: string.IsNullOrWhiteSpace(approval) ? null : approval.Trim());
        return SendJsonAsync(
            HttpMethod.Post,
            OnCurrentServer(serverUrl, "api/me/passkeys/options"),
            body,
            DoorkingJsonContext.Default.PasskeyRegisterOptionsRequest,
            DoorkingJsonContext.Default.JsonElement,
            ct);
    }

    public Task<PasskeysReply> RegisterPasskeyAsync(
        string serverUrl,
        string name,
        JsonElement response,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            OnCurrentServer(serverUrl, "api/me/passkeys"),
            new PasskeyRegisterRequest(name, response),
            DoorkingJsonContext.Default.PasskeyRegisterRequest,
            DoorkingJsonContext.Default.PasskeysReply,
            ct);

    public Task<JsonElement> GetStepUpPasskeyOptionsAsync(string serverUrl, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            OnCurrentServer(serverUrl, "api/me/step-up/options"),
            DoorkingJsonContext.Default.JsonElement,
            ct);

    public Task<OkResponse> VerifyStepUpPasskeyAsync(
        string serverUrl,
        JsonElement response,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Post,
            OnCurrentServer(serverUrl, "api/me/step-up"),
            new PasskeyAssertionRequest(response),
            DoorkingJsonContext.Default.PasskeyAssertionRequest,
            ct);

    // --- Gates & Account ---

    public Task<GatesReply> ListGatesAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/gates", DoorkingJsonContext.Default.GatesReply, ct);

    public Task<OkResponse> AddGateAsync(AddGateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAndExpectOkAsync(
            HttpMethod.Post,
            "api/gates",
            request,
            DoorkingJsonContext.Default.AddGateRequest,
            ct);
    }

    public Task<GateAddStatusReply> GetGateAddJobAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/gate-add", DoorkingJsonContext.Default.GateAddStatusReply, ct);

    public Task<OpenGateReply> OpenGateAsync(string phoneNumber, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Put,
            "api/session/gate",
            new OpenGateRequest(phoneNumber),
            DoorkingJsonContext.Default.OpenGateRequest,
            DoorkingJsonContext.Default.OpenGateReply,
            ct);

    public Task<OkResponse> CloseGateAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete, "api/session/gate", DoorkingJsonContext.Default.OkResponse, ct);

    public Task<OkResponse> LeaveGateAsync(string gatePhone, CancellationToken ct = default) =>
        SendAndExpectOkAsync(HttpMethod.Delete, $"api/gates/{EscapeSegment(gatePhone)}", ct);

    public Task<MeProfileDto> GetMeAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me", DoorkingJsonContext.Default.MeProfileDto, ct);

    public Task<DeleteAccountResponse> DeleteMeAsync(CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            "api/me",
            new DeleteAccountRequest(),
            DoorkingJsonContext.Default.DeleteAccountRequest,
            DoorkingJsonContext.Default.DeleteAccountResponse,
            ct);

    public Task<ShareInvitesResponse> ListMyShareInvitesAsync(CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            "api/me/share-invites",
            DoorkingJsonContext.Default.ShareInvitesResponse,
            ct);

    public Task<ShareInviteReply> AcceptShareInviteAsync(string inviteId, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            $"api/me/share-invites/{EscapeSegment(inviteId)}/accept",
            DoorkingJsonContext.Default.ShareInviteReply,
            ct);

    public Task<ShareInviteReply> DeclineShareInviteAsync(string inviteId, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            $"api/me/share-invites/{EscapeSegment(inviteId)}/decline",
            DoorkingJsonContext.Default.ShareInviteReply,
            ct);

    public Task<MeProfileDto> UpdateMeAsync(UpdateMeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Put,
            "api/me",
            request,
            DoorkingJsonContext.Default.UpdateMeRequest,
            DoorkingJsonContext.Default.MeProfileDto,
            ct);
    }

    public Task<MeProfileDto> UpdateMeHiddenRelaysAsync(
        Dictionary<string, List<int>> hiddenRelays,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hiddenRelays);
        return UpdateMeAsync(new UpdateMeRequest { HiddenRelays = hiddenRelays }, ct);
    }

    public Task<OkResponse> ResendEmailVerificationAsync(CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(HttpMethod.Post, "api/me/email/resend", ct);

    public Task<SsoIdentitiesReply> GetSsoIdentitiesAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/sso", DoorkingJsonContext.Default.SsoIdentitiesReply, ct);

    public Task<SsoIdentitiesReply> UnlinkSsoIdentityAsync(
        string provider,
        string subject,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/sso/{EscapeSegment(provider)}/{EscapeSegment(subject)}",
            DoorkingJsonContext.Default.SsoIdentitiesReply,
            ct);

    public Task<SocialAccountsResponse> GetSocialAccountsAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/social", DoorkingJsonContext.Default.SocialAccountsResponse, ct);

    public Task<SocialStartResponse> StartSocialLinkAsync(
        string provider,
        string? password = null,
        bool native = true,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "api/me/social/start",
            new SocialLinkStartRequest(provider, string.IsNullOrWhiteSpace(password) ? null : password, native),
            DoorkingJsonContext.Default.SocialLinkStartRequest,
            DoorkingJsonContext.Default.SocialStartResponse,
            ct);

    public Task<SocialUnlinkResponse> UnlinkSocialIdentityAsync(
        string provider,
        string subject,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/social/{EscapeSegment(provider)}/{EscapeSegment(subject)}",
            DoorkingJsonContext.Default.SocialUnlinkResponse,
            ct);

    public Task<PushSubscriptionsReply> GetPushSubscriptionsAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/push", DoorkingJsonContext.Default.PushSubscriptionsReply, ct);

    public Task<PushSubscriptionsReply> DeletePushSubscriptionAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/push/{EscapeSegment(id)}",
            DoorkingJsonContext.Default.PushSubscriptionsReply,
            ct);

    public Task<OkResponse> TestPushAsync(CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(HttpMethod.Post, "api/me/push/test", ct);

    public Task<FcmTokensReply> GetFcmTokensAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/fcm", DoorkingJsonContext.Default.FcmTokensReply, ct);

    public Task<FcmTokensReply> DeleteFcmTokenAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/fcm/{EscapeSegment(id)}",
            DoorkingJsonContext.Default.FcmTokensReply,
            ct);

    public Task<OkResponse> TestFcmAsync(CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(HttpMethod.Post, "api/me/fcm/test", ct);

    public Task<PasskeysReply> ListPasskeysAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/passkeys", DoorkingJsonContext.Default.PasskeysReply, ct);

    public async Task<PasskeyApprovalCodeReply> CreatePasskeyApprovalCodeAsync(CancellationToken ct = default)
    {
        var reply = await SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            "api/me/passkeys/approval",
            DoorkingJsonContext.Default.PasskeyApprovalCodeReply,
            ct).ConfigureAwait(false);

        if (reply.ExpiresIn <= 0
            && !string.IsNullOrWhiteSpace(reply.ExpiresAt)
            && DateTimeOffset.TryParse(reply.ExpiresAt, out var expiresAt))
        {
            reply = reply with
            {
                ExpiresIn = Math.Max(0, (int)Math.Round((expiresAt - DateTimeOffset.UtcNow).TotalSeconds)),
            };
        }

        return reply;
    }

    public Task<OkResponse> DeletePasskeyAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/passkeys/{EscapeSegment(id)}",
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<BiometricKeysReply> ListBiometricKeysAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/biometric-keys", DoorkingJsonContext.Default.BiometricKeysReply, ct);

    public Task<OkResponse> DeleteBiometricKeyAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/biometric-keys/{EscapeSegment(id)}",
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<AiClientsReply> ListAiClientsAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "api/me/ai-clients", DoorkingJsonContext.Default.AiClientsReply, ct);

    public Task<AiClientsReply> RevokeAiClientAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/me/ai-clients/{EscapeSegment(id)}",
            DoorkingJsonContext.Default.AiClientsReply,
            ct);

    // --- Staff Gate Operations ---

    public Task<ResidentsReply> GetResidentsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/residents",
            DoorkingJsonContext.Default.ResidentsReply,
            ct);

    public Task<OkResponse> AddResidentAsync(
        string phone,
        ResidentEditRequest request,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/residents",
            request,
            DoorkingJsonContext.Default.ResidentEditRequest,
            ct);

    public Task<OkResponse> UpdateResidentAsync(
        string phone,
        string directoryCode,
        ResidentEditRequest request,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/residents/{EscapeSegment(directoryCode)}",
            request,
            DoorkingJsonContext.Default.ResidentEditRequest,
            ct);

    public Task<OkResponse> DeleteResidentAsync(
        string phone,
        string directoryCode,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/residents/{EscapeSegment(directoryCode)}",
            ct);

    public async Task SaveResidentNoteAsync(
        string phone,
        string code,
        string note,
        CancellationToken ct = default)
    {
        await SendAndExpectOkAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/residents/{EscapeSegment(code)}/note",
            new ResidentNoteRequest(note ?? string.Empty),
            DoorkingJsonContext.Default.ResidentNoteRequest,
            ct).ConfigureAwait(false);
    }

    public async Task<SuggestCodeReply> SuggestEntryCodeAsync(
        string phone,
        int? count = null,
        CancellationToken ct = default)
    {
        var path = $"api/gates/{EscapeSegment(phone)}/residents/suggest-code";
        if (count.HasValue)
        {
            path = $"{path}?count={count.Value.ToString(CultureInfo.InvariantCulture)}";
        }

        return await SendJsonAsync(
            HttpMethod.Get,
            path,
            DoorkingJsonContext.Default.SuggestCodeReply,
            ct).ConfigureAwait(false);
    }

    public async Task<byte[]> DownloadResidentInstructionsPdfAsync(
        string phone,
        InstructionsPdfRequest request,
        CancellationToken ct = default)
    {
        using var httpRequest = CreateJsonRequest(
            HttpMethod.Post,
            ResolveUrl($"api/gates/{EscapeSegment(phone)}/residents/instructions.pdf"),
            request,
            DoorkingJsonContext.Default.InstructionsPdfRequest);
        httpRequest.Headers.Accept.Clear();
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/pdf"));
        return await SendAndReadBytesAsync(httpRequest, ct).ConfigureAwait(false);
    }

    public Task<DataReply> GetTransactionsAsync(
        string phone,
        long? before = null,
        CancellationToken ct = default)
    {
        var path = before.HasValue
            ? $"api/gates/{EscapeSegment(phone)}/data?before={before.Value}"
            : $"api/gates/{EscapeSegment(phone)}/data";
        return SendJsonAsync(HttpMethod.Get, path, DoorkingJsonContext.Default.DataReply, ct);
    }

    public Task<JobDto> GetJobAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/job",
            DoorkingJsonContext.Default.JobDto,
            ct);

    public Task<OkResponse> StartPullAsync(string phone, string what, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/pull",
            new PullRequest(what),
            DoorkingJsonContext.Default.PullRequest,
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<DkCloudDiscoverReply> DiscoverDkCloudForNewGateAsync(
        AddGateDkCloudDiscoverRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            "api/gates/dk-cloud/discover",
            request,
            DoorkingJsonContext.Default.AddGateDkCloudDiscoverRequest,
            DoorkingJsonContext.Default.DkCloudDiscoverReply,
            ct);
    }

    public Task<DkCloudDiscoverReply> DiscoverDkCloudForGateAsync(
        string phone,
        EditGateDkCloudDiscoverRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/dk-cloud/discover",
            request,
            DoorkingJsonContext.Default.EditGateDkCloudDiscoverRequest,
            DoorkingJsonContext.Default.DkCloudDiscoverReply,
            ct);
    }

    public Task<SendPreviewDto> PreviewSendAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/send",
            DoorkingJsonContext.Default.SendPreviewDto,
            ct);

    public Task<OkResponse> StartSendAsync(
        string phone,
        bool forceOverwrite = false,
        string? expectedDiffHash = null,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/send",
            new SendGateRequest(
                true,
                forceOverwrite ? true : null,
                string.IsNullOrWhiteSpace(expectedDiffHash) ? null : expectedDiffHash),
            DoorkingJsonContext.Default.SendGateRequest,
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<OkResponse> ResetWorkingCopyAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/working-copy",
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<RelaysReply> GetRelaysAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/relays",
            DoorkingJsonContext.Default.RelaysReply,
            ct);

    public Task<RelaysReply> SetRelayAsync(
        string phone,
        SetRelayRequest request,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/relays",
            request,
            DoorkingJsonContext.Default.SetRelayRequest,
            DoorkingJsonContext.Default.RelaysReply,
            ct);

    public Task<PulseRelayReply> PulseRelayAsync(string phone, int relay, int? pulseSeconds = null, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/relays/{relay.ToString(CultureInfo.InvariantCulture)}/pulse",
            new PulseRelayRequest(pulseSeconds),
            DoorkingJsonContext.Default.PulseRelayRequest,
            DoorkingJsonContext.Default.PulseRelayReply,
            ct);

    public Task<RelaysReply> CancelRelayTimerAsync(string phone, int relay, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/relays/{relay}/timer",
            DoorkingJsonContext.Default.RelaysReply,
            ct);

    public async Task<IReadOnlyList<RelayHoldDto>> RemoveRelayHoldRecordAsync(
        string phone,
        int relay,
        CancellationToken ct = default)
    {
        var reply = await SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/relays/{relay.ToString(CultureInfo.InvariantCulture)}/hold-record",
            DoorkingJsonContext.Default.RemoveRelayHoldReply,
            ct).ConfigureAwait(false);
        return reply.RelayHolds;
    }

    public Task<GateCapabilitiesReply> GetGateCapabilitiesAsync(
        string systemFamily,
        string? connType = null,
        bool fallbackConnType = false,
        string? boardModel = null,
        string? boardRevision = null,
        string? memPlus = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(systemFamily);
        var query = new List<string>(6)
        {
            $"systemFamily={Uri.EscapeDataString(systemFamily.Trim())}",
        };
        if (!string.IsNullOrWhiteSpace(connType))
        {
            query.Add($"connType={Uri.EscapeDataString(connType.Trim())}");
        }

        if (fallbackConnType)
        {
            query.Add("fallbackConnType=true");
        }

        if (!string.IsNullOrWhiteSpace(boardModel))
        {
            query.Add($"boardModel={Uri.EscapeDataString(boardModel.Trim())}");
            if (!string.IsNullOrWhiteSpace(boardRevision))
            {
                query.Add($"boardRevision={Uri.EscapeDataString(boardRevision.Trim())}");
            }
        }

        if (!string.IsNullOrWhiteSpace(memPlus))
        {
            query.Add($"memPlus={Uri.EscapeDataString(memPlus.Trim())}");
        }

        return SendJsonAsync(
            HttpMethod.Get,
            $"api/gate-capabilities?{string.Join('&', query)}",
            DoorkingJsonContext.Default.GateCapabilitiesReply,
            ct);
    }

    public Task<OkResponse> DecideConflictAsync(
        string phone,
        ConflictDecisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/working-copy/conflicts",
            request,
            DoorkingJsonContext.Default.ConflictDecisionRequest,
            ct);
    }

    public Task<ResidentImportReply> ImportResidentsAsync(
        string phone,
        ResidentImportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/residents/import",
            request,
            DoorkingJsonContext.Default.ResidentImportRequest,
            DoorkingJsonContext.Default.ResidentImportReply,
            ct);
    }

    public async Task<BulkResidentsReply> BulkResidentsAsync(
        string gatePhone,
        BulkResidentsRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var reply = await SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(gatePhone)}/residents/bulk",
            body,
            DoorkingJsonContext.Default.BulkResidentsRequest,
            DoorkingJsonContext.Default.BulkResidentsReply,
            ct).ConfigureAwait(false);

        if (reply.Updated == 0 && reply.Deleted == 0 && reply.Count > 0)
        {
            var action = string.IsNullOrWhiteSpace(reply.Action) ? body.Action : reply.Action;
            var isDelete = string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase)
                || string.Equals(action, "removeCode", StringComparison.OrdinalIgnoreCase);
            reply = isDelete
                ? reply with { Deleted = reply.Count }
                : reply with { Updated = reply.Count };
        }

        return reply;
    }

    public Task<OkResponse> ChangeDirDigitsAsync(
        string gatePhone,
        int digits,
        bool confirm,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(gatePhone)}/dir-digits",
            new ChangeDirDigitsRequest(digits, confirm),
            DoorkingJsonContext.Default.ChangeDirDigitsRequest,
            ct);

    public async Task<byte[]> DownloadWorkingCopyFileAsync(
        string gatePhone,
        string fileName,
        CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            ResolveUrl($"api/gates/{EscapeSegment(gatePhone)}/files/{EscapeSegment(fileName)}"));
        return await SendAndReadBytesAsync(request, ct).ConfigureAwait(false);
    }

    public Task<GatePrefsDto> GetPrefsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/prefs",
            DoorkingJsonContext.Default.GatePrefsDto,
            ct);

    public Task<GatePrefsDto> UpdatePrefsAsync(
        string phone,
        GatePrefsUpdate update,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/prefs",
            update,
            DoorkingJsonContext.Default.GatePrefsUpdate,
            DoorkingJsonContext.Default.GatePrefsDto,
            ct);
    }

    public Task<CameraSettingsReply> GetCamerasAsync(string gatePhone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(gatePhone)}/cameras",
            DoorkingJsonContext.Default.CameraSettingsReply,
            ct);

    public async Task<CameraSettingsReply> SaveCamerasAsync(
        string gatePhone,
        SaveCameraSettingsRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var request = CreateJsonRequest(
            HttpMethod.Put,
            ResolveUrl($"api/gates/{EscapeSegment(gatePhone)}/cameras"),
            body,
            DoorkingJsonContext.Default.SaveCameraSettingsRequest);
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            return new CameraSettingsReply();
        }

        return ParseCameraSettingsReply(bytes);
    }

    private static CameraSettingsReply ParseCameraSettingsReply(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8);
        if (!reader.Read() || reader.TokenType == JsonTokenType.Null)
        {
            return new CameraSettingsReply();
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                var isSettingsProp = reader.ValueTextEquals("settings"u8);
                if (!reader.Read())
                {
                    break;
                }

                if (isSettingsProp)
                {
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        return new CameraSettingsReply();
                    }

                    var wrapped = JsonSerializer.Deserialize(ref reader, DoorkingJsonContext.Default.CameraSettingsDto);
                    return new CameraSettingsReply { Settings = wrapped };
                }

                reader.Skip();
            }
        }

        var settings = JsonSerializer.Deserialize(utf8, DoorkingJsonContext.Default.CameraSettingsDto);
        return new CameraSettingsReply { Settings = settings };
    }

    public async Task<CameraTestReply> TestCamerasAsync(
        string gatePhone,
        SaveCameraSettingsRequest? body = null,
        CancellationToken ct = default)
    {
        CameraTestReply reply;
        if (body is not null)
        {
            reply = await SendJsonAsync(
                HttpMethod.Post,
                $"api/gates/{EscapeSegment(gatePhone)}/cameras/test",
                body,
                DoorkingJsonContext.Default.SaveCameraSettingsRequest,
                DoorkingJsonContext.Default.CameraTestReply,
                ct).ConfigureAwait(false);
        }
        else
        {
            reply = await SendEmptyJsonObjectAsync(
                HttpMethod.Post,
                $"api/gates/{EscapeSegment(gatePhone)}/cameras/test",
                DoorkingJsonContext.Default.CameraTestReply,
                ct).ConfigureAwait(false);
        }

        if (reply.Results is null && reply.Channels is { Count: > 0 } channels)
        {
            var allOk = channels.All(c => string.IsNullOrWhiteSpace(c.Error));
            var errorSummary = !allOk && string.IsNullOrWhiteSpace(reply.Error)
                ? string.Join("; ", channels
                    .Where(c => !string.IsNullOrWhiteSpace(c.Error))
                    .Select(c => $"Channel {c.Channel}: {c.Error}"))
                : reply.Error;
            reply = reply with
            {
                Ok = allOk,
                Results = channels,
                Error = errorSummary,
            };
        }

        return reply;
    }

    public Task<OkResponse> DeleteCamerasAsync(string gatePhone, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(gatePhone)}/cameras",
            ct);

    public async Task<HttpResponseMessage> OpenLiveCameraStreamAsync(
        string gatePhone,
        int channel,
        string quality = "sd",
        CancellationToken ct = default)
    {
        var normalizedQuality = string.Equals(quality, "hd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(quality, "high", StringComparison.OrdinalIgnoreCase)
            ? "high"
            : "low";
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            ResolveUrl($"api/gates/{EscapeSegment(gatePhone)}/cameras/live/{channel}?quality={Uri.EscapeDataString(normalizedQuality)}"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("multipart/x-mixed-replace"));
        request.Options.Set(DoorkingAuthHandler.StreamResponseOption, true);

        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            try
            {
                await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
            }
            finally
            {
                response.Dispose();
            }
        }

        return response;
    }

    public Task<SnapshotsReply> GetSnapshotsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/snapshots",
            DoorkingJsonContext.Default.SnapshotsReply,
            ct);

    public Task<OkResponse> DeleteAllSnapshotsAsync(string gatePhone, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(gatePhone)}/snapshots",
            ct);

    public Task<AccessAuditReply> GetAuditAsync(string phone, int days = 90, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/audit?days={days}",
            DoorkingJsonContext.Default.AccessAuditReply,
            ct);

    public Task<SuspiciousReportsReply> GetSuspiciousReportsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/suspicious-reports",
            DoorkingJsonContext.Default.SuspiciousReportsReply,
            ct);

    public Task<OkResponse> ResolveSuspiciousReportAsync(
        string phone,
        long id,
        string reviewNote = "",
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/suspicious-reports/{id}/resolve",
            new ResolveReportRequest(reviewNote ?? string.Empty),
            DoorkingJsonContext.Default.ResolveReportRequest,
            ct);

    public Task<PortalRequestsReply> GetAdminResidentRequestsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/resident-requests",
            DoorkingJsonContext.Default.PortalRequestsReply,
            ct);

    public Task<OkResponse> ReviewResidentRequestAsync(
        string phone,
        long id,
        ReviewResidentRequestBody request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/resident-requests/{id}/review",
            request,
            DoorkingJsonContext.Default.ReviewResidentRequestBody,
            ct);
    }

    public Task<HistoryReply> GetHistoryAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/history",
            DoorkingJsonContext.Default.HistoryReply,
            ct);

    public Task<OkResponse> RevertHistoryAsync(string phone, string id, CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/history/{EscapeSegment(id)}/revert",
            ct);

    public Task<PullArchiveReply> GetPullArchiveAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/pull-archive",
            DoorkingJsonContext.Default.PullArchiveReply,
            ct);

    public Task<PullArchiveDiffReply> DiffPullArchiveAsync(
        string phone,
        long id,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/pull-archive/{id}/diff",
            DoorkingJsonContext.Default.PullArchiveDiffReply,
            ct);

    public Task<OkResponse> RestorePullArchiveAsync(string phone, long id, CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/pull-archive/{id}/restore",
            ct);

    public Task<SchedulesReply> GetSchedulesAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/schedules",
            DoorkingJsonContext.Default.SchedulesReply,
            ct);

    public Task<ScheduleDto> CreateScheduleAsync(
        string phone,
        ScheduleInputDto input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/schedules",
            input,
            DoorkingJsonContext.Default.ScheduleInputDto,
            DoorkingJsonContext.Default.ScheduleDto,
            ct);
    }

    public Task<ScheduleDto> UpdateScheduleAsync(
        string phone,
        string id,
        ScheduleInputDto input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/schedules/{EscapeSegment(id)}",
            input,
            DoorkingJsonContext.Default.ScheduleInputDto,
            DoorkingJsonContext.Default.ScheduleDto,
            ct);
    }

    public Task<OkResponse> DeleteScheduleAsync(string phone, string id, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/schedules/{EscapeSegment(id)}",
            ct);

    public Task<OkResponse> RunScheduleNowAsync(string phone, string id, CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/schedules/{EscapeSegment(id)}/run",
            ct);

    public Task<SettingsReply> GetSettingsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/settings",
            DoorkingJsonContext.Default.SettingsReply,
            ct);

    public Task<SettingsSaveReply> SaveSettingsAsync(
        string phone,
        Dictionary<string, string> changes,
        string? expectedRevision = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var payload = string.IsNullOrWhiteSpace(expectedRevision)
            ? changes
            : new Dictionary<string, string>(changes, StringComparer.Ordinal)
            {
                ["expectedRevision"] = expectedRevision,
            };
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/settings",
            payload,
            DoorkingJsonContext.Default.DictionaryStringString,
            DoorkingJsonContext.Default.SettingsSaveReply,
            ct);
    }

    public Task<GateLoginDto> GetGateLoginAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/login",
            DoorkingJsonContext.Default.GateLoginDto,
            ct);

    /// <summary>
    /// Saves the gate's DKS login, master code or connection type. A new master code or connection type replies
    /// 202 <c>{ checking: true }</c>: a residents pull checks it and saves it only when the pull succeeds.
    /// </summary>
    public async Task<GateLoginUpdateReply> UpdateGateLoginAsync(
        string phone,
        GateLoginUpdateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var httpRequest = CreateJsonRequest(
            HttpMethod.Put,
            ResolveUrl($"api/gates/{EscapeSegment(phone)}/login"),
            request,
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        using var response = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        GateLoginUpdateReply? reply = null;
        GateLoginDto? login = null;
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                reply = JsonSerializer.Deserialize(body, DoorkingJsonContext.Default.GateLoginUpdateReply);
            }
            catch (JsonException)
            {
                reply = null;
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && (doc.RootElement.TryGetProperty("connType", out _)
                        || doc.RootElement.TryGetProperty("dksUser", out _)
                        || doc.RootElement.TryGetProperty("dksPhone", out _)))
                {
                    login = JsonSerializer.Deserialize(body, DoorkingJsonContext.Default.GateLoginDto);
                }
            }
            catch (JsonException)
            {
                login = null;
            }
        }

        reply ??= new GateLoginUpdateReply();
        if (login is not null && !string.IsNullOrWhiteSpace(reply.Revision) && string.IsNullOrWhiteSpace(login.Revision))
        {
            login.Revision = reply.Revision;
        }

        if (login is not null)
        {
            reply = reply with { Login = login, Revision = reply.Revision ?? login.Revision };
        }

        return response.StatusCode == System.Net.HttpStatusCode.Accepted && !reply.Checking
            ? reply with { Checking = true }
            : reply;
    }

    public Task<GateUsersReply> GetGateUsersAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/users",
            DoorkingJsonContext.Default.GateUsersReply,
            ct);

    public Task<CreateGateUserReply> CreateGateUserAsync(
        string gatePhone,
        CreateGateUserRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(gatePhone)}/users",
            body,
            DoorkingJsonContext.Default.CreateGateUserRequest,
            DoorkingJsonContext.Default.CreateGateUserReply,
            ct);
    }

    public Task<ShareGateResult> ShareGateAsync(
        string phone,
        ShareGateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/share",
            request,
            DoorkingJsonContext.Default.ShareGateRequest,
            DoorkingJsonContext.Default.ShareGateResult,
            ct);
    }

    public Task<ShareInvitesResponse> ListGateShareInvitesAsync(
        string phone,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/share-invites",
            DoorkingJsonContext.Default.ShareInvitesResponse,
            ct);

    public Task<ShareInvitesResponse> RevokeGateShareInviteAsync(
        string phone,
        string inviteId,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/share-invites/{EscapeSegment(inviteId)}",
            DoorkingJsonContext.Default.ShareInvitesResponse,
            ct);

    public Task<UpdateGateUserReply> UpdateGateUserAsync(
        string gatePhone,
        string username,
        UpdateGateUserRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(gatePhone)}/users/{EscapeSegment(username)}",
            body,
            DoorkingJsonContext.Default.UpdateGateUserRequest,
            DoorkingJsonContext.Default.UpdateGateUserReply,
            ct);
    }

    public Task<ForcePasswordResetReply> ForceGateUserPasswordResetAsync(
        string gatePhone,
        string username,
        ForcePasswordResetRequest? body = null,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(gatePhone)}/users/{EscapeSegment(username)}/force-password-reset",
            body ?? new ForcePasswordResetRequest(),
            DoorkingJsonContext.Default.ForcePasswordResetRequest,
            DoorkingJsonContext.Default.ForcePasswordResetReply,
            ct);

    public Task<ClearUserMfaReply> ClearGateUserMfaAsync(
        string gatePhone,
        string username,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(gatePhone)}/users/{EscapeSegment(username)}/mfa",
            DoorkingJsonContext.Default.ClearUserMfaReply,
            ct);

    public Task<OkResponse> ResendGateUserInviteAsync(
        string gatePhone,
        string username,
        CancellationToken ct = default) =>
        SendEmptyJsonObjectAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(gatePhone)}/users/{EscapeSegment(username)}/invite",
            ct);

    public Task<RemoveGateUserReply> RemoveGateUserAsync(
        string phone,
        string username,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/users/{EscapeSegment(username)}",
            DoorkingJsonContext.Default.RemoveGateUserReply,
            ct);

    public Task<ApiKeysReply> GetApiKeysAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/api-keys",
            DoorkingJsonContext.Default.ApiKeysReply,
            ct);

    public Task<CreateApiKeyResponse> CreateApiKeyAsync(
        string phone,
        CreateApiKeyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/api-keys",
            request,
            DoorkingJsonContext.Default.CreateApiKeyRequest,
            DoorkingJsonContext.Default.CreateApiKeyResponse,
            ct);
    }

    public Task<ApiKeysReply> RevokeApiKeyAsync(string phone, string id, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/api-keys/{EscapeSegment(id)}",
            DoorkingJsonContext.Default.ApiKeysReply,
            ct);

    public Task<WebhooksReply> GetWebhooksAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/webhooks",
            DoorkingJsonContext.Default.WebhooksReply,
            ct);

    public Task<CreateWebhookResponse> CreateWebhookAsync(
        string phone,
        CreateWebhookRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/webhooks",
            request,
            DoorkingJsonContext.Default.CreateWebhookRequest,
            DoorkingJsonContext.Default.CreateWebhookResponse,
            ct);
    }

    public Task<OkResponse> DeleteWebhookAsync(string phone, string id, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/webhooks/{EscapeSegment(id)}",
            ct);

    public Task<WebhookTestReply> TestWebhookAsync(string phone, string id, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/webhooks/{EscapeSegment(id)}/test",
            DoorkingJsonContext.Default.WebhookTestReply,
            ct);

    public Task<LoginAuditReply> GetLoginAuditAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/login-audit",
            DoorkingJsonContext.Default.LoginAuditReply,
            ct);

    public Task<GateEmailsReply> GetGateEmailsAsync(
        string phone,
        int limit = 50,
        CancellationToken ct = default)
    {
        var clamped = Math.Clamp(limit, 1, 200);
        return SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/emails?limit={clamped}",
            DoorkingJsonContext.Default.GateEmailsReply,
            ct);
    }

    public Task<TestAlertReply> SendTestGateAlertAsync(
        string phone,
        string category = AlertCategories.GateFailures,
        CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(category) ? AlertCategories.GateFailures : category.Trim();
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/alerts/test",
            new TestAlertRequest(normalized),
            DoorkingJsonContext.Default.TestAlertRequest,
            DoorkingJsonContext.Default.TestAlertReply,
            ct);
    }

    public Task<OkResponse> DeleteGateDataAsync(string phone, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/delete-data",
            new ConfirmRequest(true),
            DoorkingJsonContext.Default.ConfirmRequest,
            ct);

    // --- Per-Gate OAuth / OIDC SSO (Staff/Admin Only) ---

    public Task<GateSsoListReply> GetGateSsoProvidersAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/sso",
            DoorkingJsonContext.Default.GateSsoListReply,
            ct);

    public Task<GateSsoProviderReply> CreateGateSsoProviderAsync(
        string phone,
        GateSsoWriteRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/sso",
            body,
            DoorkingJsonContext.Default.GateSsoWriteRequest,
            DoorkingJsonContext.Default.GateSsoProviderReply,
            ct);
    }

    public Task<GateSsoProviderReply> UpdateGateSsoProviderAsync(
        string phone,
        string id,
        GateSsoWriteRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/sso/{EscapeSegment(id)}",
            body,
            DoorkingJsonContext.Default.GateSsoWriteRequest,
            DoorkingJsonContext.Default.GateSsoProviderReply,
            ct);
    }

    public Task<OkResponse> DeleteGateSsoProviderAsync(
        string phone,
        string id,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/sso/{EscapeSegment(id)}",
            ct);

    public Task<GateSsoTestReply> TestGateSsoProviderAsync(
        string phone,
        string id,
        CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/sso/{EscapeSegment(id)}/test",
            DoorkingJsonContext.Default.GateSsoTestReply,
            ct);

    public Task<GateSsoApplyAllReply> ApplyAllGateSsoAsync(
        string phone,
        string id,
        string ssoMode,
        CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(ssoMode) ? "optional" : ssoMode.Trim();
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/sso/{EscapeSegment(id)}/apply-all",
            new GateSsoApplyAllRequest(normalized),
            DoorkingJsonContext.Default.GateSsoApplyAllRequest,
            DoorkingJsonContext.Default.GateSsoApplyAllReply,
            ct);
    }

    // --- Gate Branding ---

    public Task<LogoActionResponse> UploadGateLogoAsync(
        string phone,
        LogoUploadRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var effective = string.IsNullOrWhiteSpace(body.Slot)
            ? body with { Slot = BrandSlots.Icon }
            : body;
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/logo",
            effective,
            DoorkingJsonContext.Default.LogoUploadRequest,
            DoorkingJsonContext.Default.LogoActionResponse,
            ct);
    }

    public Task<LogoActionResponse> UploadGateLogoAsync(
        string phone,
        LogoUploadRequest body,
        string? slot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var effective = string.IsNullOrWhiteSpace(slot)
            ? (string.IsNullOrWhiteSpace(body.Slot) ? body with { Slot = BrandSlots.Icon } : body)
            : body with { Slot = BrandSlots.Normalize(slot) };
        return UploadGateLogoAsync(phone, effective, ct);
    }

    public Task<LogoActionResponse> UpdateGateLogoSettingsAsync(
        string phone,
        LogoSettingsRequest body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/logo/settings",
            body,
            DoorkingJsonContext.Default.LogoSettingsRequest,
            DoorkingJsonContext.Default.LogoActionResponse,
            ct);
    }

    public Task<LogoActionResponse> DeleteGateLogoAsync(string phone, CancellationToken ct) =>
        DeleteGateLogoAsync(phone, slot: null, ct);

    public Task<LogoActionResponse> DeleteGateLogoAsync(
        string phone,
        string? slot = null,
        CancellationToken ct = default)
    {
        var path = $"api/gates/{EscapeSegment(phone)}/logo";
        var trimmedSlot = slot?.Trim();
        if (!string.IsNullOrEmpty(trimmedSlot))
        {
            path = $"{path}?slot={Uri.EscapeDataString(trimmedSlot)}";
        }

        return SendJsonAsync(
            HttpMethod.Delete,
            path,
            DoorkingJsonContext.Default.LogoActionResponse,
            ct);
    }

    // --- Gate Custom Domain ---

    public Task<GateDomainReply> GetGateDomainAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/domain",
            DoorkingJsonContext.Default.GateDomainReply,
            ct);

    public Task<GateDomainReply> SetGateDomainAsync(
        string phone,
        string domain,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/domain",
            new GateDomainWriteRequest(domain),
            DoorkingJsonContext.Default.GateDomainWriteRequest,
            DoorkingJsonContext.Default.GateDomainReply,
            ct);

    public Task<GateDomainVerifyReply> VerifyGateDomainAsync(
        string phone,
        CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/domain/verify",
            DoorkingJsonContext.Default.GateDomainVerifyReply,
            ct);

    public Task<OkResponse> DeleteGateDomainAsync(string phone, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/domain",
            ct);

    // --- Gate Outbound Email ---

    public Task<GateEmailSettingsReply> GetGateEmailAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/email",
            DoorkingJsonContext.Default.GateEmailSettingsReply,
            ct);

    public Task<GateEmailSettingsReply> UpdateGateEmailAsync(
        string phone,
        UpdateGateEmailRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Put,
            $"api/gates/{EscapeSegment(phone)}/email",
            request,
            DoorkingJsonContext.Default.UpdateGateEmailRequest,
            DoorkingJsonContext.Default.GateEmailSettingsReply,
            ct);
    }

    public Task<DeleteGateEmailReply> DeleteGateEmailAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            $"api/gates/{EscapeSegment(phone)}/email",
            DoorkingJsonContext.Default.DeleteGateEmailReply,
            ct);

    public Task<GateEmailTestReply> TestGateEmailAsync(string phone, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/email/test",
            DoorkingJsonContext.Default.GateEmailTestReply,
            ct);

    // --- Resident Self-Service Portal ---

    public Task<PortalMeReply> GetPortalMeAsync(
        string phone,
        string? code = null,
        CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(code)
            ? $"api/portal/gates/{EscapeSegment(phone)}/me"
            : $"api/portal/gates/{EscapeSegment(phone)}/me?code={Uri.EscapeDataString(code)}";
        return SendJsonAsync(HttpMethod.Get, path, DoorkingJsonContext.Default.PortalMeReply, ct);
    }

    public Task<PortalStatusReply> GetPortalStatusAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/portal/gates/{EscapeSegment(phone)}/status",
            DoorkingJsonContext.Default.PortalStatusReply,
            ct);

    public Task<BuzzResponse> PortalBuzzAsync(
        string phone,
        BuzzRequest request,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/portal/gates/{EscapeSegment(phone)}/buzz",
            request,
            DoorkingJsonContext.Default.BuzzRequest,
            DoorkingJsonContext.Default.BuzzResponse,
            ct);

    public Task<BuzzResponse> PortalBuzzAsync(
        string phone,
        int relay,
        string? code = null,
        CancellationToken ct = default) =>
        PortalBuzzAsync(phone, new BuzzRequest(relay, code), ct);

    public Task<PortalRerollResponse> PortalRerollCodeAsync(
        string phone,
        string? code = null,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/portal/gates/{EscapeSegment(phone)}/reroll-code",
            new PortalCodeRequest(code),
            DoorkingJsonContext.Default.PortalCodeRequest,
            DoorkingJsonContext.Default.PortalRerollResponse,
            ct);

    public Task<PortalVisibilityReply> SetPortalVisibilityAsync(
        string phone,
        PortalVisibilityRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/portal/gates/{EscapeSegment(phone)}/visibility",
            request,
            DoorkingJsonContext.Default.PortalVisibilityRequest,
            DoorkingJsonContext.Default.PortalVisibilityReply,
            ct);
    }

    public Task<PortalActivityReply> GetPortalActivityAsync(
        string phone,
        string? code = null,
        CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(code)
            ? $"api/portal/gates/{EscapeSegment(phone)}/activity"
            : $"api/portal/gates/{EscapeSegment(phone)}/activity?code={Uri.EscapeDataString(code)}";
        return SendJsonAsync(HttpMethod.Get, path, DoorkingJsonContext.Default.PortalActivityReply, ct);
    }

    public Task<OkResponse> ReportSuspiciousActivityAsync(
        string phone,
        PortalReportRequest request,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"api/portal/gates/{EscapeSegment(phone)}/activity/report",
            request,
            DoorkingJsonContext.Default.PortalReportRequest,
            DoorkingJsonContext.Default.OkResponse,
            ct);

    public Task<PortalRequestsReply> GetPortalRequestsAsync(string phone, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/portal/gates/{EscapeSegment(phone)}/requests",
            DoorkingJsonContext.Default.PortalRequestsReply,
            ct);

    public Task<OkResponse> CreatePortalRequestAsync(
        string phone,
        CreateResidentRequestBody request,
        CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Post,
            $"api/portal/gates/{EscapeSegment(phone)}/requests",
            request,
            DoorkingJsonContext.Default.CreateResidentRequestBody,
            ct);

    public async Task<byte[]> DownloadPortalInstructionsPdfAsync(
        string phone,
        string? code = null,
        CancellationToken ct = default)
    {
        using var httpRequest = CreateJsonRequest(
            HttpMethod.Post,
            ResolveUrl($"api/portal/gates/{EscapeSegment(phone)}/instructions.pdf"),
            new PortalCodeRequest(code),
            DoorkingJsonContext.Default.PortalCodeRequest);
        httpRequest.Headers.Accept.Clear();
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/pdf"));
        return await SendAndReadBytesAsync(httpRequest, ct).ConfigureAwait(false);
    }

    public async Task<byte[]> DownloadBytesAsync(string relativeOrAbsoluteUrl, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ResolveUrl(relativeOrAbsoluteUrl));
        return await SendAndReadBytesAsync(request, ct).ConfigureAwait(false);
    }

    // --- Gate-Owned Serial Bridges ---

    private static string BridgePath(string phone, string bridgeId, string suffix = "") =>
        $"api/gates/{EscapeSegment(phone)}/bridges/{EscapeSegment(bridgeId)}{suffix}";

    public async Task<IReadOnlyList<BridgeDeviceInfo>> ListBridgesAsync(string phone, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/bridges",
            DoorkingJsonContext.Default.BridgeListReply,
            ct).ConfigureAwait(false)).Bridges;

    /// <summary>Claims a pending bridge for the gate; <see cref="ClaimBridgeRequest.Assign"/> also makes it the gate's connection.</summary>
    public Task<BridgeReply> ClaimBridgeAsync(string phone, ClaimBridgeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/gates/{EscapeSegment(phone)}/bridges",
            request,
            DoorkingJsonContext.Default.ClaimBridgeRequest,
            DoorkingJsonContext.Default.BridgeReply,
            ct);
    }

    public Task<BridgeReply> RenameBridgeAsync(string phone, string bridgeId, string name, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Put,
            BridgePath(phone, bridgeId),
            new RenameBridgeRequest { Name = name },
            DoorkingJsonContext.Default.RenameBridgeRequest,
            DoorkingJsonContext.Default.BridgeReply,
            ct);

    /// <summary>Forgets a bridge (refused while it is the gate's active, non-revoked bridge) and returns the remaining list.</summary>
    public async Task<IReadOnlyList<BridgeDeviceInfo>> ForgetBridgeAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Delete,
            BridgePath(phone, bridgeId),
            DoorkingJsonContext.Default.BridgeListReply,
            ct).ConfigureAwait(false)).Bridges;

    public Task<IdentifyBridgeReply> IdentifyBridgeAsync(string phone, string bridgeId, int? seconds = null, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/identify"),
            new IdentifyBridgeRequest { Seconds = seconds },
            DoorkingJsonContext.Default.IdentifyBridgeRequest,
            DoorkingJsonContext.Default.IdentifyBridgeReply,
            ct);

    public Task<OkResponse> RevokeBridgeAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendAndExpectOkAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/revoke"),
            new RevokeBridgeRequest(),
            DoorkingJsonContext.Default.RevokeBridgeRequest,
            ct);

    public Task<BridgeAdminStatus> GetBridgeStatusAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, BridgePath(phone, bridgeId, "/status"), DoorkingJsonContext.Default.BridgeAdminStatus, ct);

    public Task<BridgeAtResult> RecoverBridgeRadioAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/radio/recover"),
            DoorkingJsonContext.Default.BridgeAtResult,
            ct);

    public Task<BridgeRestartReply> RestartBridgeAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/restart"),
            DoorkingJsonContext.Default.BridgeRestartReply,
            ct);

    /// <summary>Issues a one-time Security 2 local sign-in grant (30 to 600 s; server default 300).</summary>
    public Task<BridgeLocalAuthGrant> IssueBridgeLocalAuthGrantAsync(string phone, string bridgeId, int? ttlS = null, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/local-auth-grant"),
            new BridgeLocalAuthGrantRequest { TtlS = ttlS },
            DoorkingJsonContext.Default.BridgeLocalAuthGrantRequest,
            DoorkingJsonContext.Default.BridgeLocalAuthGrant,
            ct);

    public Task<BridgeLocalUserReveal> RevealBridgeLocalUserAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/local-user/reveal"),
            DoorkingJsonContext.Default.BridgeLocalUserReveal,
            ct);

    public Task<BridgeOtaStartReply> StartBridgeOtaAsync(string phone, string bridgeId, string releaseId, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/ota/start"),
            new BridgeOtaStartRequest { ReleaseId = releaseId },
            DoorkingJsonContext.Default.BridgeOtaStartRequest,
            DoorkingJsonContext.Default.BridgeOtaStartReply,
            ct);

    /// <summary>Live OTA status; null when no update has run for this bridge.</summary>
    public async Task<BridgeOtaStatus?> GetBridgeOtaStatusAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/ota/status"),
            DoorkingJsonContext.Default.BridgeOtaStatusReply,
            ct).ConfigureAwait(false)).Ota;

    public Task<BridgeOtaAbortReply> AbortBridgeOtaAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendEmptyJsonObjectAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/ota/abort"),
            DoorkingJsonContext.Default.BridgeOtaAbortReply,
            ct);

    // --- Bridge OTA releases ---

    public Task<GithubBridgeOtaLatest> GetGithubBridgeOtaLatestAsync(bool refresh = false, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            "api/bridge/ota-releases/github-latest" + (refresh ? "?refresh=1" : string.Empty),
            DoorkingJsonContext.Default.GithubBridgeOtaLatest,
            ct);

    /// <summary>Imports bridge firmware from GitHub Releases onto the server (needs a step-up passkey).</summary>
    public Task<GithubBridgeOtaImportResult> ImportGithubBridgeOtaAsync(string? tag = null, string? boardVariant = null, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "api/bridge/ota-releases/github-import",
            new GithubBridgeOtaImportRequest { Tag = tag, BoardVariant = boardVariant },
            DoorkingJsonContext.Default.GithubBridgeOtaImportRequest,
            DoorkingJsonContext.Default.GithubBridgeOtaImportResult,
            ct);

    public async Task<IReadOnlyList<BridgeOtaRelease>> ListBridgeOtaReleasesAsync(
        string? boardVariant = null,
        string? gatePhone = null,
        CancellationToken ct = default)
    {
        var query = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(boardVariant))
        {
            query.Add($"boardVariant={Uri.EscapeDataString(boardVariant.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(gatePhone))
        {
            query.Add($"gatePhone={Uri.EscapeDataString(gatePhone.Trim())}");
        }

        var path = query.Count > 0
            ? $"api/admin/bridge-ota/releases?{string.Join("&", query)}"
            : "api/admin/bridge-ota/releases";
        return (await SendJsonAsync(
            HttpMethod.Get,
            path,
            DoorkingJsonContext.Default.BridgeOtaListReply,
            ct).ConfigureAwait(false)).Releases;
    }

    public async Task<BridgeOtaReleaseReply> UploadGateBridgeOtaReleaseAsync(
        string phone,
        UploadBridgeOtaRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var httpRequest = CreateJsonRequest(
            HttpMethod.Post,
            ResolveUrl($"api/gates/{EscapeSegment(phone)}/bridges/ota/releases"),
            request,
            DoorkingJsonContext.Default.UploadBridgeOtaRequest);
        httpRequest.Options.Set(DoorkingAuthHandler.MaxBufferedBodyBytesOption, 6 * 1024 * 1024);
        httpRequest.Options.Set(DoorkingAuthHandler.RequestTimeoutOption, TimeSpan.FromSeconds(120));
        return await SendAndDeserializeAsync(
            httpRequest,
            DoorkingJsonContext.Default.BridgeOtaReleaseReply,
            ct).ConfigureAwait(false);
    }

    public Task<PendingBridgeStatus> GetPendingBridgeStatusAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/gates/{EscapeSegment(phone)}/bridges/pending/{EscapeSegment(bridgeId)}",
            DoorkingJsonContext.Default.PendingBridgeStatus,
            ct);

    public Task<BridgeAdminConfig> GetBridgeConfigAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/config"),
            DoorkingJsonContext.Default.BridgeAdminConfig,
            ct);

    public Task<BridgeConfigSetReply> UpdateBridgeConfigAsync(string phone, string bridgeId, BridgeAdminConfigUpdate update, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return SendJsonAsync(
            HttpMethod.Put,
            BridgePath(phone, bridgeId, "/config"),
            update,
            DoorkingJsonContext.Default.BridgeAdminConfigUpdate,
            DoorkingJsonContext.Default.BridgeConfigSetReply,
            ct);
    }

    public Task<BridgeConfigTrialStatus> GetBridgeConfigTrialAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/config/trial"),
            DoorkingJsonContext.Default.BridgeConfigTrialStatus,
            ct);

    public Task<BridgeLogsPage> GetBridgeLogsAsync(string phone, string bridgeId, long? since = null, int? max = null, CancellationToken ct = default)
    {
        var queryParts = new List<string>(2);
        if (since is long s)
        {
            queryParts.Add($"since={s.ToString(CultureInfo.InvariantCulture)}");
        }

        if (max is int m)
        {
            queryParts.Add($"max={m.ToString(CultureInfo.InvariantCulture)}");
        }

        var suffix = queryParts.Count > 0 ? "/logs?" + string.Join("&", queryParts) : "/logs";
        return SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, suffix),
            DoorkingJsonContext.Default.BridgeLogsPage,
            ct);
    }

    public Task<BridgeRadioInfo> GetBridgeRadioAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/radio"),
            DoorkingJsonContext.Default.BridgeRadioInfo,
            ct);

    public Task<BridgeAtResult> UpdateBridgeRadioAsync(string phone, string bridgeId, BridgeRadioUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Put,
            BridgePath(phone, bridgeId, "/radio"),
            request,
            DoorkingJsonContext.Default.BridgeRadioUpdateRequest,
            DoorkingJsonContext.Default.BridgeAtResult,
            ct);
    }

    public Task<BridgeAtResult> RunBridgeRadioAtAsync(string phone, string bridgeId, BridgeRadioAtRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/radio/at"),
            request,
            DoorkingJsonContext.Default.BridgeRadioAtRequest,
            DoorkingJsonContext.Default.BridgeAtResult,
            ct);
    }

    public async Task<BridgeE220Config> GetBridgeE220Async(string phone, string bridgeId, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/admin/e220"),
            DoorkingJsonContext.Default.BridgeE220Reply,
            ct).ConfigureAwait(false)).E220;

    public async Task<BridgeE220Config> UpdateBridgeE220Async(string phone, string bridgeId, BridgeE220WriteRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (await SendJsonAsync(
            HttpMethod.Put,
            BridgePath(phone, bridgeId, "/admin/e220"),
            request,
            DoorkingJsonContext.Default.BridgeE220WriteRequest,
            DoorkingJsonContext.Default.BridgeE220Reply,
            ct).ConfigureAwait(false)).E220;
    }

    public Task<BridgeBleSetReply> SetBridgeBleAsync(string phone, string bridgeId, bool enabled, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/admin/ble"),
            new BridgeBleSetRequest { Enabled = enabled },
            DoorkingJsonContext.Default.BridgeBleSetRequest,
            DoorkingJsonContext.Default.BridgeBleSetReply,
            ct);

    public async Task<BridgeRtcInfo> GetBridgeRtcAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/admin/rtc"),
            DoorkingJsonContext.Default.BridgeRtcReply,
            ct).ConfigureAwait(false)).Rtc;

    public async Task<BridgeRtcInfo> SetBridgeRtcAsync(string phone, string bridgeId, long epoch, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Put,
            BridgePath(phone, bridgeId, "/admin/rtc"),
            new BridgeRtcSetRequest { Epoch = epoch },
            DoorkingJsonContext.Default.BridgeRtcSetRequest,
            DoorkingJsonContext.Default.BridgeRtcReply,
            ct).ConfigureAwait(false)).Rtc;

    public async Task<BridgeLogLevelInfo> SetBridgeLogLevelAsync(string phone, string bridgeId, string tag, string level, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Post,
            BridgePath(phone, bridgeId, "/admin/loglevel"),
            new BridgeLogLevelRequest { Tag = tag, Level = level },
            DoorkingJsonContext.Default.BridgeLogLevelRequest,
            DoorkingJsonContext.Default.BridgeLogLevelReply,
            ct).ConfigureAwait(false)).Loglevel;

    public async Task<BridgeCoredumpSummary> GetBridgeCoredumpSummaryAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        (await SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, "/admin/coredump?format=json"),
            DoorkingJsonContext.Default.BridgeCoredumpReply,
            ct).ConfigureAwait(false)).Coredump;

    public Task<BridgeBinaryDownload> DownloadBridgeCoredumpAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        DownloadBridgeBinaryAsync(
            BridgePath(phone, bridgeId, "/admin/coredump"),
            fallbackVariant: string.Empty,
            fallbackVersion: string.Empty,
            fallbackFileName: $"coredump-{bridgeId}.elf",
            ct);

    public Task<BridgeCoredumpEraseReply> EraseBridgeCoredumpAsync(string phone, string bridgeId, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Delete,
            BridgePath(phone, bridgeId, "/admin/coredump"),
            DoorkingJsonContext.Default.BridgeCoredumpEraseReply,
            ct);

    public Task<BridgeAuditPage> GetBridgeAuditAsync(string phone, string bridgeId, int? limit = null, long? before = null, CancellationToken ct = default)
    {
        var queryParts = new List<string>(2);
        if (limit is int l)
        {
            queryParts.Add($"limit={l.ToString(CultureInfo.InvariantCulture)}");
        }

        if (before is long b)
        {
            queryParts.Add($"before={b.ToString(CultureInfo.InvariantCulture)}");
        }

        var suffix = queryParts.Count > 0 ? "/audit?" + string.Join("&", queryParts) : "/audit";
        return SendJsonAsync(
            HttpMethod.Get,
            BridgePath(phone, bridgeId, suffix),
            DoorkingJsonContext.Default.BridgeAuditPage,
            ct);
    }

    public Task<BridgeBinaryDownload> DownloadGithubBridgeAppBinaryAsync(string phone, string variant, string? version = null, CancellationToken ct = default)
    {
        var path = $"api/gates/{EscapeSegment(phone)}/bridges/github-ota/app-bin?variant={Uri.EscapeDataString(variant)}";
        if (!string.IsNullOrWhiteSpace(version))
        {
            path += $"&version={Uri.EscapeDataString(version.Trim())}";
        }

        return DownloadBridgeBinaryAsync(
            path,
            fallbackVariant: variant,
            fallbackVersion: version?.Trim() ?? string.Empty,
            fallbackFileName: $"dks-bridge-{variant}.bin",
            ct);
    }

    public Task<BridgeBinaryDownload> DownloadBridgeOtaReleaseBinaryAsync(string phone, string releaseId, CancellationToken ct = default) =>
        DownloadBridgeBinaryAsync(
            $"api/gates/{EscapeSegment(phone)}/bridges/ota/releases/{EscapeSegment(releaseId)}/bin",
            fallbackVariant: string.Empty,
            fallbackVersion: string.Empty,
            fallbackFileName: $"dks-bridge-{releaseId}.bin",
            ct);

    public Task<BridgeConsoleAuthInfo> GetBridgeConsoleAuthAsync(string code, CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Get,
            $"api/bridge/console-auth/{EscapeSegment(code)}",
            DoorkingJsonContext.Default.BridgeConsoleAuthInfo,
            ct);

    public Task<BridgeConsoleAuthApproveReply> ApproveBridgeConsoleAuthAsync(string code, BridgeConsoleAuthApproveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJsonAsync(
            HttpMethod.Post,
            $"api/bridge/console-auth/{EscapeSegment(code)}/approve",
            request,
            DoorkingJsonContext.Default.BridgeConsoleAuthApproveRequest,
            DoorkingJsonContext.Default.BridgeConsoleAuthApproveReply,
            ct);
    }

    // --- Helpers ---

    private async Task<TResponse> SendJsonAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, ResolveUrl(relativePath));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await SendAndDeserializeAsync(request, responseTypeInfo, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendJsonAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
    {
        using var request = CreateJsonRequest(method, ResolveUrl(relativePath), payload, requestTypeInfo);
        return await SendAndDeserializeAsync(request, responseTypeInfo, ct).ConfigureAwait(false);
    }

    private async Task<OkResponse> SendAndExpectOkAsync(
        HttpMethod method,
        string relativePath,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, ResolveUrl(relativePath));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return new OkResponse(true);
    }

    private async Task<OkResponse> SendAndExpectOkAsync<TRequest>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        JsonTypeInfo<TRequest> requestTypeInfo,
        CancellationToken ct)
    {
        using var request = CreateJsonRequest(method, ResolveUrl(relativePath), payload, requestTypeInfo);
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return new OkResponse(true);
    }

    private async Task<OkResponse> SendEmptyJsonObjectAndExpectOkAsync(
        HttpMethod method,
        string relativePath,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, ResolveUrl(relativePath))
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return new OkResponse(true);
    }

    private async Task<TResponse> SendEmptyJsonObjectAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, ResolveUrl(relativePath))
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await SendAndDeserializeAsync(request, responseTypeInfo, ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateJsonRequest<TRequest>(
        HttpMethod method,
        Uri uri,
        TRequest payload,
        JsonTypeInfo<TRequest> requestTypeInfo)
    {
        var json = JsonSerializer.Serialize(payload, requestTypeInfo);
        var request = new HttpRequestMessage(method, uri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<TResponse> SendAndDeserializeAsync<TResponse>(
        HttpRequestMessage request,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
    {
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var result = await JsonSerializer.DeserializeAsync(stream, responseTypeInfo, ct).ConfigureAwait(false);
        return result ?? throw new JsonException($"Empty JSON response for {typeof(TResponse).Name}.");
    }

    private async Task<byte[]> SendAndReadBytesAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private async Task<BridgeBinaryDownload> DownloadBridgeBinaryAsync(
        string relativePath,
        string fallbackVariant,
        string fallbackVersion,
        string fallbackFileName,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ResolveUrl(relativePath));
        request.Options.Set(DoorkingAuthHandler.StreamResponseOption, true);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        var declaredLength = response.Content.Headers.ContentLength;
        if (declaredLength is long declared)
        {
            BridgeFirmwareImage.ValidateSize(declared);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream(
            declaredLength is > 0 and <= BridgeFirmwareImage.MaxBytes ? (int)declaredLength.Value : 64 * 1024);
        var chunk = new byte[8192];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > BridgeFirmwareImage.MaxBytes)
            {
                throw new BridgeLanException("invalid_size", message: "The firmware image is larger than the bridge's 4 MiB limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        BridgeFirmwareImage.ValidateSize(total);
        if (declaredLength is long expected && total != expected)
        {
            throw new BridgeLanException("invalid_size", message: "Firmware download did not match its expected size.");
        }

        var bytes = buffer.ToArray();
        var version = HeaderValue(response, "X-Bridge-Version") ?? fallbackVersion;
        var variant = HeaderValue(response, "X-Bridge-Variant") ?? fallbackVariant;
        var sha256 = HeaderValue(response, "X-Bridge-Sha256") ?? string.Empty;
        if ((sha256.Length > 0 || response.Headers.Contains("X-Bridge-Sha256"))
            && !Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeLanException("sha256_mismatch", message: "The downloaded firmware did not match its checksum. Download it again.");
        }

        var fileName = ExtractDownloadFileName(response) ?? fallbackFileName;
        return new BridgeBinaryDownload(bytes, version, variant, sha256, fileName);
    }

    private static string? HeaderValue(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var headerValues))
        {
            var first = headerValues.FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(first))
            {
                return first;
            }
        }

        if (response.Content.Headers.TryGetValues(name, out var contentValues))
        {
            var first = contentValues.FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(first))
            {
                return first;
            }
        }

        return null;
    }

    private static string? ExtractDownloadFileName(HttpResponseMessage response)
    {
        var cd = response.Content.Headers.ContentDisposition;
        var candidate = cd?.FileNameStar ?? cd?.FileName;
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            return candidate.Trim().Trim('"');
        }

        return null;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var parsedError = ApiErrorReader.Parse(text: rawBody);

        var message = !string.IsNullOrWhiteSpace(parsedError?.Error)
            ? parsedError.Error
            : !string.IsNullOrWhiteSpace(rawBody)
                ? rawBody.Trim()
                : $"Request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";

        throw new DoorkingApiException(response.StatusCode, message, parsedError);
    }

    private static string EscapeSegment(string value) => Uri.EscapeDataString(value);
}
